import { ReloadOutlined } from '@ant-design/icons';
import { Button, Card, Col, Flex, Row, Space, Statistic, Table, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { ErrorState, LoadingState } from '../../shared/ui/States';
import { useCan } from '../auth/AuthProvider';
import type { Permission } from '../auth/permissions';
import { formatAmount } from '../catalog/money';
import { currencies, type Currency } from '../customers/customersApi';
import { formatDate, isOverdue } from '../orders/orderDates';
import { OrderStatusTag } from '../orders/OrderStatusTag';
import { useDashboardQuery, type DashboardAmount, type DashboardDeadline, type DashboardFinance, type DashboardOrders } from './dashboardApi';

/** The deadline window the server uses (`DashboardLimits.DeadlineWindowDays`), for the explanatory text only. */
const deadlineWindowDays = 7;

/**
 * The dashboard (T31, Dashboard.View): operational order indicators and a short deadline list
 * (Orders.View), per-currency financial figures (invoiced: Invoices.View + Prices.View; collected and
 * outstanding: Payments.View + Prices.View) and quick links to the actions the user may take. Every
 * figure comes from the server for its Europe/Tirane business date; nothing is computed, converted or
 * added across currencies here, and there are no charts.
 */
export function DashboardPage() {
  const { t } = useTranslation();
  const dashboard = useDashboardQuery();

  if (dashboard.data === undefined) {
    return dashboard.isError ? (
      <Card>
        <ErrorState error={dashboard.error} onRetry={() => void dashboard.refetch()} />
      </Card>
    ) : (
      <LoadingState />
    );
  }

  const { today, orders, finance } = dashboard.data;
  return (
    <Space orientation="vertical" size={16} style={{ width: '100%' }}>
      <Card>
        <Flex justify="space-between" align="center" wrap gap={12}>
          <Space orientation="vertical" size={0}>
            <Typography.Title level={2} style={{ margin: 0 }}>
              {t('dashboard.title')}
            </Typography.Title>
            <Typography.Text type="secondary" data-testid="dashboard-today">
              {t('dashboard.today', { date: formatDate(today) })}
            </Typography.Text>
          </Space>
          <Button icon={<ReloadOutlined />} loading={dashboard.isFetching} onClick={() => void dashboard.refetch()}>
            {t('dashboard.refresh')}
          </Button>
        </Flex>
        <QuickActions />
      </Card>
      {orders !== undefined && <OrdersSection orders={orders} today={today} />}
      {finance !== undefined && <FinanceSection finance={finance} />}
      {orders === undefined && finance === undefined && (
        <Card>
          <Typography.Text type="secondary">{t('dashboard.noIndicators')}</Typography.Text>
        </Card>
      )}
    </Space>
  );
}

function QuickActions() {
  const { t } = useTranslation();
  const can = useCan();
  const actions: { to: string; label: string; required: readonly Permission[] }[] = [
    { to: '/orders/new', label: t('dashboard.actions.newOrder'), required: ['Orders.Create'] },
    { to: '/quotations/new', label: t('dashboard.actions.newQuotation'), required: ['Quotations.Manage'] },
    { to: '/invoices/new', label: t('dashboard.actions.newInvoice'), required: ['Invoices.Create'] },
    { to: '/payments/new', label: t('dashboard.actions.newPayment'), required: ['Payments.Manage'] },
    { to: '/inventory/movements/new', label: t('dashboard.actions.newMovement'), required: ['Inventory.Manage', 'Inventory.View'] },
  ];
  // Every required permission (`useCan` with a list means any of them).
  const allowed = actions.filter((action) => action.required.every((permission) => can(permission)));
  if (allowed.length === 0) {
    return null;
  }

  return (
    <nav aria-label={t('dashboard.actions.title')} style={{ marginTop: 16 }}>
      <Space wrap>
        {allowed.map((action) => (
          <Link key={action.to} to={action.to}>
            <Button>{action.label}</Button>
          </Link>
        ))}
      </Space>
    </nav>
  );
}

function OrdersSection({ orders, today }: { orders: DashboardOrders; today: string }) {
  const { t } = useTranslation();
  const indicators = [
    { key: 'active', title: t('dashboard.orders.active'), value: orders.active, help: t('dashboard.orders.activeHelp') },
    { key: 'dueToday', title: t('dashboard.orders.dueToday'), value: orders.dueToday, help: t('dashboard.orders.dueTodayHelp') },
    { key: 'overdue', title: t('dashboard.orders.overdue'), value: orders.overdue, danger: orders.overdue > 0 },
    { key: 'ready', title: t('dashboard.orders.ready'), value: orders.ready },
  ];

  return (
    <Card
      title={t('dashboard.orders.title')}
      extra={<Link to="/orders">{t('dashboard.orders.openList')}</Link>}
    >
      <Row gutter={[16, 16]}>
        {indicators.map((indicator) => (
          <Col key={indicator.key} xs={12} md={6}>
            <Statistic
              data-testid={`dashboard-orders-${indicator.key}`}
              title={indicator.title}
              value={indicator.value}
              {...(indicator.danger === true ? { styles: { content: { color: '#cf1322' } } } : {})}
            />
            {indicator.help !== undefined && <Typography.Text type="secondary">{indicator.help}</Typography.Text>}
          </Col>
        ))}
      </Row>
      <Typography.Title level={4} style={{ marginTop: 24 }}>
        {t('dashboard.orders.deadlines')}
      </Typography.Title>
      <Typography.Paragraph type="secondary">{t('dashboard.orders.deadlinesHelp', { days: deadlineWindowDays })}</Typography.Paragraph>
      <Table<DashboardDeadline>
        rowKey="id"
        size="small"
        pagination={false}
        dataSource={[...orders.deadlines]}
        locale={{ emptyText: t('dashboard.orders.noDeadlines') }}
        scroll={{ x: true }}
        columns={[
          { key: 'number', title: t('dashboard.orders.columns.number'), render: (_, order) => <Link to={`/orders/${order.id}`}>{order.number}</Link> },
          { key: 'customer', title: t('dashboard.orders.columns.customer'), dataIndex: 'customerName' },
          { key: 'dueDate', title: t('dashboard.orders.columns.dueDate'), render: (_, order) => formatDate(order.dueDate) },
          { key: 'status', title: t('dashboard.orders.columns.status'), render: (_, order) => <OrderStatusTag status={order.status} overdue={isOverdue(order, today)} /> },
        ]}
      />
      {orders.deadlineCount > orders.deadlines.length && (
        <Typography.Paragraph type="secondary" style={{ marginTop: 8, marginBottom: 0 }}>
          {t('dashboard.orders.deadlinesShown', { shown: orders.deadlines.length, total: orders.deadlineCount })}
        </Typography.Paragraph>
      )}
    </Card>
  );
}

interface FinanceRow {
  key: 'invoiced' | 'collected' | 'outstanding';
  amounts: readonly DashboardAmount[];
}

function FinanceSection({ finance }: { finance: DashboardFinance }) {
  const { t } = useTranslation();
  const rows: FinanceRow[] = [];
  for (const key of ['invoiced', 'collected', 'outstanding'] as const) {
    const amounts = finance[key];
    if (amounts !== undefined) {
      rows.push({ key, amounts });
    }
  }

  const amountIn = (row: FinanceRow, currency: Currency) => {
    const entry = row.amounts.find((amount) => amount.currency === currency);
    return entry === undefined ? '—' : formatAmount(entry.amount, currency);
  };

  return (
    <Card title={t('dashboard.finance.title')}>
      <Typography.Paragraph type="secondary">
        {t('dashboard.finance.period', { from: formatDate(finance.periodStart), to: formatDate(finance.periodEnd) })} {t('dashboard.finance.note')}
      </Typography.Paragraph>
      <Table<FinanceRow>
        rowKey="key"
        size="small"
        pagination={false}
        dataSource={rows}
        scroll={{ x: true }}
        columns={[
          {
            key: 'measure',
            title: t('dashboard.finance.measure'),
            render: (_, row) => (
              <Space orientation="vertical" size={0}>
                <Typography.Text strong>{t(`dashboard.finance.${row.key}`)}</Typography.Text>
                <Typography.Text type="secondary">{t(`dashboard.finance.${row.key}Help`)}</Typography.Text>
              </Space>
            ),
          },
          ...currencies.map((currency) => ({
            key: currency,
            title: currency,
            align: 'right' as const,
            render: (_: unknown, row: FinanceRow) => <span data-testid={`dashboard-${row.key}-${currency}`}>{amountIn(row, currency)}</span>,
          })),
        ]}
      />
    </Card>
  );
}
