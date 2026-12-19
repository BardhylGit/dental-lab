import { CloseOutlined, PlusOutlined } from '@ant-design/icons';
import { Alert, Button, Card, Flex, Input, Select, Space, Table, Tabs, Tag, Typography } from 'antd';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useSearchParams } from 'react-router';
import { ErrorState } from '../../shared/ui/States';
import { useCan } from '../auth/AuthProvider';
import { PriceValue } from '../catalog/PriceValue';
import { currencies, type Currency } from '../customers/customersApi';
import { formatDate } from '../orders/orderDates';
import { CustomerPicker } from '../orders/OrderLookups';
import type { PartyReference } from '../orders/ordersApi';
import { OutstandingTable } from './PaymentCreatePage';
import { describePaymentError } from './paymentErrors';
import {
  paymentMethods,
  paymentStatuses,
  useOutstandingInvoicesQuery,
  usePaymentsQuery,
  type PaymentListParams,
  type PaymentMethod,
  type PaymentStatus,
  type PaymentSummary,
} from './paymentsApi';
import { PaymentMethodLabel, PaymentStatusTag } from './PaymentTags';

type View = 'payments' | 'outstanding';

/**
 * `/payments` (Payments.View): the payments (newest payment date first, filtered on the server) and,
 * with Prices.View, the issued invoices that still owe something. `?customerId=&customerName=` and
 * `?invoiceId=&invoiceNumber=` start filtered (from a customer's card or an invoice); `?view=outstanding`
 * opens the unpaid invoices.
 */
export function PaymentsPage() {
  const { t } = useTranslation();
  const can = useCan();
  const [searchParams, setSearchParams] = useSearchParams();
  const view: View = searchParams.get('view') === 'outstanding' ? 'outstanding' : 'payments';
  const canRecord = can('Payments.Manage') && can('Prices.View');

  return (
    <Card>
      <Flex justify="space-between" align="center" wrap gap={12} style={{ marginBottom: 8 }}>
        <Typography.Title level={2} style={{ margin: 0 }}>
          {t('payments.title')}
        </Typography.Title>
        {canRecord && (
          <Link to="/payments/new">
            <Button type="primary" icon={<PlusOutlined />}>
              {t('payments.create.action')}
            </Button>
          </Link>
        )}
      </Flex>
      <Tabs
        activeKey={view}
        onChange={(key) => {
          const next = new URLSearchParams(searchParams);
          if (key === 'outstanding') {
            next.set('view', 'outstanding');
          } else {
            next.delete('view');
          }

          setSearchParams(next, { replace: true });
        }}
        items={[
          { key: 'payments', label: t('payments.list.tab'), children: <PaymentList /> },
          { key: 'outstanding', label: t('payments.outstanding.title'), children: <OutstandingList canRecord={canRecord} /> },
        ]}
      />
    </Card>
  );
}

function PaymentList() {
  const { t } = useTranslation();
  const can = useCan();
  const [searchParams] = useSearchParams();
  const invoiceId = searchParams.get('invoiceId') ?? undefined;
  const invoiceNumber = searchParams.get('invoiceNumber');
  const initialCustomerId = searchParams.get('customerId');
  const [customer, setCustomer] = useState<PartyReference | undefined>(
    initialCustomerId === null ? undefined : { id: initialCustomerId, name: searchParams.get('customerName') ?? '' },
  );
  const [invoice, setInvoice] = useState(invoiceId === undefined ? undefined : { id: invoiceId, number: invoiceNumber ?? '' });
  const [filters, setFilters] = useState<Omit<PaymentListParams, 'customerId' | 'invoiceId'>>({
    page: 1,
    pageSize: 20,
    currency: undefined,
    status: undefined,
    method: undefined,
    paymentDateFrom: undefined,
    paymentDateTo: undefined,
  });
  const params: PaymentListParams = { ...filters, customerId: customer?.id, invoiceId: invoice?.id };
  const payments = usePaymentsQuery(params);
  const canSeePrices = can('Prices.View');
  const filter = (change: Partial<PaymentListParams>) => setFilters((current) => ({ ...current, ...change, page: 1 }));

  return (
    <Space orientation="vertical" size={12} style={{ width: '100%' }}>
      <Flex wrap gap={12}>
        {can('Customers.View') ? (
          <CustomerPicker
            ariaLabel={t('payments.filters.customer')}
            placeholder={t('orders.filters.allCustomers')}
            activeOnly={false}
            allowClear
            style={{ width: 240 }}
            value={customer}
            onChange={(choice) => {
              setCustomer(choice === undefined ? undefined : { id: choice.id, name: choice.name });
              filter({});
            }}
          />
        ) : (
          customer !== undefined && (
            <Tag closable closeIcon={<CloseOutlined />} onClose={() => setCustomer(undefined)}>
              {t('payments.filters.customerTag', { name: customer.name })}
            </Tag>
          )
        )}
        <Select<Currency | 'all'>
          aria-label={t('payments.filters.currency')}
          value={filters.currency ?? 'all'}
          style={{ width: 150 }}
          onChange={(value) => filter({ currency: value === 'all' ? undefined : value })}
          options={[{ value: 'all', label: t('quotations.filters.allCurrencies') }, ...currencies.map((value) => ({ value, label: t(`customers.currencies.${value}`) }))]}
        />
        <Select<PaymentStatus | 'all'>
          aria-label={t('payments.filters.status')}
          value={filters.status ?? 'all'}
          style={{ width: 150 }}
          onChange={(value) => filter({ status: value === 'all' ? undefined : value })}
          options={[{ value: 'all', label: t('payments.filters.allStatuses') }, ...paymentStatuses.map((value) => ({ value, label: t(`payments.status.${value}`) }))]}
        />
        <Select<PaymentMethod | 'all'>
          aria-label={t('payments.filters.method')}
          value={filters.method ?? 'all'}
          style={{ width: 180 }}
          onChange={(value) => filter({ method: value === 'all' ? undefined : value })}
          options={[{ value: 'all', label: t('payments.filters.allMethods') }, ...paymentMethods.map((value) => ({ value, label: t(`payments.method.${value}`) }))]}
        />
        <Input
          type="date"
          aria-label={t('payments.filters.from')}
          style={{ width: 160 }}
          value={filters.paymentDateFrom ?? ''}
          onChange={(event) => filter({ paymentDateFrom: event.target.value === '' ? undefined : event.target.value })}
        />
        <Input
          type="date"
          aria-label={t('payments.filters.to')}
          style={{ width: 160 }}
          value={filters.paymentDateTo ?? ''}
          onChange={(event) => filter({ paymentDateTo: event.target.value === '' ? undefined : event.target.value })}
        />
        {invoice !== undefined && (
          <Tag closable closeIcon={<CloseOutlined />} onClose={() => setInvoice(undefined)}>
            {t('payments.filters.invoiceTag', { number: invoice.number })}
          </Tag>
        )}
      </Flex>
      {payments.isError && payments.data === undefined ? (
        <ErrorState error={payments.error} onRetry={() => void payments.refetch()} />
      ) : (
        <Table<PaymentSummary>
          rowKey="id"
          size="small"
          loading={payments.isFetching}
          dataSource={payments.data?.items ?? []}
          locale={{ emptyText: t('payments.list.empty') }}
          scroll={{ x: true }}
          pagination={{
            current: filters.page,
            pageSize: filters.pageSize,
            total: payments.data?.totalCount ?? 0,
            showSizeChanger: true,
            onChange: (page, pageSize) => setFilters((current) => ({ ...current, page: pageSize === current.pageSize ? page : 1, pageSize })),
          }}
          columns={[
            {
              key: 'date',
              title: t('payments.fields.paymentDate'),
              render: (_, payment) => <Link to={`/payments/${payment.id}`}>{formatDate(payment.paymentDate)}</Link>,
            },
            { key: 'customer', title: t('invoices.fields.customer'), render: (_, payment) => payment.customer.name },
            { key: 'invoices', title: t('payments.fields.invoices'), render: (_, payment) => payment.invoiceNumbers.join(', ') },
            { key: 'method', title: t('payments.fields.method'), render: (_, payment) => <PaymentMethodLabel method={payment.method} /> },
            { key: 'reference', title: t('payments.fields.reference'), render: (_, payment) => payment.reference ?? '—' },
            { key: 'status', title: t('payments.fields.status'), render: (_, payment) => <PaymentStatusTag status={payment.status} /> },
            { key: 'currency', title: t('invoices.fields.currency'), render: (_, payment) => payment.currency },
            ...(canSeePrices
              ? [
                  {
                    key: 'amount',
                    title: t('payments.fields.amount'),
                    align: 'right' as const,
                    render: (_: unknown, payment: PaymentSummary) => <PriceValue value={payment.amount} currency={payment.currency} />,
                  },
                ]
              : []),
          ]}
        />
      )}
    </Space>
  );
}

/** Issued invoices with something still owed (amounts only: needs Prices.View, like the API). */
function OutstandingList({ canRecord }: { canRecord: boolean }) {
  const { t } = useTranslation();
  const can = useCan();
  const canSeePrices = can('Prices.View');
  const [customer, setCustomer] = useState<PartyReference | undefined>(undefined);
  const [currency, setCurrency] = useState<Currency | undefined>(undefined);
  const [search, setSearch] = useState('');
  const [paging, setPaging] = useState({ page: 1, pageSize: 20 });
  const outstanding = useOutstandingInvoicesQuery({ ...paging, search, customerId: customer?.id, currency }, canSeePrices);

  if (!canSeePrices) {
    return <Alert type="info" showIcon title={t('payments.outstanding.needsPrices')} />;
  }

  return (
    <Space orientation="vertical" size={12} style={{ width: '100%' }}>
      <Flex wrap gap={12}>
        <Input.Search
          aria-label={t('payments.outstanding.search')}
          placeholder={t('payments.outstanding.search')}
          allowClear
          style={{ maxWidth: 260 }}
          onSearch={(value) => {
            setSearch(value);
            setPaging((current) => ({ ...current, page: 1 }));
          }}
        />
        {can('Customers.View') && (
          <CustomerPicker
            ariaLabel={t('payments.filters.customer')}
            placeholder={t('orders.filters.allCustomers')}
            activeOnly={false}
            allowClear
            style={{ width: 240 }}
            value={customer}
            onChange={(choice) => {
              setCustomer(choice === undefined ? undefined : { id: choice.id, name: choice.name });
              setPaging((current) => ({ ...current, page: 1 }));
            }}
          />
        )}
        <Select<Currency | 'all'>
          aria-label={t('payments.filters.currency')}
          value={currency ?? 'all'}
          style={{ width: 150 }}
          onChange={(value) => {
            setCurrency(value === 'all' ? undefined : value);
            setPaging((current) => ({ ...current, page: 1 }));
          }}
          options={[{ value: 'all', label: t('quotations.filters.allCurrencies') }, ...currencies.map((value) => ({ value, label: t(`customers.currencies.${value}`) }))]}
        />
      </Flex>
      <Typography.Text type="secondary">{t('payments.outstanding.help')}</Typography.Text>
      {outstanding.isError && outstanding.data === undefined ? (
        <Alert type="error" showIcon role="alert" title={describePaymentError(outstanding.error, t)} />
      ) : (
        <OutstandingTable
          rows={outstanding.data?.items ?? []}
          loading={outstanding.isFetching}
          total={outstanding.data?.totalCount ?? 0}
          paging={paging}
          onPage={(page, pageSize) => setPaging((current) => ({ page: pageSize === current.pageSize ? page : 1, pageSize }))}
          action={
            canRecord
              ? (invoice) => (
                  <Link to={`/payments/new?${new URLSearchParams({ invoiceId: invoice.id, invoiceNumber: invoice.number }).toString()}`}>
                    <Button size="small">{t('payments.create.action')}</Button>
                  </Link>
                )
              : undefined
          }
        />
      )}
    </Space>
  );
}
