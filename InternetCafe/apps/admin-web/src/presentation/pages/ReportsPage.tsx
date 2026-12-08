import { useEffect, useRef, useState } from 'react';
import { Alert, Button, Card, Col, Divider, Row as GridRow, Select, Space, Table, Tabs, Tag, Typography } from 'antd';
import { BankOutlined, CalendarOutlined, ClockCircleOutlined, CloseOutlined, DownloadOutlined, ReloadOutlined, RollbackOutlined, ShoppingCartOutlined, TeamOutlined } from '@ant-design/icons';
import { Bar, BarChart, CartesianGrid, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts';
import { DateFilter, EmptyState, Metric, PageTitle, PrintButton, Value, displayValue, useCafe } from '../components/components';
import { CategoryRevenueChart, RevenuePeriodChart } from '../components/RevenueCharts';
import { downloadCsv, filterDates, labels, localReportDay, money, revenue, type RevenuePeriod, type Row, type Workspace } from '../../application/domain';

import { reportNumber as number, reportText as text, summarizeRevenueReport } from '../../application/reports';

type ReportColumn = { key: string; label: string; currency?: boolean; reference?: boolean };
type ReportMode = 'all' | 'today' | 'custom' | RevenuePeriod;
const reportButtons: { value: Exclude<ReportMode, 'custom'>; label: string }[] = [
  { value: 'all', label: 'Tất cả' }, { value: 'today', label: 'Hôm nay' },
  { value: 'month', label: 'Tháng' }, { value: 'quarter', label: 'Quý' }, { value: 'year', label: 'Năm' },
];
const periodLabels = { month: 'tháng', quarter: 'quý', year: 'năm' };
const revenueColumns = [
  { key: 'rental', label: 'Giờ chơi', currency: true }, { key: 'food', label: 'F&B', currency: true },
  { key: 'refund', label: 'Hoàn tiền', currency: true }, { key: 'net', label: 'Doanh thu thuần', currency: true },
  { key: 'topup', label: 'Nạp vào ví', currency: true }, { key: 'withdraw', label: 'Rút tiền ví', currency: true },
] as const;
function fullYears(value: unknown, asOf: string): number | null {
  if (!value) return null;
  const source = String(value).slice(0, 10);
  if (!/^\d{4}-\d{2}-\d{2}$/.test(source) || Number.isNaN(Date.parse(source)) || source > asOf) return null;
  return Number(asOf.slice(0, 4)) - Number(source.slice(0, 4)) - (asOf.slice(5) < source.slice(5) ? 1 : 0);
}
function countGroups(rows: Row[], field: string): Row[] {
  const groups = new Map<string, number>();
  for (const row of rows) { const name = text(row[field]); groups.set(name, (groups.get(name) ?? 0) + 1); }
  return [...groups].map(([name, count]) => ({ id: name, name: labels[name] || name, count })).sort((a, b) => b.count - a.count);
}
function ReportTable({ title, rows, columns, workspace, description }: { title: string; rows: Row[]; columns: ReportColumn[]; workspace: Workspace; description?: string }) {
  const printable = rows.map(row => ({ id: row.id, ...Object.fromEntries(columns.map(column => [column.label, column.currency ? money(row[column.key]) : column.reference ? displayValue(column.key, row[column.key], workspace) : text(row[column.key], '—')])) }));
  const exportRows = rows.map(row => ({ ...row, ...Object.fromEntries(columns.filter(column => column.reference).map(column => [column.key, displayValue(column.key, row[column.key], workspace)])) }));
  return <Card title={title} style={{ marginTop: 20 }} extra={rows.length ? <Space wrap>
    <Button icon={<DownloadOutlined />} onClick={() => downloadCsv(title, exportRows, columns)}>CSV</Button>
    <PrintButton title={title} rows={printable} keys={columns.map(column => column.label)} workspace={workspace} />
  </Space> : undefined}>
    {description && <Typography.Paragraph type="secondary">{description}</Typography.Paragraph>}
    <Table<Row> rowKey="id" dataSource={rows} size="middle" scroll={{ x: 'max-content' }} pagination={{ defaultPageSize: 8, showSizeChanger: false, hideOnSinglePage: true }} locale={{ emptyText: <EmptyState /> }}
      columns={columns.map(column => ({ key: column.key, dataIndex: column.key, title: column.label, align: column.currency ? 'right' as const : undefined, render: value => column.currency ? <span className="numeric">{money(value)}</span> : column.reference ? <Value k={column.key} value={value} workspace={workspace} /> : text(value, '—') }))} />
  </Card>;
}
function CountChart({ title, rows, color = '#26796a' }: { title: string; rows: Row[]; color?: string }) {
  return <Card title={title} style={{ height: '100%' }}>
    {rows.length ? <div role="img" aria-label={`${title}: ${rows.map(row => `${row.name} ${row.count}`).join(', ')}`}>
      <ResponsiveContainer width="100%" height={260} minWidth={0}><BarChart data={rows} margin={{ left: 4, right: 12, bottom: 18 }}>
        <CartesianGrid strokeDasharray="3 3" vertical={false} stroke="#e4ebe7" /><XAxis dataKey="name" interval={0} tick={{ fontSize: 11 }} /><YAxis allowDecimals={false} width={36} /><Tooltip /><Bar dataKey="count" name="Số lượng" fill={color} radius={[4, 4, 0, 0]} isAnimationActive={false} />
      </BarChart></ResponsiveContainer>
    </div> : <EmptyState />}
  </Card>;
}

export function ReportsPage() {
  const { workspace, session, refresh, loading } = useCafe();
  const [mode, setMode] = useState<ReportMode>('all');
  const [year, setYear] = useState(new Date().getFullYear());
  const [customRange, setCustomRange] = useState({ from: '', to: '' });
  const [selectedCategoryId, setSelectedCategoryId] = useState<string | null>(null);
  const detailRef = useRef<HTMLElement>(null);
  useEffect(() => {
    if (selectedCategoryId) detailRef.current?.focus({ preventScroll: window.matchMedia('(min-width: 1050px)').matches });
  }, [selectedCategoryId]);
  const closeCategoryDetail = () => {
    setSelectedCategoryId(null);
    requestAnimationFrame(() => document.getElementById(`category-revenue-${selectedCategoryId}`)?.focus());
  };

  const today = localReportDay(new Date().toISOString());
  const currentYear = Number(today.slice(0, 4));
  const grouped = mode === 'month' || mode === 'quarter' || mode === 'year';
  const range = grouped ? { from: year + '-01-01', to: year + '-12-31' }
    : mode === 'today' ? { from: today, to: today }
    : mode === 'custom' ? customRange : { from: '', to: '' };
  const { from, to } = range;
  const updateRange = (field: 'from' | 'to', value: string) => {
    const next = { ...range, [field]: value };
    setCustomRange(next);
    setMode(next.from || next.to ? 'custom' : 'all');
  };
  const isManager = ['Owner', 'Manager'].includes(session.user.role);
  const invalidRange = Boolean(from && to && from > to);
  const period = grouped ? 'Năm ' + year : mode === 'today' ? 'Hôm nay · ' + today
    : from || to ? (from || 'Đầu kỳ') + ' → ' + (to || 'Hiện tại') : 'Toàn bộ dữ liệu';
  const asOf = to && to < today ? to : today;
  const transactions = workspace.revenueTransactions ?? workspace.transactions ?? [];
  const years = [...new Set([currentYear, year, ...transactions.map(row => Number(localReportDay(row.createdAt).slice(0, 4)))
    .filter(value => value > 0)])].sort((a, b) => b - a);
  const { selectedTransactions, totals, daily, monthly, groupedRevenue, topMap, topProducts, categoryRevenue } =
    summarizeRevenueReport(workspace, from, to, grouped ? mode : null, year);
  const groupedColumns: ReportColumn[] = [
    { key: 'name', label: 'Khoản mục' },
    ...groupedRevenue.map(row => ({ key: row.id, label: row.periodLabel, currency: true })),
    ...(mode === 'month' || mode === 'quarter' ? [{ key: 'total', label: 'Tổng cộng', currency: true }] : []),
  ];
  const groupedRows = grouped ? revenueColumns.map(column => ({
    id: column.key,
    name: column.label,
    total: totals[column.key],
    ...Object.fromEntries(groupedRevenue.map(row => [row.id, row[column.key]])),
  })) : [];
  const selectedCategory = selectedCategoryId ? categoryRevenue.find(category => category.id === selectedCategoryId) : undefined;
  const selectedCategoryName = selectedCategory?.name
    ?? (selectedCategoryId === 'uncategorized' ? 'Chưa phân loại' : text(workspace.categories?.find(category => category.id === selectedCategoryId)?.name, 'Danh mục'));
  const activeCustomerIds = new Set(selectedTransactions.map(transaction => transaction.customerId));
  const customers: (Row & { spending: number; topup: number; age: number | string; ageGroup: string })[] = (workspace.customers ?? []).filter(customer => !invalidRange && (!(from || to) || activeCustomerIds.has(customer.id))).map(customer => {
    const age = fullYears(customer.dateOfBirth, asOf), spending = revenue(selectedTransactions.filter(transaction => transaction.customerId === customer.id));
    return { ...customer, age: age ?? 'Chưa có ngày sinh', ageGroup: age === null ? 'Chưa có ngày sinh' : age < 18 ? 'Dưới 18' : age <= 24 ? '18–24' : age <= 34 ? '25–34' : '35+', spending: spending.net, topup: spending.topup };
  });
  const hobbyRows: Row[] = customers.flatMap(customer => [...new Set(text(customer.hobbies).split(/[,;]/).map(value => value.trim()).filter(Boolean))].map((name, index) => ({ id: `${customer.id}-${index}`, name })));
  const inventory = invalidRange ? [] : filterDates(workspace.inventory ?? [], from, to);
  const stock: Row[] = (workspace.products ?? []).map(product => ({ ...product, imported: inventory.filter(row => row.productId === product.id && row.type === 'Import').reduce((sum, row) => sum + number(row.quantity), 0), exported: inventory.filter(row => row.productId === product.id && row.type === 'Export').reduce((sum, row) => sum + number(row.quantity), 0), salesQuantity: number(topMap.get(product.id)?.quantity) }));
  const materials: Row[] = workspace.materials ?? [];
  const lowMaterials = materials.filter(m => number(m.stockQuantity) <= number(m.reorderLevel));
  const totalMaterialValue = materials.reduce((sum, m) => sum + number(m.stockQuantity) * number(m.unitCost), 0);
  const monthlyLeaves = filterDates(workspace.leaves ?? [], from, to, 'startDate');
  const employees: Row[] = (workspace.employees ?? []).filter(employee => !employee.joinedAt || String(employee.joinedAt).slice(0, 10) <= asOf).map(employee => {
    const age = fullYears(employee.dateOfBirth, asOf), years = fullYears(employee.joinedAt, asOf);
    return { ...employee, age: age ?? 'Chưa có ngày sinh', ageGroup: age === null ? 'Chưa có ngày sinh' : age < 25 ? 'Dưới 25' : age < 35 ? '25–34' : age < 45 ? '35–44' : '45+', tenure: years === null ? 'Chưa có ngày vào làm' : `${years} năm`, tenureGroup: years === null ? 'Chưa có ngày vào làm' : years < 1 ? 'Dưới 1 năm' : years < 3 ? '1–2 năm' : years < 5 ? '3–4 năm' : 'Từ 5 năm' };
  });
  const metric = (title: string, value: string | number, note: string, icon: React.ReactNode) => <Col xs={24} sm={12} xl={6}><Metric title={title} value={value} note={note} icon={icon} /></Col>;
  const commonColumns: ReportColumn[] = [{ key: 'id', label: 'Mã' }, { key: 'createdAt', label: 'Thời điểm', reference: true }];

  const revenueTab = <>
    <GridRow className="revenue-report-metrics" gutter={[16, 16]}>
      {metric('Doanh thu giờ chơi', money(totals.rental), 'Giao dịch Rental đã ghi nhận', <ClockCircleOutlined />)}
      {metric('Doanh thu F&B', money(totals.food), 'Giá trị đặt món trước hoàn tiền', <ShoppingCartOutlined />)}
      {metric('Hoàn tiền', money(totals.refund), 'Trừ khỏi doanh thu trong kỳ', <RollbackOutlined />)}
      {metric('Doanh thu thuần', money(totals.net), 'Giờ chơi + F&B − hoàn tiền', <BankOutlined />)}
    </GridRow>
    <Alert style={{ margin: '20px 0' }} type="info" showIcon title={`Nạp vào ví: ${money(totals.topup)} · Rút/trả lại tiền ví: ${money(totals.withdraw)} — theo dõi biến động dòng tiền ví riêng.`} description="Doanh thu lấy từ giao dịch đã ghi sổ (Giờ chơi + F&B − Hoàn tiền đơn). Khoản hoàn của kỳ trước có thể làm doanh thu kỳ đang chọn âm." />
    {grouped ? <div className="revenue-period-grid">
      <ReportTable title={'Bảng doanh thu theo ' + periodLabels[mode]} rows={groupedRows} workspace={workspace} columns={groupedColumns} />
      <Card title={'Diễn biến doanh thu theo ' + periodLabels[mode]} extra={<Tag>{period}</Tag>} style={{ marginTop: 20 }}>
        <RevenuePeriodChart rows={groupedRevenue} timeKey="periodLabel" />
      </Card>
    </div> : <Card title="Diễn biến doanh thu theo ngày" extra={<Tag>{period}</Tag>}>
      <RevenuePeriodChart rows={daily} timeKey="date" />
    </Card>}
    <CategoryRevenueChart rows={categoryRevenue} period={period} selectedId={selectedCategoryId} onSelect={setSelectedCategoryId} />
    {!grouped && <ReportTable title={`Doanh thu theo ngày · ${period}`} rows={daily} workspace={workspace} columns={[{ key: 'date', label: 'Ngày' }, ...revenueColumns]} />}
    {!grouped && mode !== "today" && monthly.length > 0 && (
      <Card title="Tổng hợp doanh thu theo tháng" extra={<Tag color="blue">{monthly.length} tháng ghi nhận</Tag>} style={{ marginTop: 20 }}>
        <RevenuePeriodChart rows={monthly} timeKey="month" />
        <ReportTable title="Bảng tổng hợp doanh thu theo tháng" rows={monthly} workspace={workspace} columns={[{ key: 'month', label: 'Tháng' }, ...revenueColumns]} />
      </Card>
    )}
    <ReportTable title={`Món bán nhiều · ${period}`} rows={topProducts} workspace={workspace} description="Tổng hợp các đơn đã phục vụ theo đơn giá ghi trên đơn" columns={[{ key: 'name', label: 'Sản phẩm' }, { key: 'quantity', label: 'Số lượng đặt' }, { key: 'revenue', label: 'Giá trị món', currency: true }]} />
    <ReportTable title={`Chi tiết giao dịch · ${period}`} rows={selectedTransactions} workspace={workspace} columns={[...commonColumns, { key: 'customerId', label: 'Khách hàng', reference: true }, { key: 'type', label: 'Loại', reference: true }, { key: 'amount', label: 'Số tiền', currency: true }, { key: 'referenceId', label: 'Tham chiếu' }]} />
  </>;
  const customerTab = <>
    <Alert type="info" showIcon style={{ marginBottom: 20 }} title={from || to ? 'Nhóm khách có giao dịch trong khoảng ngày đã chọn' : 'Toàn bộ hồ sơ khách đang được phép xem'} description={`Tuổi tính đến ${asOf}. Hạng và sở thích là thông tin hồ sơ hiện tại; DTO chưa có ngày đăng ký để thống kê khách mới theo kỳ.`} />
    <GridRow gutter={[16, 16]}>
      {metric('Khách trong báo cáo', customers.length, from || to ? 'Có ít nhất một giao dịch trong kỳ' : 'Toàn bộ hồ sơ được cấp quyền', <TeamOutlined />)}
      {metric('Khách hoạt động', customers.filter(row => row.status === 'Active').length, 'Trạng thái hồ sơ hiện tại', <TeamOutlined />)}
      {metric('Chi tiêu thuần', money(customers.reduce((sum, row) => sum + row.spending, 0)), 'Giờ chơi + món − hoàn', <ShoppingCartOutlined />)}
      {metric('Đã nạp trong kỳ', money(customers.reduce((sum, row) => sum + row.topup, 0)), 'Tách khỏi chi tiêu', <BankOutlined />)}
    </GridRow>
    <GridRow gutter={[16, 16]} style={{ marginTop: 20 }}><Col xs={24} lg={8}><CountChart title="Hạng thành viên" rows={countGroups(customers, 'tier')} /></Col><Col xs={24} lg={8}><CountChart title="Nhóm tuổi" rows={countGroups(customers, 'ageGroup')} /></Col><Col xs={24} lg={8}><CountChart title="Sở thích · một khách có thể chọn nhiều" rows={countGroups(hobbyRows, 'name')} /></Col></GridRow>
    <ReportTable title={`Hồ sơ và hoạt động khách · ${period}`} rows={customers} workspace={workspace} columns={[{ key: 'fullName', label: 'Khách hàng' }, { key: 'age', label: 'Tuổi' }, { key: 'hobbies', label: 'Sở thích' }, { key: 'tier', label: 'Hạng', reference: true }, { key: 'status', label: 'Trạng thái', reference: true }, { key: 'spending', label: 'Chi tiêu thuần', currency: true }, { key: 'topup', label: 'Nạp trong kỳ', currency: true }]} />
  </>;
  const inventoryTab = <>
    <Alert type="info" showIcon style={{ marginBottom: 20 }} title="Nhập/xuất theo kỳ, tồn kho là số hiện tại" description="Xuất kho thủ công và lượng món được đặt được trình bày riêng. Seed không có sổ kho mở đầu đầy đủ; báo cáo không suy ngược tồn lịch sử hay định giá vốn từ giá bán." />
    <GridRow gutter={[16, 16]}>
      {metric('Nhập trong kỳ', inventory.filter(row => row.type === 'Import').reduce((sum, row) => sum + number(row.quantity), 0), 'Tổng đơn vị hàng nhập', <ShoppingCartOutlined />)}
      {metric('Xuất thủ công', inventory.filter(row => row.type === 'Export').reduce((sum, row) => sum + number(row.quantity), 0), 'Không gồm tự động giữ hàng cho đơn', <ShoppingCartOutlined />)}
      {metric('Tồn hiện tại', stock.reduce((sum, row) => sum + number(row.stock), 0), 'Ảnh chụp kho; không phụ thuộc bộ lọc ngày', <BankOutlined />)}
      {metric('Mặt hàng sắp hết', stock.filter(row => row.active && number(row.stock) <= 5).length, 'Đang bán, tồn không quá 5', <ShoppingCartOutlined />)}
    </GridRow>
    <ReportTable title={`Tồn hiện tại và biến động · ${period}`} rows={stock} workspace={workspace} columns={[{ key: 'name', label: 'Sản phẩm' }, { key: 'categoryId', label: 'Danh mục', reference: true }, { key: 'stock', label: 'Tồn hiện tại' }, { key: 'imported', label: 'Nhập trong kỳ' }, { key: 'exported', label: 'Xuất thủ công' }, { key: 'salesQuantity', label: 'Đặt món chưa hủy' }, { key: 'active', label: 'Đang bán', reference: true }]} />
    <ReportTable title={`Chi tiết kho · ${period}`} rows={inventory} workspace={workspace} columns={[...commonColumns, { key: 'productId', label: 'Sản phẩm', reference: true }, { key: 'supplierId', label: 'Nhà cung cấp', reference: true }, { key: 'type', label: 'Loại', reference: true }, { key: 'quantity', label: 'Số lượng' }, { key: 'note', label: 'Ghi chú' }]} />
    <Divider style={{ marginTop: 30, fontSize: 16, fontWeight: 600 }}>Hoạch định Nguyên vật liệu & Tồn kho sản xuất (MRP)</Divider>
    <GridRow gutter={[16, 16]}>
      {metric('Tổng loại NVL', materials.length, 'Danh mục nguyên vật liệu pha chế & F&B', <ShoppingCartOutlined />)}
      {metric('NVL dưới định mức', lowMaterials.length, 'Cần lên kế hoạch mua sắm / nhập kho', <RollbackOutlined />)}
      {metric('Tổng giá trị kho NVL', money(totalMaterialValue), 'Định giá theo đơn giá vốn nhập', <BankOutlined />)}
    </GridRow>
    <ReportTable title="Báo cáo Tồn kho Nguyên vật liệu (Kho NVL - MRP)" rows={materials} workspace={workspace} description="Bảng theo dõi tồn kho thực tế so với định mức tồn tối thiểu (Reorder Level) để kịp thời mua sắm nguyên vật liệu." columns={[{ key: 'code', label: 'Mã NVL' }, { key: 'name', label: 'Tên nguyên vật liệu' }, { key: 'unit', label: 'ĐVT' }, { key: 'stockQuantity', label: 'Tồn thực tế' }, { key: 'reorderLevel', label: 'Mức an toàn tối thiểu' }, { key: 'unitCost', label: 'Đơn giá vốn', currency: true }, { key: 'supplierName', label: 'Nhà cung cấp' }, { key: 'status', label: 'Trạng thái', reference: true }]} />
  </>;
  const hrTab = <>
    <Alert type="info" showIcon style={{ marginBottom: 20 }} title={`Hồ sơ nhân sự và thâm niên đến ${asOf}`} description="Phân nhóm dùng hồ sơ hiện tại và ngày vào làm. Thống kê cơ cấu nhân sự theo phòng ban, vị trí, trình độ, thâm niên và quỹ lương cơ bản." />
    <GridRow gutter={[16, 16]}>
      {metric('Tổng nhân sự', employees.length, 'Có ngày vào làm không sau mốc báo cáo', <TeamOutlined />)}
      {metric('Đang làm việc', employees.filter(row => row.status === 'Active').length, 'Trạng thái hoạt động', <TeamOutlined />)}
      {metric('Đã thôi việc / Tạm dừng', employees.filter(row => row.status !== 'Active').length, 'Trạng thái Inactive / Suspended', <RollbackOutlined />)}
      {metric('Tổng quỹ lương cơ bản', money(employees.filter(row => row.status === 'Active').reduce((sum, row) => sum + number(row.baseSalary), 0)), 'Lương cơ bản tháng của nhân sự đang làm', <BankOutlined />)}
    </GridRow>
    <GridRow gutter={[16, 16]} style={{ marginTop: 20 }}><Col xs={24} lg={12}><CountChart title="Phòng ban" rows={countGroups(employees, 'department')} /></Col><Col xs={24} lg={12}><CountChart title="Vị trí công việc" rows={countGroups(employees, 'position')} /></Col><Col xs={24} lg={12}><CountChart title="Trình độ" rows={countGroups(employees, 'qualification')} /></Col><Col xs={24} lg={12}><CountChart title="Thâm niên" rows={countGroups(employees, 'tenureGroup')} /></Col></GridRow>
    {employees.some(row => typeof row.age === 'number') ? <div style={{ marginTop: 20 }}><CountChart title="Tuổi nhân sự có ngày sinh" rows={countGroups(employees, 'ageGroup')} /></div> : <Alert style={{ marginTop: 20 }} type="warning" showIcon title="Chưa thể thống kê tuổi nhân viên" description="DTO nhân viên hiện chưa có dateOfBirth. Báo cáo giữ thông tin này là thiếu dữ liệu; cần backend bổ sung trường ngày sinh." />}
    <ReportTable title={`Nhân sự đến ${asOf}`} rows={employees} workspace={workspace} columns={[{ key: 'fullName', label: 'Nhân viên' }, { key: 'department', label: 'Phòng ban' }, { key: 'position', label: 'Vị trí' }, { key: 'qualification', label: 'Trình độ' }, { key: 'joinedAt', label: 'Ngày vào làm' }, { key: 'tenure', label: 'Thâm niên' }, { key: 'age', label: 'Tuổi' }, { key: 'baseSalary', label: 'Lương cơ bản', currency: true }, { key: 'status', label: 'Trạng thái', reference: true }]} />
    <ReportTable title={`Thống kê Nghỉ phép trong kỳ · ${period}`} rows={monthlyLeaves} workspace={workspace} description="Tổng hợp đơn nghỉ phép thường niên, nghỉ ốm, thai sản và nghỉ việc." columns={[{ key: 'employeeId', label: 'Nhân viên', reference: true }, { key: 'type', label: 'Loại nghỉ', reference: true }, { key: 'startDate', label: 'Từ ngày' }, { key: 'endDate', label: 'Đến ngày' }, { key: 'reason', label: 'Lý do' }, { key: 'status', label: 'Trạng thái', reference: true }]} />
  </>;

  return <div className={selectedCategoryId ? "revenue-report-split" : undefined}>
    <div className="revenue-report-main">
    <PageTitle eyebrow="INTERNETCAFE / BÁO CÁO" title="Báo cáo vận hành" description="Tổng hợp dữ liệu được cấp quyền từ hệ thống demo. Chọn kỳ và xuất từng bảng đang xem." actions={<Button icon={<ReloadOutlined />} loading={loading} onClick={() => void refresh()}>Làm mới</Button>} />
    <div className="reports-toolbar-card">
      <div className="toolbar-left">
        <DateFilter from={from} to={to} onFrom={value => updateRange('from', value)} onTo={value => updateRange('to', value)} />
        <Space.Compact className="preset-buttons">
          {reportButtons.map(({ value, label }) => <Button key={value} size="middle"
            type={mode === value ? 'primary' : 'default'} aria-pressed={mode === value}
            onClick={() => setMode(value)}>{label}</Button>)}
        </Space.Compact>
        {grouped && <div className="report-year-picker">
          <label htmlFor="report-year">Năm báo cáo</label>
          <Select id="report-year" value={year} onChange={setYear}
            options={years.map(value => ({ value, label: String(value) }))} />
        </div>}
      </div>
      <div className="toolbar-right">
        <Tag color="cyan" variant="filled" className="toolbar-source-tag">Nguồn: SQL Server</Tag>
        <span className="toolbar-period-badge">
          <CalendarOutlined /> {period}
        </span>
      </div>
    </div>
    {invalidRange && <Alert style={{ marginBottom: 20 }} type="error" showIcon title="Ngày bắt đầu phải trước hoặc bằng ngày kết thúc." />}
    <Tabs onChange={() => setSelectedCategoryId(null)} items={[{ key: 'revenue', label: 'Doanh thu & món bán', children: revenueTab }, { key: 'customers', label: 'Khách hàng', children: customerTab }, ...(isManager ? [{ key: 'inventory', label: 'Nhập · xuất · tồn', children: inventoryTab }, { key: 'hr', label: 'Nhân sự & ca làm', children: hrTab }] : [])]} />
    </div>
    {selectedCategoryId && <aside ref={detailRef} tabIndex={-1} className="revenue-category-detail"
      aria-label={'Chi tiết doanh thu ' + selectedCategoryName}>
      <Card title="Chi tiết doanh thu F&B" extra={<Button icon={<CloseOutlined />}
        aria-label="Đóng chi tiết doanh thu" onClick={closeCategoryDetail} />}>
        <Typography.Title level={3}>{selectedCategoryName}</Typography.Title>
        <Tag>{period}</Tag>
        <div className="category-detail-totals">
          <div><Typography.Text type="secondary">Doanh thu danh mục</Typography.Text>
            <strong>{money(selectedCategory?.revenue ?? 0)}</strong></div>
          <div><Typography.Text type="secondary">Số lượng món</Typography.Text>
            <strong>{selectedCategory?.quantity ?? 0}</strong></div>
        </div>
        <ReportTable title="Doanh thu từng mặt hàng" rows={selectedCategory?.products ?? []} workspace={workspace}
          description="Đơn đã phục vụ, tính theo đơn giá ghi trên đơn."
          columns={[{ key: 'name', label: 'Mặt hàng' }, { key: 'quantity', label: 'Số lượng' },
            { key: 'revenue', label: 'Doanh thu', currency: true }]} />
      </Card>
    </aside>}
  </div>;
}
