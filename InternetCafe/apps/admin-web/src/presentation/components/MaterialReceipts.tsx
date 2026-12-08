import { useEffect, useState } from 'react';
import { Alert, App, Button, Card, Descriptions, Divider, Form, Input, InputNumber, Modal, Select, Space, Table } from 'antd';
import { DeleteOutlined, EyeOutlined, PlusOutlined } from '@ant-design/icons';
import { api } from '../../data-access/api';
import { useCafe } from './components';
import { dateTime, money } from '../../application/domain';

interface ReceiptLine { materialId: string; code: string; name: string; unit: string; quantity: number; unitCost: number }
interface Receipt { id: string; supplierName: string; createdBy: string; note: string; createdAt: string; items: ReceiptLine[] }
interface ReceiptValues {
  supplierMode: 'existing' | 'new'; supplierId?: string;
  newSupplier?: { name: string; phone: string; email?: string; address?: string };
  note?: string; items: { materialId: string; quantity: number; unitCost: number }[];
}
const total = (items: { quantity: number; unitCost: number }[] = []) => items.reduce((sum, line) => sum + Number(line.quantity || 0) * Number(line.unitCost || 0), 0);

export function MaterialReceipts({ canEdit }: { canEdit: boolean }) {
  const { workspace, session, refresh } = useCafe(); const { message } = App.useApp();
  const [open, setOpen] = useState(false), [busy, setBusy] = useState(false), [error, setError] = useState('');
  const [receipts, setReceipts] = useState<Receipt[]>([]), [detail, setDetail] = useState<Receipt>();
  const [historyError, setHistoryError] = useState(''); const [form] = Form.useForm<ReceiptValues>();
  const mode = Form.useWatch('supplierMode', form), items = Form.useWatch('items', form) || [];
  const materials = (workspace.materials || []).filter(m => m.status === 'Active');
  async function loadReceipts() {
    try { setReceipts(await api<Receipt[]>('/material-receipts')); setHistoryError(''); }
    catch (e) { setHistoryError((e as Error).message); }
  }
  useEffect(() => { if (canEdit) void loadReceipts(); }, [canEdit]);
  async function save(values: ReceiptValues) {
    setBusy(true); setError('');
    try {
      const receipt = await api<{ id: string }>('/material-receipts', 'POST', {
        ...(values.supplierMode === 'new' ? { newSupplier: values.newSupplier } : { supplierId: values.supplierId }),
        note: values.note?.trim() || '', items: values.items,
      });
      setOpen(false); message.success(`Đã lưu phiếu ${receipt.id}.`);
      await Promise.all([refresh(), loadReceipts()]);
    } catch (e) { setError((e as Error).message); } finally { setBusy(false); }
  }
  if (!canEdit) return null;
  const detailColumns = [
    { title: 'Mã NVL', dataIndex: 'code' }, { title: 'Tên nguyên vật liệu', dataIndex: 'name' },
    { title: 'ĐVT', dataIndex: 'unit' }, { title: 'Số lượng', dataIndex: 'quantity' },
    { title: 'Đơn giá', dataIndex: 'unitCost', render: money },
    { title: 'Thành tiền', render: (_: unknown, line: ReceiptLine) => money(line.quantity * line.unitCost) },
  ];
  return <>
    <Card className="data-card" style={{ marginBottom: 20 }} title="Phiếu nhập nguyên vật liệu"
      extra={<Button type="primary" icon={<PlusOutlined />} onClick={() => {
        setError(''); form.resetFields(); form.setFieldsValue({ supplierMode: 'existing', items: [{ quantity: 1, unitCost: 0 }] }); setOpen(true);
      }}>Tạo phiếu nhập kho</Button>}>
      {historyError && <Alert type="error" showIcon title={historyError} action={<Button onClick={loadReceipts}>Tải lại</Button>} />}
      <Table rowKey="id" dataSource={receipts} size="small" scroll={{ x: 'max-content' }} pagination={{ pageSize: 5 }}
        locale={{ emptyText: 'Chưa có phiếu nhập nguyên vật liệu' }} columns={[
          { title: 'Mã phiếu', dataIndex: 'id' }, { title: 'Nhà cung cấp', dataIndex: 'supplierName' },
          { title: 'Người lập', dataIndex: 'createdBy' }, { title: 'Thời gian', dataIndex: 'createdAt', render: dateTime },
          { title: 'Số mặt hàng', render: (_, r) => r.items.length },
          { title: 'Tổng tiền', render: (_, r) => money(total(r.items)) },
          { title: 'Chi tiết', render: (_, r) => <Button icon={<EyeOutlined />} aria-label={`Xem phiếu ${r.id}`} onClick={() => setDetail(r)} /> },
        ]} />
    </Card>
    <Modal open={open} title="Tạo phiếu nhập kho nguyên vật liệu" width={1100} closable={!busy} mask={{ closable: false }}
      onCancel={() => { if (!busy) setOpen(false); }} footer={<Space><Button disabled={busy} onClick={() => setOpen(false)}>Hủy</Button>
        <Button type="primary" loading={busy} onClick={() => form.submit()}>Lưu phiếu nhập</Button></Space>}>
      {error && <Alert type="error" showIcon title={error} style={{ marginBottom: 16 }} />}
      <Form form={form} layout="vertical" onFinish={save} disabled={busy}>
        <Divider>Thông tin chung của phiếu</Divider>
        <Descriptions size="small" items={[{ key: 'code', label: 'Mã phiếu', children: 'Tự động khi lưu' },
          { key: 'actor', label: 'Người lập', children: session.user.fullName }, { key: 'date', label: 'Ngày lập', children: 'Ghi nhận khi lưu phiếu' }]} />
        <Form.Item name="supplierMode" label="Nhà cung cấp"><Select options={[{ value: 'existing', label: 'Chọn nhà cung cấp có sẵn' }, { value: 'new', label: 'Nhập nhà cung cấp mới' }]} /></Form.Item>
        {mode !== 'new' ? <Form.Item name="supplierId" label="Chọn nhà cung cấp" rules={[{ required: true, message: 'Vui lòng chọn nhà cung cấp.' }]}>
          <Select showSearch optionFilterProp="label" options={(workspace.suppliers || []).filter(s => s.active !== false).map(s => ({ value: s.id, label: String(s.name) }))} />
        </Form.Item> : <div className="form-grid">
          <Form.Item name={['newSupplier', 'name']} label="Tên nhà cung cấp mới" rules={[{ required: true, whitespace: true, message: 'Nhập tên nhà cung cấp.' }]}><Input maxLength={100} /></Form.Item>
          <Form.Item name={['newSupplier', 'phone']} label="Điện thoại" rules={[{ required: true, pattern: /^[0-9+ ()-]{9,15}$/, message: 'Điện thoại cần 9–15 ký tự hợp lệ.' }]}><Input maxLength={15} /></Form.Item>
          <Form.Item name={['newSupplier', 'email']} label="Email" rules={[{ type: 'email', message: 'Email không hợp lệ.' }]}><Input maxLength={100} /></Form.Item>
          <Form.Item name={['newSupplier', 'address']} label="Địa chỉ"><Input maxLength={255} /></Form.Item>
        </div>}
        <Form.Item name="note" label="Ghi chú / Số hóa đơn"><Input.TextArea maxLength={500} showCount /></Form.Item>
        <Divider>Chi tiết nguyên vật liệu nhập kho</Divider>
        <Form.List name="items" rules={[{ validator: async (_, lines) => {
          if (!lines?.length) throw new Error('Phiếu cần ít nhất một nguyên vật liệu.');
          const ids = lines.map((l: { materialId?: string }) => l?.materialId).filter(Boolean);
          if (new Set(ids).size !== ids.length) throw new Error('Mỗi mã NVL chỉ được chọn một lần trong phiếu.');
        } }]}>{(fields, { add, remove }, { errors }) => <>
          <div style={{ overflowX: 'auto' }}><table className="material-receipt-lines"><thead><tr>
            <th>Mã NVL</th><th>Tên nguyên vật liệu</th><th>ĐVT</th><th>Số lượng</th><th>Đơn giá (đ)</th><th>Thành tiền</th><th />
          </tr></thead><tbody>{fields.map(field => {
            const line = items[field.name]; const material = materials.find(m => m.id === line?.materialId);
            return <tr key={field.key}>
              <td><Form.Item name={[field.name, 'materialId']} rules={[{ required: true, message: 'Chọn mã NVL.' }]}>
                <Select aria-label={`Mã NVL dòng ${field.name + 1}`} showSearch optionFilterProp="label" placeholder="Chọn mã NVL"
                  options={materials.map(m => ({ value: m.id, label: `${m.code} — ${m.name}`, disabled: items.some((l, i) => i !== field.name && l?.materialId === m.id) }))}
                  onChange={id => form.setFieldValue(['items', field.name, 'unitCost'], Number(materials.find(m => m.id === id)?.unitCost || 0))} />
              </Form.Item></td><td>{String(material?.name || '—')}</td><td>{String(material?.unit || '—')}</td>
              <td><Form.Item name={[field.name, 'quantity']} rules={[{ required: true, type: 'number', min: 0.01, max: 9999999999.99, message: 'Số lượng phải lớn hơn 0.' }]}>
                <InputNumber aria-label={`Số lượng dòng ${field.name + 1}`} min={0.01} max={9999999999.99} precision={2} /></Form.Item></td>
              <td><Form.Item name={[field.name, 'unitCost']} rules={[{ required: true, type: 'number', min: 0, max: 9999999999.99, message: 'Nhập đơn giá không âm.' }]}>
                <InputNumber aria-label={`Đơn giá dòng ${field.name + 1}`} min={0} max={9999999999.99} precision={2} /></Form.Item></td>
              <td>{money(Number(line?.quantity || 0) * Number(line?.unitCost || 0))}</td>
              <td><Button danger disabled={busy || fields.length === 1} icon={<DeleteOutlined />} aria-label={`Xóa dòng ${field.name + 1}`} onClick={() => remove(field.name)} /></td>
            </tr>;
          })}</tbody></table></div>
          <Form.ErrorList errors={errors} /><Button disabled={fields.length >= 100} icon={<PlusOutlined />} onClick={() => add({ quantity: 1, unitCost: 0 })}>Thêm dòng nguyên vật liệu</Button>
        </>}</Form.List>
        <div style={{ textAlign: 'right', marginTop: 16, fontSize: 18 }}>Tổng tiền: <strong>{money(total(items))}</strong></div>
      </Form>
    </Modal>
    <Modal open={!!detail} title={`Phiếu nhập ${detail?.id || ''}`} width={1000} onCancel={() => setDetail(undefined)} footer={<Button onClick={() => setDetail(undefined)}>Đóng</Button>}>
      {detail && <><Descriptions bordered items={[{ key: 'supplier', label: 'Nhà cung cấp', children: detail.supplierName },
        { key: 'actor', label: 'Người lập', children: detail.createdBy }, { key: 'date', label: 'Thời gian', children: dateTime(detail.createdAt) },
        { key: 'note', label: 'Ghi chú', children: detail.note || '—' }]} />
        <Divider>Chi tiết phiếu nhập</Divider><Table rowKey="materialId" columns={detailColumns} dataSource={detail.items} pagination={false} scroll={{ x: 'max-content' }} />
        <p style={{ textAlign: 'right' }}>Tổng tiền: <strong>{money(total(detail.items))}</strong></p></>}
    </Modal>
  </>;
}
