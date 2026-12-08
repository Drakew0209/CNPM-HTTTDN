import { filterDates, groupCategoryRevenue, localReportDay, revenue, revenueByPeriod, type RevenuePeriod, type Row, type Workspace } from './domain';

export const reportNumber = (value: unknown) => Number.isFinite(Number(value)) ? Number(value) : 0;
export const reportText = (value: unknown, fallback = 'Chưa cập nhật') =>
  value === undefined || value === null || value === '' ? fallback : String(value);

export function summarizeRevenueReport(workspace: Workspace, from: string, to: string, period: RevenuePeriod | null, year: number) {
  const invalidRange = Boolean(from && to && from > to);
  const transactions = workspace.revenueTransactions ?? workspace.transactions ?? [];
  const selectedTransactions = invalidRange ? [] : filterDates(transactions, from, to);
  const totals = revenue(selectedTransactions);
  const byDay = new Map<string, Row[]>();
  for (const transaction of selectedTransactions) { const day = localReportDay(transaction.createdAt); if (day) byDay.set(day, [...(byDay.get(day) ?? []), transaction]); }
  const daily = [...byDay].sort(([a], [b]) => a.localeCompare(b)).map(([date, rows]) => ({ id: date, date, ...revenue(rows) }));
  const byMonth = new Map<string, Row[]>();
  for (const transaction of selectedTransactions) {
    const day = localReportDay(transaction.createdAt);
    if (day) { const month = day.slice(0, 7); byMonth.set(month, [...(byMonth.get(month) ?? []), transaction]); }
  }
  const monthly = [...byMonth].sort(([a], [b]) => a.localeCompare(b)).map(([month, rows]) => ({ id: month, month: `Tháng ${month}`, ...revenue(rows) }));
  const groupedRevenue = period ? revenueByPeriod(selectedTransactions, period, year) : [];
  const recognizedOrderIds = new Set(selectedTransactions.filter(t => t.type === 'FoodOrder').map(t => Number(t.referenceId)));
  const servedOrders = (workspace.orders ?? []).filter(order => order.status === 'Served');
  const selectedOrders = invalidRange ? [] : workspace.revenueTransactions
    ? servedOrders.filter(order => recognizedOrderIds.has(Number(String(order.id).split('-').pop())))
    : filterDates(servedOrders, from, to);
  const topMap = new Map<string, Row>();
  for (const order of selectedOrders) for (const item of Array.isArray(order.items) ? order.items as Record<string, unknown>[] : []) {
    const productId = reportText(item.productId, 'unknown'); const old = topMap.get(productId);
    topMap.set(productId, { id: productId, productId, name: reportText(item.name), quantity: reportNumber(old?.quantity) + reportNumber(item.quantity), revenue: reportNumber(old?.revenue) + reportNumber(item.quantity) * reportNumber(item.unitPrice) });
  }
  const topProducts = [...topMap.values()].sort((a, b) => reportNumber(b.revenue) - reportNumber(a.revenue));
  const categoryRevenue = groupCategoryRevenue(topProducts, workspace.products ?? [], workspace.categories ?? []);
  return { selectedTransactions, totals, daily, monthly, groupedRevenue, topMap, topProducts, categoryRevenue };
}
