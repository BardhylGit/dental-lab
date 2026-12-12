import { Space, Tag } from 'antd';
import { useTranslation } from 'react-i18next';
import type { OrderStatus } from './ordersApi';

const colors: Readonly<Record<OrderStatus, string>> = {
  Pending: 'default',
  InProgress: 'processing',
  Ready: 'cyan',
  Delivered: 'success',
  Cancelled: 'error',
};

/** The order status, plus an "overdue" marker (not a status) for open orders past their due date. */
export function OrderStatusTag({ status, overdue = false }: { status: OrderStatus; overdue?: boolean }) {
  const { t } = useTranslation();
  return (
    <Space size={4} wrap>
      <Tag color={colors[status]}>{t(`orders.status.${status}`)}</Tag>
      {overdue && <Tag color="red">{t('orders.overdue')}</Tag>}
    </Space>
  );
}
