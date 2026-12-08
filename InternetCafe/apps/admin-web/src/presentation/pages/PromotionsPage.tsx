import { useState } from 'react';
import { CloseOutlined, EditOutlined, EyeOutlined, PlusOutlined } from '@ant-design/icons';
import { Alert, App, Button, Card, Descriptions, Form, Input, InputNumber, Modal, Select, Space, Table, Tag } from 'antd';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ApiError } from '../../data-access/api';
import { stopPromotion, type Promotion, type Scope } from '../../data-access/promotionsApi';
import { getPromotions, savePromotion, type PromotionInput } from '../../application/promotions';
import { ErrorState, PageTitle, useCafe } from '../components/components';
import { dateTime } from '../../application/domain';

const scopes: Record<Scope, string> = {
  Topup: 'Nạp tiền thường',
  Food: 'Thực đơn F&B',
};
const scopeOf = (promotion: Promotion): Scope => promotion.scope === 'Topup' ? 'Topup' : 'Food';

function status(promotion: Promotion) {
  return promotion.stoppedAt ? <Tag>Đã dừng</Tag> : <Tag color="green">Đang phát hành</Tag>;
}

export default function PromotionsPage() {
  const { session, workspace } = useCafe();
  const { modal, message } = App.useApp();
  const client = useQueryClient();
  const queryKey = ['promotions', session.accessToken];
  const history = useQuery({
    queryKey,
    queryFn: getPromotions,
    refetchInterval: 5000,
  });
  const outdatedBackend = history.error instanceof ApiError && history.error.status === 405;
  const [selected, setSelected] = useState<number>();
  const [editor, setEditor] = useState<Promotion | 'new'>();
  const [form] = Form.useForm<PromotionInput>();
  const scope = Form.useWatch('scope', form);
  const detail = history.data?.find(row => row.id === selected);
  const refresh = () => client.invalidateQueries({ queryKey });
  const save = useMutation({
    mutationFn: savePromotion,
    onSuccess: async ({ id }, variables) => {
      setEditor(undefined);
      setSelected(id);
      await refresh();
      void message.success(variables.id === undefined ? 'Đã phát hành khuyến mãi.' : 'Đã lưu thay đổi.');
    },
  });
  const stop = useMutation({
    mutationFn: stopPromotion,
    onSuccess: refresh,
    onError: (error) => { void message.error(error.message); },
  });

  function confirmStop(promotion: Promotion) {
    modal.confirm({
      title: 'Dừng phát hành khuyến mãi?',
      content: promotion.name,
      okText: 'Dừng phát hành',
      cancelText: 'Quay lại',
      okButtonProps: { danger: true },
      onOk: () => stop.mutateAsync(promotion.id),
    });
  }

  const edited = editor === 'new' ? undefined : editor;
  const categoryOptions = workspace.categories.map(row => ({ value: row.id, label: String(row.name) }));
  const productOptions = workspace.products.filter(row => row.active || edited?.targetIds.includes(row.id))
    .map(row => ({
      value: row.id,
      label: [row.name, workspace.categories.find(category => category.id === row.categoryId)?.name].filter(Boolean).join(' · '),
    }));

  return <>
    <PageTitle title="Quản lý khuyến mãi" description="Phát hành ưu đãi nạp tiền và giảm giá món."
      actions={<Button type="primary" icon={<PlusOutlined />} disabled={outdatedBackend} onClick={() => {
        save.reset();
        setEditor('new');
      }}>Tạo khuyến mãi</Button>} />
    {history.isError && <ErrorState
      error={outdatedBackend
        ? new Error('Backend đang chạy chưa hỗ trợ khuyến mãi. Khởi động lại backend bằng chay-backend.bat trong workspace để áp dụng bản cập nhật cơ sở dữ liệu.')
        : history.error}
      retry={() => void history.refetch()} />}
    {(history.data || history.isPending) && <div className={detail ? 'promotions-split' : undefined}>
      <Card title="Lịch sử khuyến mãi">
        <Table<Promotion> rowKey="id" size="middle" dataSource={history.data ?? []} loading={history.isPending}
          scroll={{ x: 540 }} pagination={{ pageSize: 8, hideOnSinglePage: true }}
          locale={{ emptyText: 'Chưa có khuyến mãi' }}
          rowClassName={row => row.id === selected ? 'promotion-row promotion-row-active' : 'promotion-row'}
          onRow={row => ({ onClick: () => setSelected(row.id) })}
          columns={[
            { title: 'Mã phiếu', dataIndex: 'code', width: 110 },
            { title: 'Tên khuyến mãi', dataIndex: 'name' },
            { title: 'Áp dụng', render: (_, row) => scopes[scopeOf(row)] },
            { title: 'Trạng thái', render: (_, row) => status(row) },
            { title: 'Chi tiết', width: 70, render: (_, row) =>
              <Button aria-label={`Xem chi tiết ${row.name}`} icon={<EyeOutlined />} onClick={event => {
                event.stopPropagation();
                setSelected(row.id);
              }} /> },
          ]} />
      </Card>
      {detail && <Card title="Chi tiết khuyến mãi" extra={
        <Button aria-label="Đóng chi tiết" icon={<CloseOutlined />} onClick={() => setSelected(undefined)} />
      }>
        <Descriptions column={1} items={[
          { key: 'code', label: 'Mã phiếu', children: detail.code },
          { key: 'name', label: 'Tên khuyến mãi', children: detail.name },
          { key: 'status', label: 'Trạng thái', children: status(detail) },
          { key: 'scope', label: 'Áp dụng', children: scopes[scopeOf(detail)] },
          { key: 'percent', label: 'Mức ưu đãi', children: detail.scope === 'Topup'
            ? `Tặng thêm ${detail.percent}%` : detail.percent === 100 ? 'Miễn phí' : `Giảm ${detail.percent}%` },
          ...(detail.scope === 'Topup'
            ? [{ key: 'targets', label: 'Đối tượng', children: 'Mọi số tiền nạp thường tại máy trạm' }]
            : [
              { key: 'categories', label: 'Danh mục', rows: workspace.categories, prefix: 'cat-' },
              { key: 'products', label: 'Món lẻ', rows: workspace.products, prefix: 'p-' },
            ].flatMap(({ key, label, rows, prefix }) => {
              const ids = detail.targetIds.filter(id => id.startsWith(prefix));
              return ids.length ? [{ key, label, children: <Space wrap>{ids.map(id =>
                <Tag key={id}>{String(rows.find(row => row.id === id)?.name ?? id)}</Tag>)}</Space> }] : [];
            })),
          { key: 'created', label: 'Phát hành', children: dateTime(detail.createdAt) },
          ...(detail.stoppedAt ? [{ key: 'stopped', label: 'Đã dừng lúc', children: dateTime(detail.stoppedAt) }] : []),
        ]} />
        {!detail.stoppedAt && <Space wrap>
          <Button icon={<EditOutlined />} onClick={() => {
            save.reset();
            setEditor(detail);
          }}>Chỉnh sửa</Button>
          <Button danger onClick={() => confirmStop(detail)}>Dừng phát hành</Button>
        </Space>}
      </Card>}
    </div>}
    <Modal title={edited ? `Chỉnh sửa ${edited.code}` : 'Tạo khuyến mãi'} open={editor !== undefined} destroyOnHidden
      okText={edited ? 'Lưu thay đổi' : 'Phát hành'} cancelText="Hủy" onOk={() => form.submit()}
      onCancel={() => { if (!save.isPending) setEditor(undefined); }} confirmLoading={save.isPending}>
      <Form form={form} layout="vertical" preserve={false} clearOnDestroy initialValues={edited ? {
        name: edited.name, scope: scopeOf(edited), percent: edited.percent,
        categoryIds: edited.targetIds.filter(id => id.startsWith('cat-')),
        productIds: edited.targetIds.filter(id => id.startsWith('p-')),
      } : { scope: 'Topup' }} onFinish={values => save.mutate({ values, id: edited?.id })}>
        {save.isError && <Alert type="error" title={save.error.message} showIcon />}
        <Form.Item name="name" label="Tên khuyến mãi" rules={[{ required: true, whitespace: true, message: 'Nhập tên khuyến mãi.' }]}>
          <Input maxLength={150} />
        </Form.Item>
        <Form.Item name="scope" label="Phạm vi áp dụng" rules={[{ required: true }]}>
          <Select virtual={false} options={Object.entries(scopes).map(([value, label]) => ({ value, label }))} />
        </Form.Item>
        {scope === 'Food' && <>
          <Form.Item name="categoryIds" label="Danh mục áp dụng">
            <Select mode="multiple" options={categoryOptions} optionFilterProp="label"
              getPopupContainer={trigger => trigger.parentElement ?? document.body} />
          </Form.Item>
          <Form.Item name="productIds" label="Món lẻ áp dụng" dependencies={['categoryIds']}
            rules={[({ getFieldValue }) => ({
              validator: (_, ids: string[] | undefined) => ids?.length || getFieldValue('categoryIds')?.length
                ? Promise.resolve() : Promise.reject(new Error('Chọn ít nhất một danh mục hoặc món lẻ.')),
            })]}>
            <Select mode="multiple" options={productOptions} optionFilterProp="label"
              getPopupContainer={trigger => trigger.parentElement ?? document.body} />
          </Form.Item>
        </>}
        <Form.Item name="percent" label={scope === 'Topup' ? 'Thưởng thêm (%)' : 'Giảm giá (%)'}
          rules={[{ type: 'integer', required: true, min: 1, max: 100, message: 'Nhập số nguyên từ 1 đến 100.' }]}>
          <InputNumber min={1} max={100} precision={0} style={{ width: '100%' }} />
        </Form.Item>
      </Form>
    </Modal>
  </>;
}
