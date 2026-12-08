import { useState } from 'react';
import { Card, Empty, Progress, Select, Space, Table, Tag, Typography } from 'antd';
import { labels, type Workspace } from '../../application/domain';
import { ageDistribution, surveyResults } from '../../application/crmStatistics';

export function CustomerCrmStatistics({ workspace }: { workspace: Workspace }) {
  const [surveyId, setSurveyId] = useState<string>();
  const customers = workspace.customers ?? [], surveys = workspace.surveys ?? [];
  const survey = surveys.find(row => row.id === surveyId) ?? surveys[0];
  const responses = Array.isArray(survey?.responses) ? survey.responses.length : 0;
  const recipients = Array.isArray(survey?.customerIds) ? survey.customerIds.length : 0;
  return <section className="crm-statistics" aria-label="Thống kê khách hàng CRM">
    <Card title="Tỷ lệ độ tuổi khách hàng">
      <Typography.Paragraph type="secondary">Tính theo tuổi tròn tại hôm nay trên toàn bộ {customers.length} khách hàng. Hồ sơ thiếu hoặc có ngày sinh không hợp lệ được tính vào nhóm chưa xác định.</Typography.Paragraph>
      <Table rowKey="id" size="small" pagination={false} dataSource={ageDistribution(customers)} columns={[
        { title: 'Nhóm tuổi', dataIndex: 'group' },
        { title: 'Khách hàng', dataIndex: 'count', width: 110 },
        { title: 'Tỷ lệ', dataIndex: 'percent', render: value => <Progress percent={Number(value.toFixed(1))} strokeColor="#2dd4bf" format={() => `${value.toFixed(1)}%`} /> },
      ]} />
    </Card>
    <Card title="Kết quả khảo sát khách hàng">
      <Select aria-label="Chọn khảo sát thống kê" placeholder="Chọn tên khảo sát" showSearch optionFilterProp="label" value={survey?.id} onChange={setSurveyId} style={{ width: '100%', marginBottom: 16 }} options={surveys.map(row => ({ value: row.id, label: `${row.title} · ${labels[String(row.status)] || row.status}` }))} />
      {survey ? <>
        <Space wrap style={{ marginBottom: 12 }}>
          <Tag color="cyan">{responses} / {recipients} khách đã trả lời</Tag>
          <Tag>Tỷ lệ phản hồi: {recipients ? (responses * 100 / recipients).toFixed(1) : '0.0'}%</Tag>
        </Space>
        <Typography.Paragraph type="secondary">Tỷ lệ mỗi đáp án được tính trên số người trả lời hợp lệ của câu hỏi đó. Phát hành lại giữ nguyên kết quả đã có.</Typography.Paragraph>
        {responses === 0 && <Typography.Paragraph type="secondary">Chưa có phản hồi cho khảo sát này.</Typography.Paragraph>}
        <Table rowKey="id" size="small" pagination={{ defaultPageSize: 8, hideOnSinglePage: true }} scroll={{ x: 650 }} dataSource={surveyResults(survey)} columns={[
          { title: 'Câu hỏi', dataIndex: 'question', width: 230 },
          { title: 'Câu trả lời', dataIndex: 'option', width: 190 },
          { title: 'Lượt chọn', dataIndex: 'count', width: 100 },
          { title: 'Tỷ lệ', dataIndex: 'percent', width: 160, render: value => <Progress percent={Number(value.toFixed(1))} strokeColor="#38d9ff" format={() => `${value.toFixed(1)}%`} /> },
        ]} />
      </> : <Empty description="Chưa có khảo sát để thống kê" />}
    </Card>
  </section>;
}
