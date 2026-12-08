import type { Invoice } from '../data-access/invoicesApi';
import { dateTime, filterDates, newestRecordedFirst } from './domain';
import { downloadExcel } from './excel';

export const typeLabel: Record<Invoice['invoiceType'], string> = {
  TopUp: 'Nạp tiền',
  FoodOrder: 'Dịch vụ F&B',
  SessionRental: 'Giờ chơi máy'
};

export const statusLabel = (status: Invoice['status']) => status === 'Refunded' ? 'Đã hoàn tiền' : 'Đã thanh toán';

export function filterInvoices(invoices: Invoice[], search: string, typeFilter: Invoice['invoiceType'] | undefined, fromDate: string, toDate: string) {
    const query = search.trim().toLowerCase();
    const dateIds = new Set(filterDates(invoices, fromDate, toDate).map(invoice => invoice.id));
    return newestRecordedFirst(invoices).filter(invoice => {
      const matchSearch =
        !query ||
        `${invoice.invoiceCode} ${invoice.customerName} ${invoice.customerId} ${invoice.computerId || ''}`
          .toLowerCase()
          .includes(query);
      const matchType = !typeFilter || invoice.invoiceType === typeFilter;
      return matchSearch && matchType && dateIds.has(invoice.id);
    });
}

export function summarizeInvoices(invoices: Invoice[]) {
    let topUpTotal = 0;
    let foodTotal = 0;
    let sessionTotal = 0;
    for (const inv of invoices) {
      if (inv.status === 'Paid') {
        if (inv.invoiceType === 'TopUp') topUpTotal += inv.totalAmount;
        else if (inv.invoiceType === 'FoodOrder') foodTotal += inv.totalAmount;
        else if (inv.invoiceType === 'SessionRental') sessionTotal += inv.totalAmount;
      }
    }
    return {
      totalRevenue: topUpTotal + foodTotal + sessionTotal,
      topUpTotal,
      foodTotal,
      sessionTotal,
      count: invoices.length
    };
}

export const exportInvoices = (invoices: Invoice[]) => downloadExcel('hoa-don-va-bien-nhan', [
    ['Mã hóa đơn', 'Loại dịch vụ', 'Khách hàng', 'Mã khách hàng', 'Máy trạm', 'Tổng thanh toán (VND)', 'Người lập / Thu ngân', 'Thời gian lập', 'Trạng thái'],
    ...invoices.map(invoice => [
      invoice.invoiceCode, typeLabel[invoice.invoiceType], invoice.customerName, invoice.customerId,
      invoice.computerId ?? '', invoice.totalAmount, invoice.cashierName || 'Hệ thống tự động',
      dateTime(invoice.createdAt), statusLabel(invoice.status),
    ]),
  ]);
