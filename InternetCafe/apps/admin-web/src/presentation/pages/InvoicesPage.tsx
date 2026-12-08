import { useEffect, useMemo, useRef, useState } from 'react';
import { App, Button, Card, Col, Descriptions, Input, Modal, Row, Select, Space, Statistic, Table, Tag, Tooltip, Typography } from 'antd';
import type { ColumnsType } from 'antd/es/table';
import {
  CloseOutlined,
  FileExcelOutlined,
  PrinterOutlined,
  SearchOutlined,
  ReloadOutlined,
  DollarOutlined,
  CoffeeOutlined,
  ClockCircleOutlined,
  WalletOutlined
} from '@ant-design/icons';
import { listInvoices, type Invoice } from '../../data-access/invoicesApi';
import { exportInvoices, filterInvoices, statusLabel, summarizeInvoices, typeLabel } from '../../application/invoices';
import { useQuery } from '@tanstack/react-query';
import { dateTime, money } from '../../application/domain';
import { DateFilter, EmptyState, PageTitle } from '../components/components';

const { Text } = Typography;

const typeColor: Record<Invoice['invoiceType'], string> = {
  TopUp: 'cyan',
  FoodOrder: 'orange',
  SessionRental: 'purple'
};
function InvoiceDetails({ invoice, onClose, onPrint }: { invoice: Invoice; onClose: () => void; onPrint: () => void }) {
  return <Card title="Chi tiết hóa đơn" extra={<Button icon={<CloseOutlined />} aria-label="Đóng chi tiết hóa đơn" onClick={onClose} />}>
    <div className="invoice-detail-total">
      <Text type="secondary">Tổng thanh toán</Text>
      <strong>{money(invoice.totalAmount)}</strong>
      <Tag color={invoice.status === 'Refunded' ? 'red' : 'green'}>{statusLabel(invoice.status)}</Tag>
    </div>
    <Typography.Title level={5}>{invoice.invoiceType === 'FoodOrder' ? 'Sản phẩm' : 'Nội dung thanh toán'}</Typography.Title>
    {invoice.details?.length ? <ul className="invoice-detail-items">
      {invoice.details.map((item, index) => <li key={index}>
        <div>
          <strong>{item.itemName}</strong>
          <Text type="secondary">{item.quantity} × {money(item.unitPrice)}</Text>
        </div>
        <strong className="invoice-detail-amount">{money(item.subtotal)}</strong>
      </li>)}
    </ul> : <EmptyState description="Hóa đơn chưa có dòng chi tiết." />}
    <Descriptions column={1} size="small" items={[
      { key: 'code', label: 'Mã hóa đơn', children: invoice.invoiceCode },
      { key: 'type', label: 'Loại dịch vụ', children: typeLabel[invoice.invoiceType] },
      { key: 'date', label: 'Thời gian lập', children: dateTime(invoice.createdAt) },
      { key: 'customer', label: 'Khách hàng', children: invoice.customerName },
      ...(invoice.computerId ? [{ key: 'computer', label: 'Máy trạm', children: invoice.computerId }] : []),
      { key: 'cashier', label: 'Người lập / Thu ngân', children: invoice.cashierName || 'Hệ thống tự động' },
    ]} />
    <Button className="invoice-detail-print" icon={<PrinterOutlined />} onClick={onPrint}>Xem / In K80</Button>
  </Card>;
}

export function InvoicesPage() {
  const { message } = App.useApp();
  const { data: invoices = [], isFetching: loading, error: invoicesError, refetch: loadInvoices } = useQuery({
    queryKey: ['invoices'], queryFn: listInvoices, refetchInterval: 5000
  });
  const [search, setSearch] = useState('');
  const [typeFilter, setTypeFilter] = useState<Invoice['invoiceType'] | undefined>();
  const [fromDate, setFromDate] = useState('');
  const [toDate, setToDate] = useState('');
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [printInvoice, setPrintInvoice] = useState<Invoice | null>(null);
  const detailRef = useRef<HTMLElement>(null);
  const selectedInvoice = invoices.find(invoice => invoice.id === selectedId);
  useEffect(() => {
    if (selectedId) detailRef.current?.focus({ preventScroll: window.matchMedia('(min-width: 1150px)').matches });
  }, [selectedId]);

  useEffect(() => {
    if (invoicesError) void message.error(invoicesError.message || 'Không thể tải danh sách hóa đơn.');
  }, [invoicesError, message]);

  const filteredRows = useMemo(() => filterInvoices(invoices, search, typeFilter, fromDate, toDate),
    [invoices, search, typeFilter, fromDate, toDate]);
  const stats = useMemo(() => summarizeInvoices(filteredRows), [filteredRows]);

  const handlePrint = () => {
    window.print();
  };
  const amountColumn: ColumnsType<Invoice>[number] = {
    title: 'Tổng thanh toán',
    dataIndex: 'totalAmount',
    key: 'totalAmount',
    align: 'right',
    render: val => <Text strong style={{ color: '#52c41a' }}>{money(val)}</Text>
  };
  const dateColumn: ColumnsType<Invoice>[number] = {
    title: 'Thời gian lập',
    dataIndex: 'createdAt',
    key: 'createdAt',
    render: val => dateTime(val)
  };
  const statusColumn: ColumnsType<Invoice>[number] = {
    title: 'Trạng thái',
    dataIndex: 'status',
    key: 'status',
    render: status => (
      <Tag color={status === 'Refunded' ? 'red' : 'green'}>
        {statusLabel(status)}
      </Tag>
    )
  };
  const columns: ColumnsType<Invoice> = [
    {
      title: 'Mã hóa đơn',
      dataIndex: 'invoiceCode',
      key: 'invoiceCode',
      render: (code, row) => (
        <Space direction="vertical" size={0}>
          <Text strong style={{ color: '#38D9FF' }}>{code}</Text>
          <Text type="secondary" style={{ fontSize: 11 }}>{row.id}</Text>
        </Space>
      )
    },
    {
      title: 'Loại dịch vụ',
      dataIndex: 'invoiceType',
      key: 'invoiceType',
      render: (val: Invoice['invoiceType']) => (
        <Tag color={typeColor[val] || 'default'}>{typeLabel[val] || val}</Tag>
      )
    },
    {
      title: 'Khách hàng',
      dataIndex: 'customerName',
      key: 'customerName',
      render: (name, row) => (
        <Space direction="vertical" size={0}>
          <Text strong>{name}</Text>
          <Text type="secondary" style={{ fontSize: 11 }}>{row.customerId}</Text>
        </Space>
      )
    },
    {
      title: 'Máy trạm',
      dataIndex: 'computerId',
      key: 'computerId',
      render: cid => (cid ? <Tag color="blue">{cid}</Tag> : <Text type="secondary">—</Text>)
    },
    amountColumn,
    {
      title: 'Người lập / Thu ngân',
      dataIndex: 'cashierName',
      key: 'cashierName',
      render: val => <Text style={{ color: val ? '#e6f0ff' : '#b8cbea' }}>{val || 'Hệ thống tự động'}</Text>
    },
    dateColumn,
    statusColumn,
    {
      title: 'Thao tác',
      key: 'action',
      align: 'center',
      width: 146,
      render: (_, row) => (
        <Button
          type="primary"
          ghost
          size="small"
          icon={<PrinterOutlined />}
          onClick={event => {
            event.stopPropagation();
            setPrintInvoice(row);
          }}
        >
          Xem / In K80
        </Button>
      )
    }
  ];
  const compactColumns: ColumnsType<Invoice> = [
    {
      title: 'Mã hóa đơn',
      key: 'invoiceCode',
      render: (_, row) => <div className="invoice-row-identity">
        <Text strong className="invoice-row-code">{row.invoiceCode}</Text>
        <Text type="secondary">{row.customerName} · {typeLabel[row.invoiceType]}</Text>
      </div>,
    },
    { ...dateColumn, title: 'Thời gian' },
    { ...amountColumn, title: 'Số tiền' },
    statusColumn,
    {
      key: 'action',
      width: 44,
      align: 'center',
      render: (_, row) => <Tooltip title="Xem / In K80">
        <Button size="small" icon={<PrinterOutlined />} aria-label="Xem / In K80" onClick={event => {
          event.stopPropagation();
          setPrintInvoice(row);
        }} />
      </Tooltip>,
    },
  ];

  return (
    <>
      <PageTitle
        eyebrow="VẬN HÀNH"
        title="Quản lý Hóa đơn & Biên nhận"
        description="Tra cứu lịch sử thu chi, biên nhận nạp tiền, hóa đơn dịch vụ đồ ăn và giờ chơi máy trạm. Hỗ trợ xuất và in hóa đơn nhiệt chuẩn K80."
        actions={
          <Button icon={<ReloadOutlined />} onClick={() => void loadInvoices()} loading={loading}>
            Làm mới
          </Button>
        }
      />

      <Row className="invoice-summary" gutter={[16, 16]} style={{ marginBottom: 16 }}>
        <Col xs={24} sm={12} md={6}>
          <Card className="metric-card">
            <Statistic
              title={<span style={{ color: '#b8cbea' }}>Tổng doanh thu lọc</span>}
              value={stats.totalRevenue}
              formatter={val => money(Number(val))}
              prefix={<DollarOutlined style={{ color: '#52c41a' }} />}
            />
          </Card>
        </Col>
        <Col xs={24} sm={12} md={6}>
          <Card className="metric-card">
            <Statistic
              title={<span style={{ color: '#b8cbea' }}>Tiền nạp tài khoản</span>}
              value={stats.topUpTotal}
              formatter={val => money(Number(val))}
              prefix={<WalletOutlined style={{ color: '#13c2c2' }} />}
            />
          </Card>
        </Col>
        <Col xs={24} sm={12} md={6}>
          <Card className="metric-card">
            <Statistic
              title={<span style={{ color: '#b8cbea' }}>Dịch vụ F&B (Món ăn)</span>}
              value={stats.foodTotal}
              formatter={val => money(Number(val))}
              prefix={<CoffeeOutlined style={{ color: '#fa8c16' }} />}
            />
          </Card>
        </Col>
        <Col xs={24} sm={12} md={6}>
          <Card className="metric-card">
            <Statistic
              title={<span style={{ color: '#b8cbea' }}>Tiền giờ máy trạm</span>}
              value={stats.sessionTotal}
              formatter={val => money(Number(val))}
              prefix={<ClockCircleOutlined style={{ color: '#722ed1' }} />}
            />
          </Card>
        </Col>
      </Row>

        <Card className="data-card">
          <div className="table-toolbar invoice-filters" style={{ display: 'flex', gap: 12, marginBottom: 16, flexWrap: 'wrap' }}>
            <Input
              prefix={<SearchOutlined />}
              placeholder="Tìm theo mã HĐ, tên khách, mã máy..."
              allowClear
              value={search}
              onChange={e => setSearch(e.target.value)}
              style={{ width: 280 }}
            />
            <Select
              placeholder="Tất cả loại hóa đơn"
              allowClear
              value={typeFilter}
              onChange={setTypeFilter}
              style={{ width: 180 }}
              options={[
                { value: 'TopUp', label: 'Nạp tiền (TopUp)' },
                { value: 'FoodOrder', label: 'Dịch vụ F&B' },
                { value: 'SessionRental', label: 'Giờ chơi máy' }
              ]}
            />
            <DateFilter from={fromDate} to={toDate} onFrom={setFromDate} onTo={setToDate} />
            <Button onClick={() => { setSearch(''); setTypeFilter(undefined); setFromDate(''); setToDate(''); }}>
              Đặt lại bộ lọc
            </Button>
            <Button icon={<FileExcelOutlined />} disabled={!filteredRows.length} onClick={() => exportInvoices(filteredRows)}>
              Xuất Excel
            </Button>
          </div>

          <div className={selectedInvoice ? 'invoice-layout invoice-layout-split' : 'invoice-layout'}>
            <div className="invoice-list">
              {filteredRows.length === 0 && !loading ? (
                <EmptyState
                  description="Không có hóa đơn phù hợp với bộ lọc tìm kiếm hiện tại."
                />
              ) : (
                <Table<Invoice>
                  rowKey="id"
                  columns={selectedInvoice ? compactColumns : columns}
                  dataSource={filteredRows}
                  loading={loading}
                  rowClassName={row => row.id === selectedId ? 'invoice-row invoice-row-selected' : 'invoice-row'}
                  onRow={row => ({
                    tabIndex: 0,
                    id: `invoice-row-${row.id}`,
                    onClick: () => setSelectedId(row.id),
                    onKeyDown: event => {
                      if (event.target === event.currentTarget && (event.key === 'Enter' || event.key === ' ')) {
                        event.preventDefault();
                        setSelectedId(row.id);
                      }
                    },
                  })}
                  pagination={{ defaultPageSize: 15, showSizeChanger: true, pageSizeOptions: [15, 20, 50], showTotal: (total, range) => `${range[0]}-${range[1]} của ${total} hóa đơn` }}
                  scroll={{ x: selectedInvoice ? 475 : 1000 }}
                />
              )}
            </div>
            {selectedInvoice && <aside className="invoice-detail" ref={detailRef} tabIndex={-1}
              aria-label={`Chi tiết hóa đơn ${selectedInvoice.invoiceCode}`}>
              <InvoiceDetails invoice={selectedInvoice} onPrint={() => setPrintInvoice(selectedInvoice)} onClose={() => {
                setSelectedId(null);
                requestAnimationFrame(() => document.getElementById(`invoice-row-${selectedId}`)?.focus());
              }} />
            </aside>}
          </div>
        </Card>

      {/* Printable K80 Thermal Receipt Modal */}
      <Modal
        open={Boolean(printInvoice)}
        onCancel={() => setPrintInvoice(null)}
        footer={[
          <Button key="close" onClick={() => setPrintInvoice(null)}>
            Đóng
          </Button>,
          <Button key="print" type="primary" icon={<PrinterOutlined />} onClick={handlePrint}>
            In hóa đơn (K80)
          </Button>
        ]}
        width={420}
        destroyOnHidden
      >
        {printInvoice && (
          <div className="invoice-print" id="k80-receipt">
            <div className="receipt-header">
              <strong>CYBERCAFE GAMING</strong>
              <span>HỆ THỐNG PHÒNG MÁY CAO CẤP</span>
              <span>Hotline: 1900 8888 · Wifi: CyberCafe_5G (pass: 88888888)</span>
            </div>

            <div className="receipt-rule" />

            <h2>
              {printInvoice.invoiceType === 'TopUp'
                ? 'BIÊN NHẬN NẠP TIỀN'
                : printInvoice.invoiceType === 'FoodOrder'
                ? 'HÓA ĐƠN DỊCH VỤ F&B'
                : 'HÓA ĐƠN TIỀN GIỜ CHƠI'}
            </h2>

            <div className="receipt-meta">
              <span>Mã hóa đơn:</span>
              <strong>{printInvoice.invoiceCode}</strong>
            </div>
            <div className="receipt-meta">
              <span>Ngày giờ:</span>
              <span>{dateTime(printInvoice.createdAt)}</span>
            </div>
            <div className="receipt-meta">
              <span>Khách hàng:</span>
              <strong>{printInvoice.customerName} ({printInvoice.customerId})</strong>
            </div>
            {printInvoice.computerId && (
              <div className="receipt-meta">
                <span>Máy trạm:</span>
                <strong>{printInvoice.computerId}</strong>
              </div>
            )}
            <div className="receipt-meta">
              <span>Thu ngân / Lập bởi:</span>
              <span>{printInvoice.cashierName || 'Tự động (Hệ thống)'}</span>
            </div>

            <div className="receipt-rule" />

            <table className="receipt-items">
              <thead>
                <tr>
                  <th>Tên món / Dịch vụ</th>
                  <th style={{ textAlign: 'center' }}>SL</th>
                  <th>Đơn giá</th>
                  <th>T.Tiền</th>
                </tr>
              </thead>
              <tbody>
                {printInvoice.details && printInvoice.details.length > 0 ? (
                  printInvoice.details.map((item, idx) => (
                    <tr key={idx}>
                      <td>{item.itemName}</td>
                      <td style={{ textAlign: 'center' }}>{item.quantity}</td>
                      <td>{money(item.unitPrice)}</td>
                      <td>{money(item.subtotal)}</td>
                    </tr>
                  ))
                ) : (
                  <tr>
                    <td colSpan={3}>
                      {printInvoice.invoiceType === 'TopUp'
                        ? 'Nạp tiền tài khoản hội viên'
                        : printInvoice.invoiceType === 'FoodOrder'
                        ? 'Dịch vụ đồ ăn & nước uống'
                        : 'Tiền giờ chơi máy trạm'}
                    </td>
                    <td style={{ textAlign: 'right' }}>{money(printInvoice.totalAmount)}</td>
                  </tr>
                )}
              </tbody>
            </table>

            <div className="receipt-rule" />

            <div className="receipt-total">
              <strong>TỔNG THANH TOÁN:</strong>
              <strong style={{ fontSize: 16 }}>{money(printInvoice.totalAmount)}</strong>
            </div>
            <div className="receipt-meta">
              <span>Phương thức:</span>
              <span>Tài khoản / Tiền mặt</span>
            </div>
            <div className="receipt-meta">
              <span>Trạng thái:</span>
              <strong>{printInvoice.status === 'Refunded' ? 'ĐÃ HOÀN TIỀN' : 'ĐÃ THANH TOÁN'}</strong>
            </div>

            <div className="receipt-rule" />

            <div className="receipt-thanks">
              CẢM ƠN QUÝ KHÁCH VÀ HẸN GẶP LẠI!
            </div>

            <div className="receipt-qr">
              <div className="receipt-qr-pattern" />
              <span>Quét mã xác thực hóa đơn trực tuyến trên hệ thống CyberCafe</span>
            </div>
          </div>
        )}
      </Modal>
    </>
  );
}
