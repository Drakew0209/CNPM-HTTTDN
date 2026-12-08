import { PageTitle, useCafe } from '../components/components';
import { CustomerCrmStatistics } from '../components/CustomerCrmStatistics';

export function CustomerStatisticsPage() {
  const { workspace } = useCafe();
  return <>
    <PageTitle eyebrow="KHÁCH HÀNG & CRM" title="Thống kê về khách hàng" description="Theo dõi cơ cấu độ tuổi và kết quả các khảo sát khách hàng." />
    <CustomerCrmStatistics workspace={workspace} />
  </>;
}
