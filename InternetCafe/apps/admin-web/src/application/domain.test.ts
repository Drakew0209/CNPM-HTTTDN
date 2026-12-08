import { describe, expect, it } from 'vitest';
import { csvText, filterDates, groupCategoryRevenue, revenue, revenueByPeriod, dashboardRevenue, newestRecordedFirst, compareTimestamps, type Row } from './domain';

describe('report revenue ledger', () => {
  it('builds all months, quarters and the annual total for only the selected year', () => {
    const rows: Row[] = [
      { id: 'jan', type: 'Rental', amount: 60000, createdAt: '2026-01-01T12:00:00' },
      { id: 'mar', type: 'FoodOrder', amount: 25000, createdAt: '2026-03-31T12:00:00' },
      { id: 'apr', type: 'Refund', amount: 5000, createdAt: '2026-04-01T12:00:00' },
      { id: 'dec', type: 'TopUp', amount: 50000, createdAt: '2026-12-31T12:00:00' },
      { id: 'old', type: 'Rental', amount: 100000, createdAt: '2025-12-31T12:00:00' },
    ];
    const months = revenueByPeriod(rows, 'month', 2026);
    expect(months).toHaveLength(12);
    expect(months[1]).toMatchObject({ periodLabel: 'Tháng 2', net: 0 });
    expect(months[11]).toMatchObject({ periodLabel: 'Tháng 12', topup: 50000 });
    expect(revenueByPeriod(rows, 'quarter', 2026).map(row => row.net)).toEqual([85000, -5000, 0, 0]);
    expect(revenueByPeriod(rows, 'year', 2026)).toMatchObject([{ periodLabel: 'Năm 2026', net: 80000, topup: 50000 }]);
    expect(revenueByPeriod(rows, 'year', 2025)[0].net).toBe(100000);
  });
  it('rolls up product sales by category and retains rows without catalog data', () => {
    const items = [{ id: 'rice', revenue: 40000, quantity: 2 }, { id: 'noodles', revenue: 35000, quantity: 1 },
      { id: 'fries', revenue: 25000, quantity: 1 }, { id: 'old', revenue: 10000, quantity: 1 }];
    const catalog = [{ id: 'rice', categoryId: 'food', price: 99000 }, { id: 'noodles', categoryId: 'food' },
      { id: 'fries', categoryId: 'snack' }];
    const categories = [{ id: 'food', name: 'Thức ăn' }, { id: 'snack', name: 'Đồ ăn nhanh' }];
    expect(groupCategoryRevenue(items, catalog, categories)).toEqual([
      { id: 'food', name: 'Thức ăn', revenue: 75000, quantity: 3, products: items.slice(0, 2) },
      { id: 'snack', name: 'Đồ ăn nhanh', revenue: 25000, quantity: 1, products: items.slice(2, 3) },
      { id: 'uncategorized', name: 'Chưa phân loại', revenue: 10000, quantity: 1, products: items.slice(3) },
    ]);
    expect(groupCategoryRevenue([], catalog, categories)).toEqual([]);
  });
  it('separates wallet funding and subtracts refunds without summing unrelated records', () => {
    const rows: Row[] = [
      { id: 'rental', type: 'Rental', amount: 20000 }, { id: 'food', type: 'FoodOrder', amount: 35000 },
      { id: 'refund', type: 'Refund', amount: 10000 }, { id: 'topup', type: 'TopUp', amount: 200000 },
      { id: 'other', type: 'Pending', amount: 900000 },
    ];
    expect(revenue(rows)).toEqual({ rental: 20000, food: 35000, refund: 10000, withdraw: 0, net: 45000, topup: 200000 });
    expect(revenue(rows.filter(row => row.type !== 'TopUp')).net).toBe(revenue(rows).net);
  });
  it('allows a refund-only reporting period to have negative net revenue', () => {
    expect(revenue([{ id: 'refund', type: 'Refund', amount: 50000 }])).toEqual({ rental: 0, food: 0, refund: 50000, withdraw: 0, net: -50000, topup: 0 });
    expect(revenue([])).toEqual({ rental: 0, food: 0, refund: 0, withdraw: 0, net: 0, topup: 0 });
  });
  it('does not modify source transactions while aggregating', () => {
    const row = Object.freeze({ id: 'tx', type: 'Rental', amount: 15000 });
    expect(revenue([row]).net).toBe(15000); expect(row.amount).toBe(15000);
  });
});

describe('local calendar date filter', () => {
  const instant = (day: number, hour: number, minute = 0) => new Date(2026, 9, day, hour, minute).toISOString();
  const rows: Row[] = [
    { id: 'before', createdAt: instant(2, 23, 59) }, { id: 'start', createdAt: instant(3, 0) },
    { id: 'end', createdAt: instant(3, 23, 59) }, { id: 'after', createdAt: instant(4, 0) },
    { id: 'missing' }, { id: 'invalid', createdAt: 'not-a-date' },
  ];
  it('includes both boundaries of the selected browser-local calendar day', () => {
    expect(filterDates(rows, '2026-10-03', '2026-10-03').map(row => row.id)).toEqual(['start', 'end']);
  });
  it('handles open bounds, reversed ranges and missing timestamps explicitly', () => {
    expect(filterDates(rows, '', '2026-10-03').map(row => row.id)).toEqual(['before', 'start', 'end']);
    expect(filterDates(rows, '2026-10-03', '').map(row => row.id)).toEqual(['start', 'end', 'after']);
    expect(filterDates(rows, '2026-10-04', '2026-10-03')).toEqual([]);
    expect(filterDates(rows, '', '')).toEqual(rows);
  });
  it('filters a specified source field without using an unrelated timestamp', () => {
    expect(filterDates([{ id: 'leave', createdAt: instant(1, 12), startDate: instant(3, 8) }], '2026-10-03', '2026-10-03', 'startDate')).toHaveLength(1);
  });
});

describe('CSV spreadsheet compatibility and formula escaping', () => {
  const columns = [{ key: 'value', label: 'Giá trị' }];
  it.each(['=SUM(A1:A2)', '+1+1', '-1+1', '@SUM(A1:A2)', '\t=1+1', '\r=1+1'])('escapes a formula-like cell %j', value => {
    expect(csvText([{ id: 'cell', value }], columns)).toBe(`\uFEFF"Giá trị"\r\n"'${value}"`);
  });
  it('retains Unicode, commas, multiline text and quotes in quoted cells', () => {
    expect(csvText([{ id: 'cell', value: 'Khách "Huy", dòng 1\ndòng 2' }], columns)).toBe('\uFEFF"Giá trị"\r\n"Khách ""Huy"", dòng 1\ndòng 2"');
  });
  it('applies the same escaping to column labels and handles missing values', () => {
    expect(csvText([{ id: 'row', value: null }], [{ key: 'value', label: '=Header' }])).toBe('\uFEFF"\'=Header"\r\n""');
  });
  it('exports only requested columns in requested order without mutation', () => {
    const row = Object.freeze({ id: 'r', name: 'Linh', amount: 25000, hidden: 'not exported' });
    expect(csvText([row], [{ key: 'amount', label: 'Số tiền' }, { key: 'name', label: 'Khách' }])).toBe('\uFEFF"Số tiền","Khách"\r\n"25000","Linh"');
  });
});


describe('dashboard operational total', () => {
  it('adds approved funding to recognized sales without changing service revenue', () => {
    const rows = [{ id:'t', type:'TopUp', amount:50000 }, { id:'f', type:'FoodOrder', amount:15000 }, { id:'r', type:'Rental', amount:1000 }];
    expect(dashboardRevenue(rows).total).toBe(66000);
    expect(revenue(rows).net).toBe(16000);
  });
});


describe('invoice recognition order', () => {
  it('sorts UTC instants across midnight and uses global sequence for equal times', () => {
    const rows = [
      { id: 'invoice-topup-008', createdAt: '2026-11-03T18:55:43Z', recordedSequence: 8 },
      { id: 'invoice-order-012', createdAt: '2026-11-03T23:31:00Z', recordedSequence: 22 },
      { id: 'invoice-session-017', createdAt: '2026-11-03T23:32:24Z', recordedSequence: 23 },
      { id: 'invoice-topup-024', createdAt: '2026-11-03T23:32:24Z', recordedSequence: 24 },
    ];
    expect(newestRecordedFirst(rows).map(x => x.id)).toEqual(['invoice-topup-024','invoice-session-017','invoice-order-012','invoice-topup-008']);
    expect(rows[0].id).toBe('invoice-topup-008');
  });
});


describe('order and ledger chronology', () => {
  it('places new UTC orders and transactions before older imported rows', () => {
    const rows = [
      { id:'order-006', createdAt:'2026-11-03T18:55:43Z' },
      { id:'order-013', createdAt:'2026-11-04T00:34:43Z' },
      { id:'order-012', createdAt:'2026-11-03T23:29:55Z' },
    ];
    expect(newestRecordedFirst(rows).map(x=>x.id)).toEqual(['order-013','order-012','order-006']);
    expect(newestRecordedFirst([{id:'tx-9',createdAt:rows[0].createdAt},{id:'tx-51',createdAt:rows[0].createdAt}])[0].id).toBe('tx-51');
  });
  it('compares full timestamps across days and equivalent UTC offsets', () => {
    expect(compareTimestamps('2026-11-04T00:34:43Z','2026-11-03T23:29:55Z')).toBeGreaterThan(0);
    expect(compareTimestamps('2026-11-04T00:34:43Z','2026-11-04T07:34:43+07:00')).toBe(0);
  });
});
