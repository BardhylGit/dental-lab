import { PlusOutlined } from '@ant-design/icons';
import { Button, Card, Flex, Input, Select, Space, Table, Typography } from 'antd';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { ErrorState } from '../../shared/ui/States';
import { useCan } from '../auth/AuthProvider';
import { PriceValue } from '../catalog/PriceValue';
import { businessToday, formatDate, isOverdue } from './orderDates';
import { AssigneePicker, CustomerPicker } from './OrderLookups';
import { orderStatuses, useOrdersQuery, type OrderListParams, type OrderStatus, type OrderSummary, type PartyReference } from './ordersApi';
import { OrderStatusTag } from './OrderStatusTag';

const defaultPageSize = 20;

/**
 * Orders (T17), newest first, searched, filtered (customer, status, assigned employee) and paged by
 * the server. Totals appear only with Prices.View, each in its own currency (never summed across
 * currencies). Overdue is a marker for open orders past their due date (Europe/Tirane), not a status.
 */
export function OrdersPage() {
  const { t } = useTranslation();
  const can = useCan();
  const canCreate = can('Orders.Create');
  const canSeePrices = can('Prices.View');
  const canFilterCustomers = can('Customers.View');
  const [params, setParams] = useState<OrderListParams>({ page: 1, pageSize: defaultPageSize, search: '', customerId: undefined, status: undefined, assigneeId: undefined });
  const [customer, setCustomer] = useState<PartyReference | undefined>(undefined);
  const [assignee, setAssignee] = useState<PartyReference[]>([]);
  const [dueFrom, setDueFrom] = useState('');
  const [dueTo, setDueTo] = useState('');
  const orders = useOrdersQuery(params);
  const today = businessToday();
  const dueRangeInvalid = dueFrom !== '' && dueTo !== '' && dueTo < dueFrom;

  /** Due-date bounds (inclusive business dates); an inverted range is shown as an error and not requested. */
  const applyDue = (from: string, to: string) => {
    setDueFrom(from);
    setDueTo(to);
    if (from !== '' && to !== '' && to < from) {
      return;
    }

    setParams((current) => ({ ...current, page: 1, dueDateFrom: from === '' ? undefined : from, dueDateTo: to === '' ? undefined : to }));
  };

  return (
    <Card>
      <Flex justify="space-between" align="center" wrap gap={12} style={{ marginBottom: 16 }}>
        <Typography.Title level={2} style={{ margin: 0 }}>
          {t('orders.title')}
        </Typography.Title>
        {canCreate && (
          <Link to="/orders/new">
            <Button type="primary" icon={<PlusOutlined />}>
              {t('orders.create')}
            </Button>
          </Link>
        )}
      </Flex>
      <Flex wrap gap={12} style={{ marginBottom: 16 }}>
        <Input.Search
          aria-label={t('orders.search')}
          placeholder={t('orders.search')}
          allowClear
          style={{ maxWidth: 340 }}
          onSearch={(search) => setParams((current) => ({ ...current, page: 1, search }))}
        />
        {canFilterCustomers && (
          <CustomerPicker
            ariaLabel={t('orders.filters.customer')}
            placeholder={t('orders.filters.allCustomers')}
            activeOnly={false}
            allowClear
            style={{ width: 240 }}
            value={customer}
            onChange={(choice) => {
              setCustomer(choice === undefined ? undefined : { id: choice.id, name: choice.name });
              setParams((current) => ({ ...current, page: 1, customerId: choice?.id }));
            }}
          />
        )}
        <Select<OrderStatus | 'all'>
          aria-label={t('orders.filters.status')}
          value={params.status ?? 'all'}
          style={{ width: 170 }}
          onChange={(value) => setParams((current) => ({ ...current, page: 1, status: value === 'all' ? undefined : value }))}
          options={[{ value: 'all', label: t('orders.filters.allStatuses') }, ...orderStatuses.map((status) => ({ value: status, label: t(`orders.status.${status}`) }))]}
        />
        <AssigneePicker
          mode="single"
          ariaLabel={t('orders.filters.assignee')}
          placeholder={t('orders.filters.allAssignees')}
          style={{ width: 220 }}
          value={assignee}
          onChange={(selected) => {
            setAssignee(selected);
            setParams((current) => ({ ...current, page: 1, assigneeId: selected[0]?.id }));
          }}
        />
        <Space orientation="vertical" size={2}>
          <Space.Compact>
            <Input
              type="date"
              aria-label={t('orders.filters.dueFrom')}
              title={t('orders.filters.dueFrom')}
              status={dueRangeInvalid ? 'error' : undefined}
              value={dueFrom}
              onChange={(event) => applyDue(event.target.value, dueTo)}
              style={{ width: 150 }}
            />
            <Input
              type="date"
              aria-label={t('orders.filters.dueTo')}
              title={t('orders.filters.dueTo')}
              status={dueRangeInvalid ? 'error' : undefined}
              value={dueTo}
              onChange={(event) => applyDue(dueFrom, event.target.value)}
              style={{ width: 150 }}
            />
            {(dueFrom !== '' || dueTo !== '') && <Button onClick={() => applyDue('', '')}>{t('orders.filters.clearDue')}</Button>}
          </Space.Compact>
          {dueRangeInvalid && (
            <Typography.Text type="danger" role="alert" style={{ fontSize: 12 }}>
              {t('orders.filters.dueRangeInvalid')}
            </Typography.Text>
          )}
        </Space>
      </Flex>
      {orders.isError && orders.data === undefined ? (
        <ErrorState error={orders.error} onRetry={() => void orders.refetch()} />
      ) : (
        <Table<OrderSummary>
          rowKey="id"
          size="middle"
          loading={orders.isFetching}
          dataSource={orders.data?.items ?? []}
          locale={{ emptyText: t('orders.empty') }}
          scroll={{ x: true }}
          pagination={{
            current: params.page,
            pageSize: params.pageSize,
            total: orders.data?.totalCount ?? 0,
            showSizeChanger: true,
            onChange: (page, pageSize) => setParams((current) => ({ ...current, page: pageSize === current.pageSize ? page : 1, pageSize })),
          }}
          columns={[
            { key: 'number', title: t('orders.fields.number'), render: (_, order) => <Link to={`/orders/${order.id}`}>{order.number}</Link> },
            { key: 'customer', title: t('orders.fields.customer'), render: (_, order) => order.customer.name },
            { key: 'received', title: t('orders.fields.receivedDate'), render: (_, order) => formatDate(order.receivedDate) },
            { key: 'due', title: t('orders.fields.dueDate'), render: (_, order) => formatDate(order.dueDate) },
            { key: 'status', title: t('orders.fields.status'), render: (_, order) => <OrderStatusTag status={order.status} overdue={isOverdue(order, today)} /> },
            { key: 'assignees', title: t('orders.fields.assignees'), render: (_, order) => order.assignees.map((user) => user.name).join(', ') },
            ...(canSeePrices
              ? [
                  {
                    key: 'total',
                    title: t('orders.fields.total'),
                    align: 'right' as const,
                    render: (_: unknown, order: OrderSummary) => <PriceValue value={order.total} currency={order.currency} />,
                  },
                ]
              : [{ key: 'currency', title: t('orders.fields.currency'), render: (_: unknown, order: OrderSummary) => order.currency }]),
          ]}
        />
      )}
    </Card>
  );
}
