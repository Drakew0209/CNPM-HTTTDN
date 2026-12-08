import { api } from './api';

export type InvoiceDetail = {
  itemName: string;
  quantity: number;
  unitPrice: number;
  subtotal: number;
};

export type Invoice = {
  id: string;
  invoiceCode: string;
  invoiceType: 'TopUp' | 'FoodOrder' | 'SessionRental';
  customerId: string;
  customerName: string;
  computerId: string | null;
  totalAmount: number;
  cashierName: string | null;
  createdAt: string;
  recordedSequence?: number;
  status: 'Paid' | 'Refunded';
  details: InvoiceDetail[];
};

export const listInvoices = () => api<Invoice[]>('/invoices?page=1&pageSize=100');
