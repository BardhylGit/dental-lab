import { PlusOutlined } from '@ant-design/icons';
import { Button, Card, Flex, Input, Select, Space, Table, Typography } from 'antd';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { ErrorState } from '../../shared/ui/States';
import { useCan } from '../auth/AuthProvider';
import { PriceValue } from '../catalog/PriceValue';
import { currencies, type Currency } from '../customers/customersApi';
import { formatDate } from '../orders/orderDates';
import { CustomerPicker } from '../orders/OrderLookups';
import { InvoicePaymentStatusTag } from '../payments/PaymentTags';
import type { PartyReference } from '../orders/ordersApi';
import { invoiceKinds, invoiceStatuses, useInvoicesQuery, type InvoiceKind, type InvoiceListParams, type InvoiceStatus, type InvoiceSummary } from './invoicesApi';
import { InvoiceKindLabel, InvoiceStatusTag } from './InvoiceStatusTag';

const defaultPageSize = 20;

/**
 * Invoices (T25), newest first, searched (number or customer), filtered (customer, status, kind,
 * currency, issue dates) and paged by the server; any filter change returns to page 1. Totals appear
 * only with Prices.View, each in its own currency (never summed across currencies). Drafts have no
 * number yet. Patient references are not listed.
 */
export function InvoicesPage() {
  const { t } = useTranslation();
  const can = useCan();
  const canCreate = can('Invoices.Create');
  const canSeePrices = can('Prices.View');
  const canFilterCustomers = can('Customers.View');
  const [params, setParams] = useState<InvoiceListParams>({
    page: 1,
    pageSize: defaultPageSize,
    search: '',
    customerId: undefined,
    status: undefined,
    currency: undefined,
    kind: undefined,
    issueDateFrom: undefined,
    issueDateTo: undefined,
  });
  const [customer, setCustomer] = useState<PartyReference | undefined>(undefined);
  const [issueFrom, setIssueFrom] = useState('');
  const [issueTo, setIssueTo] = useState('');
  const invoices = useInvoicesQuery(params);
  const rangeInvalid = issueFrom !== '' && issueTo !== '' && issueTo < issueFrom;

  /** Issue-date bounds (inclusive business dates); an inverted range is shown as an error and not requested. */
  const applyIssueDates = (from: string, to: string) => {
    setIssueFrom(from);
    setIssueTo(to);
    if (from !== '' && to !== '' && to < from) {
      return;
    }

    setParams((current) => ({ ...current, page: 1, issueDateFrom: from === '' ? undefined : from, issueDateTo: to === '' ? undefined : to }));
  };

  return (
    <Card>
      <Flex justify="space-between" align="center" wrap gap={12} style={{ marginBottom: 16 }}>
        <Typography.Title level={2} style={{ margin: 0 }}>
          {t('invoices.title')}
        </Typography.Title>
        {canCreate && (
          <Link to="/invoices/new">
            <Button type="primary" icon={<PlusOutlined />}>
              {t('invoices.create')}
            </Button>
          </Link>
        )}
      </Flex>
      <Typography.Paragraph type="secondary">{t('invoices.nonFiscal')}</Typography.Paragraph>
      <Flex wrap gap={12} style={{ marginBottom: 16 }}>
        <Input.Search
          aria-label={t('invoices.search')}
          placeholder={t('invoices.search')}
          allowClear
          style={{ maxWidth: 320 }}
          onSearch={(search) => setParams((current) => ({ ...current, page: 1, search }))}
        />
        {canFilterCustomers && (
          <CustomerPicker
            ariaLabel={t('invoices.filters.customer')}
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
        <Select<InvoiceStatus | 'all'>
          aria-label={t('invoices.filters.status')}
          value={params.status ?? 'all'}
          style={{ width: 160 }}
          onChange={(value) => setParams((current) => ({ ...current, page: 1, status: value === 'all' ? undefined : value }))}
          options={[{ value: 'all', label: t('orders.filters.allStatuses') }, ...invoiceStatuses.map((status) => ({ value: status, label: t(`invoices.status.${status}`) }))]}
        />
        <Select<InvoiceKind | 'all'>
          aria-label={t('invoices.filters.kind')}
          value={params.kind ?? 'all'}
          style={{ width: 170 }}
          onChange={(value) => setParams((current) => ({ ...current, page: 1, kind: value === 'all' ? undefined : value }))}
          options={[{ value: 'all', label: t('invoices.filters.allKinds') }, ...invoiceKinds.map((kind) => ({ value: kind, label: t(`invoices.kind.${kind}`) }))]}
        />
        <Select<Currency | 'all'>
          aria-label={t('invoices.filters.currency')}
          value={params.currency ?? 'all'}
          style={{ width: 150 }}
          onChange={(value) => setParams((current) => ({ ...current, page: 1, currency: value === 'all' ? undefined : value }))}
          options={[{ value: 'all', label: t('quotations.filters.allCurrencies') }, ...currencies.map((value) => ({ value, label: t(`customers.currencies.${value}`) }))]}
        />
        <Space orientation="vertical" size={2}>
          <Space.Compact>
            <Input
              type="date"
              aria-label={t('invoices.filters.issueFrom')}
              title={t('invoices.filters.issueFrom')}
              status={rangeInvalid ? 'error' : undefined}
              value={issueFrom}
              onChange={(event) => applyIssueDates(event.target.value, issueTo)}
              style={{ width: 150 }}
            />
            <Input
              type="date"
              aria-label={t('invoices.filters.issueTo')}
              title={t('invoices.filters.issueTo')}
              status={rangeInvalid ? 'error' : undefined}
              value={issueTo}
              onChange={(event) => applyIssueDates(issueFrom, event.target.value)}
              style={{ width: 150 }}
            />
            {(issueFrom !== '' || issueTo !== '') && <Button onClick={() => applyIssueDates('', '')}>{t('quotations.filters.clearIssue')}</Button>}
          </Space.Compact>
          {rangeInvalid && (
            <Typography.Text type="danger" role="alert" style={{ fontSize: 12 }}>
              {t('quotations.filters.issueRangeInvalid')}
            </Typography.Text>
          )}
        </Space>
      </Flex>
      {invoices.isError && invoices.data === undefined ? (
        <ErrorState error={invoices.error} onRetry={() => void invoices.refetch()} />
      ) : (
        <Table<InvoiceSummary>
          rowKey="id"
          size="middle"
          loading={invoices.isFetching}
          dataSource={invoices.data?.items ?? []}
          locale={{ emptyText: t('invoices.empty') }}
          scroll={{ x: true }}
          pagination={{
            current: params.page,
            pageSize: params.pageSize,
            total: invoices.data?.totalCount ?? 0,
            showSizeChanger: true,
            onChange: (page, pageSize) => setParams((current) => ({ ...current, page: pageSize === current.pageSize ? page : 1, pageSize })),
          }}
          columns={[
            {
              key: 'number',
              title: t('invoices.fields.number'),
              render: (_, invoice) => <Link to={`/invoices/${invoice.id}`}>{invoice.number ?? t('invoices.draftLabel')}</Link>,
            },
            { key: 'customer', title: t('invoices.fields.customer'), render: (_, invoice) => invoice.customer.name },
            { key: 'kind', title: t('invoices.fields.kind'), render: (_, invoice) => <InvoiceKindLabel kind={invoice.kind} orderCount={invoice.orderCount} /> },
            { key: 'issueDate', title: t('invoices.fields.issueDate'), render: (_, invoice) => formatDate(invoice.issueDate) },
            { key: 'status', title: t('invoices.fields.status'), render: (_, invoice) => <InvoiceStatusTag status={invoice.status} /> },
            ...(can('Payments.View')
              ? [
                  {
                    key: 'payment',
                    title: t('payments.invoiceStatus.title'),
                    render: (_: unknown, invoice: InvoiceSummary) => (invoice.payment === undefined ? '—' : <InvoicePaymentStatusTag status={invoice.payment.status} />),
                  },
                ]
              : []),
            { key: 'currency', title: t('invoices.fields.currency'), render: (_, invoice) => invoice.currency },
            { key: 'orders', title: t('invoices.fields.orderCount'), align: 'right', render: (_, invoice) => (invoice.kind === 'Orders' ? invoice.orderCount : '—') },
            ...(canSeePrices
              ? [
                  {
                    key: 'total',
                    title: t('invoices.fields.total'),
                    align: 'right' as const,
                    render: (_: unknown, invoice: InvoiceSummary) => <PriceValue value={invoice.total} currency={invoice.currency} />,
                  },
                ]
              : []),
          ]}
        />
      )}
    </Card>
  );
}
