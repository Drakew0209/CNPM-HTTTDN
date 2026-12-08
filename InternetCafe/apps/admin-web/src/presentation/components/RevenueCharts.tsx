import { Card, Tag } from 'antd';
import { Bar, BarChart, CartesianGrid, Cell, Legend, ReferenceLine, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts';
import { EmptyState } from './components';
import { money, type CategoryRevenue, type Row } from '../../application/domain';

const axisColor = '#a9bfdc';
const categoryColors = ['#43bdf1', '#47d7ae', '#ad91fa', '#f6b961', '#eb87ad', '#7d9eff'];
const revenueSeries = [
  { key: 'rental', label: 'Giờ chơi', color: '#45c5f5' },
  { key: 'food', label: 'F&B', color: '#55dbad' },
  { key: 'refund', label: 'Hoàn tiền', color: '#ffb66c' },
  { key: 'net', label: 'Doanh thu thuần', color: '#b59bff' },
];

const axisNumber = new Intl.NumberFormat('vi-VN', { maximumFractionDigits: 1 });
const compactMoney = (value: number) => {
  const magnitude = Math.abs(value);
  if (magnitude >= 1_000_000) return `${axisNumber.format(value / 1_000_000)} tr`;
  if (magnitude >= 1_000) return `${axisNumber.format(value / 1_000)} k`;
  return axisNumber.format(value);
};
const dateLabel = (value: string) => value.split('-').reverse().join('/');
const tooltipStyle = { background: '#182742', border: '1px solid #344c73', borderRadius: 10 };

export function RevenuePeriodChart({ rows, timeKey }: { rows: Row[]; timeKey: 'date' | 'month' | 'periodLabel' }) {
  if (!rows.length) return <EmptyState description="Không có giao dịch trong khoảng ngày đã chọn." />;

  return <div className="revenue-chart-scroll">
    <div style={{ minWidth: Math.max(300, rows.length * 62 + 55) }}>
      <ResponsiveContainer width="100%" height={310} minWidth={0}>
        <BarChart data={rows} maxBarSize={26} margin={{ top: 8, right: 12, bottom: 6 }}>
          <CartesianGrid strokeDasharray="3 5" vertical={false} stroke="#2a3c59" />
          <XAxis dataKey={timeKey} interval={timeKey === 'periodLabel' ? 0 : undefined} tick={{ fill: axisColor, fontSize: 12 }} tickLine={false}
            tickFormatter={timeKey === 'date' ? value => dateLabel(String(value)).slice(0, 5) : undefined} />
          <YAxis tick={{ fill: axisColor, fontSize: 12 }} tickFormatter={compactMoney} width={66} tickLine={false} />
          <ReferenceLine y={0} stroke="#526887" />
          <Tooltip formatter={value => money(value)} labelFormatter={timeKey === 'date' ? value => dateLabel(String(value)) : undefined}
            contentStyle={tooltipStyle} labelStyle={{ color: '#edf5ff' }} cursor={{ fill: '#223456' }} />
          <Legend />
          {revenueSeries.map(series => <Bar key={series.key} dataKey={series.key} name={series.label}
            fill={series.color} radius={[4, 4, 0, 0]} isAnimationActive={false} />)}
        </BarChart>
      </ResponsiveContainer>
    </div>
  </div>;
}

export function CategoryRevenueChart({ rows, period, selectedId, onSelect }: {
  rows: CategoryRevenue[]; period: string; selectedId: string | null; onSelect: (id: string) => void;
}) {
  return <Card title="Doanh thu F&B theo danh mục" extra={<Tag>{period}</Tag>} className="category-revenue-card">
    {rows.length ? <>
      <div className="revenue-chart-scroll">
        <div style={{ minWidth: Math.max(300, rows.length * 86 + 66) }}>
          <ResponsiveContainer width="100%" height={250} minWidth={0}>
            <BarChart data={rows} maxBarSize={64} margin={{ top: 8, right: 12 }}>
              <CartesianGrid strokeDasharray="3 5" vertical={false} stroke="#2a3c59" />
              <XAxis dataKey="name" hide />
              <YAxis tick={{ fill: axisColor, fontSize: 12 }} tickFormatter={compactMoney} width={66} tickLine={false} />
              <ReferenceLine y={0} stroke="#526887" />
              <Tooltip formatter={value => money(value)} contentStyle={tooltipStyle}
                labelStyle={{ color: '#edf5ff' }} cursor={{ fill: '#223456' }} />
              <Bar dataKey="revenue" name="Doanh thu" radius={[5, 5, 0, 0]} isAnimationActive={false}
                onClick={(_, index) => onSelect(rows[index].id)} cursor="pointer">
                {rows.map((row, index) => <Cell key={row.id} fill={categoryColors[index % categoryColors.length]}
                  fillOpacity={selectedId === null || selectedId === row.id ? 1 : 0.62} />)}
              </Bar>
            </BarChart>
          </ResponsiveContainer>
        </div>
      </div>
      <div className="category-revenue-legend" aria-label="Danh mục doanh thu">
        {rows.map((row, index) => <button key={row.id} id={`category-revenue-${row.id}`} type="button" aria-pressed={selectedId === row.id}
          onClick={() => onSelect(row.id)}>
          <span className="category-revenue-swatch" style={{ backgroundColor: categoryColors[index % categoryColors.length] }} aria-hidden="true" />
          <span>{row.name}</span>
          <strong>{money(row.revenue)}</strong>
        </button>)}
      </div>
    </> : <EmptyState description="Không có doanh thu F&B trong khoảng ngày đã chọn." />}
  </Card>;
}
