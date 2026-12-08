export type Role = 'Admin' | 'Owner' | 'Manager' | 'Cashier' | 'Staff' | 'Customer';
export interface User { id: string; username: string; fullName: string; role: Role; permissions: string[] }
export interface Session { accessToken: string; user: User }
export interface Row { id: string; [key: string]: unknown }
export type Workspace = Record<string, Row[]>;
export type CategoryRevenue = { id: string; name: string; revenue: number; quantity: number; products: Row[] };

export function groupCategoryRevenue(items: Row[], products: Row[], categories: Row[]): CategoryRevenue[] {
  const categoryIds = new Map(products.map(product => [product.id, product.categoryId]));
  const categoryNames = new Map(categories.map(category => [category.id, String(category.name)]));
  const groups = new Map<string, CategoryRevenue>();
  for (const item of items) {
    const categoryId = categoryIds.get(item.id);
    const name = typeof categoryId === 'string' ? categoryNames.get(categoryId) : undefined;
    const id = name ? String(categoryId) : 'uncategorized';
    let group = groups.get(id);
    if (!group) {
      group = { id, name: name || 'Chưa phân loại', revenue: 0, quantity: 0, products: [] };
      groups.set(id, group);
    }
    group.revenue += Number(item.revenue);
    group.quantity += Number(item.quantity);
    group.products.push(item);
  }
  return [...groups.values()].sort((a, b) => b.revenue - a.revenue || a.name.localeCompare(b.name, 'vi'));
}
export const managementRoles: Role[] = ['Owner', 'Manager'];
export const operationRoles: Role[] = ['Owner', 'Manager', 'Cashier'];
export const money = (n: unknown) => new Intl.NumberFormat('vi-VN', { style: 'currency', currency: 'VND', maximumFractionDigits: 0 }).format(Number(n) || 0);
export const dateTime = (v: unknown) => v ? new Date(String(v)).toLocaleString('vi-VN', { dateStyle: 'short', timeStyle: 'short' }) : '—';
export const roleLabel: Record<Role, string> = { Admin: 'Quản trị hệ thống', Owner: 'Chủ quán', Manager: 'Quản lý', Cashier: 'Thu ngân', Staff: 'Nhân viên', Customer: 'Khách hàng' };
export const homeFor = (role: Role) => role === 'Admin' ? '/system/accounts' : role === 'Staff' ? '/staff/home' : role === 'Customer' ? '/forbidden' : '/management/overview';
export const labels: Record<string, string> = {
  Active: 'Hoạt động', Banned: 'Đã khóa', Inactive: 'Ngừng hoạt động', Available: 'Sẵn sàng', InUse: 'Đang sử dụng', Maintenance: 'Bảo trì',
  Pending: 'Chờ xử lý', Approved: 'Đã duyệt', Rejected: 'Từ chối', Preparing: 'Đang chuẩn bị', Served: 'Đã phục vụ', Cancelled: 'Đã hủy',
  Processing: 'Đang xử lý', Resolved: 'Đã giải quyết', Published: 'Đang phát hành', Draft: 'Bản nháp', Closed: 'Đã đóng', Completed: 'Hoàn tất',
  Scheduled: 'Đã xếp lịch', Absent: 'Vắng', OnLeave: 'Nghỉ phép', Paid: 'Đã trả', Silver: 'Bạc', Gold: 'Vàng', Diamond: 'Kim cương',
  Standard: 'Tiêu chuẩn', VIP: 'VIP', TopUp: 'Nạp tiền', FoodOrder: 'Dịch vụ F&B', Rental: 'Giờ chơi', Refund: 'Hoàn tiền', Withdraw: 'Rút tiền / Hoàn số dư',
  Import: 'Nhập kho', Export: 'Xuất kho', Annual: 'Nghỉ phép', Sick: 'Nghỉ ốm', Maternity: 'Nghỉ thai sản', Resignation: 'Nghỉ việc', Material: 'Nguyên vật liệu', Product: 'Thành phẩm', ...roleLabel,
};
export function revenue(rows: Row[]) {
  const sum = (type: string) => rows.filter(r => r.type === type).reduce((s, r) => s + Math.abs(Number(r.amount) || 0), 0);
  const rental = sum('Rental'), food = sum('FoodOrder'), refund = sum('Refund'), withdraw = sum('Withdraw');
  return { rental, food, refund, withdraw, net: rental + food - refund, topup: sum('TopUp') };
}

export type RevenuePeriod = 'month' | 'quarter' | 'year';

export function localReportDay(value: unknown) {
  const date = new Date(String(value));
  return Number.isNaN(date.getTime()) ? ''
    : `${date.getFullYear()}-${String(date.getMonth() + 1).padStart(2, '0')}-${String(date.getDate()).padStart(2, '0')}`;
}

export function revenueByPeriod(rows: Row[], period: RevenuePeriod, year: number) {
  const count = period === 'month' ? 12 : period === 'quarter' ? 4 : 1;
  const groups: Row[][] = Array.from({ length: count }, () => []);
  for (const row of rows) {
    const date = localReportDay(row.createdAt);
    if (!date.startsWith(`${year}-`)) continue;
    const month = Number(date.slice(5, 7));
    const index = period === 'month' ? month - 1 : period === 'quarter' ? Math.floor((month - 1) / 3) : 0;
    groups[index].push(row);
  }
  return groups.map((group, index) => ({
    id: `${period}-${index + 1}`,
    periodLabel: period === 'year' ? `Năm ${year}` : `${period === 'month' ? 'Tháng' : 'Quý'} ${index + 1}`,
    ...revenue(group),
  }));
}
// Operational total requested by the shop: approved funding + fulfilled sales.
export function dashboardRevenue(rows: Row[]) {
  const totals = revenue(rows);
  return { ...totals, total: totals.topup + totals.net };
}
export function filterDates(rows: Row[], from: string, to: string, field = 'createdAt') {
  return rows.filter(r => {
    if (!from && !to) return true;
    const day = localReportDay(r[field]);
    if (!day) return false;
    return (!from || day >= from) && (!to || day <= to);
  });
}
export function csvText(rows: Row[], columns: { key: string; label: string }[]) {
  const cell = (v: unknown) => {
    let s = typeof v === 'object' && v !== null ? JSON.stringify(v) : String(v ?? '');
    if (/^[=+@\-\t\r]/.test(s)) s = "'" + s;
    return '"' + s.replaceAll('"', '""') + '"';
  };
  return '\uFEFF' + [columns.map(c => cell(c.label)).join(','), ...rows.map(r => columns.map(c => cell(r[c.key])).join(','))].join('\r\n');
}
export function downloadCsv(name: string, rows: Row[], columns: { key: string; label: string }[]) {
  const url = URL.createObjectURL(new Blob([csvText(rows, columns)], { type: 'text/csv;charset=utf-8;' }));
  const a = document.createElement('a'); a.href = url; a.download = `${name}.csv`; a.click(); setTimeout(() => URL.revokeObjectURL(url), 1000);
}

export function newestRecordedFirst<T extends { id: string; createdAt?: unknown; recordedSequence?: unknown }>(rows: readonly T[]): T[] {
  const timestamp = (value: unknown) => { const date = Date.parse(String(value ?? '')); return Number.isNaN(date) ? 0 : date; };
  return [...rows].sort((a, b) => timestamp(b.createdAt) - timestamp(a.createdAt)
    || (Number(b.recordedSequence) || 0) - (Number(a.recordedSequence) || 0)
    || b.id.localeCompare(a.id, undefined, { numeric: true }));
}

export function compareTimestamps(a: unknown, b: unknown): number {
  const left = Date.parse(String(a ?? '')), right = Date.parse(String(b ?? ''));
  return (Number.isNaN(left) ? 0 : left) - (Number.isNaN(right) ? 0 : right);
}
