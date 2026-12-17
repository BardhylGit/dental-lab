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
import type { PartyReference } from '../orders/ordersApi';
import { OrderReference } from './OrderReference';
import { isConverted } from './quotationRules';
import { quotationStatuses, useQuotationsQuery, type QuotationListParams, type QuotationStatus, type QuotationSummary } from './quotationsApi';
import { QuotationStatusTag } from './QuotationStatusTag';

const defaultPageSize = 20;

/**
 * Quotations (T22), newest first, searched, filtered (customer, status, currency, issue dates) and
 * paged by the server; any filter change returns to page 1. Totals appear only with Prices.View, each
 * in its own currency. Drafts have no number yet. Patient references are not listed.
 */
export function QuotationsPage() {
  const { t } = useTranslation();
  const can = useCan();
  const canCreate = can('Quotations.Manage');
  const canSeePrices = can('Prices.View');
  const canFilterCustomers = can('Customers.View');
  const [params, setParams] = useState<QuotationListParams>({
    page: 1,
    pageSize: defaultPageSize,
    search: '',
    customerId: undefined,
    status: undefined,
    currency: undefined,
    issueDateFrom: undefined,
    issueDateTo: undefined,
  });
  const [customer, setCustomer] = useState<PartyReference | undefined>(undefined);
  const [issueFrom, setIssueFrom] = useState('');
  const [issueTo, setIssueTo] = useState('');
  const quotations = useQuotationsQuery(params);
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
          {t('quotations.title')}
        </Typography.Title>
        {canCreate && (
          <Link to="/quotations/new">
            <Button type="primary" icon={<PlusOutlined />}>
              {t('quotations.create')}
            </Button>
          </Link>
        )}
      </Flex>
      <Flex wrap gap={12} style={{ marginBottom: 16 }}>
        <Input.Search
          aria-label={t('quotations.search')}
          placeholder={t('quotations.search')}
          allowClear
          style={{ maxWidth: 340 }}
          onSearch={(search) => setParams((current) => ({ ...current, page: 1, search }))}
        />
        {canFilterCustomers && (
          <CustomerPicker
            ariaLabel={t('quotations.filters.customer')}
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
        <Select<QuotationStatus | 'all'>
          aria-label={t('quotations.filters.status')}
          value={params.status ?? 'all'}
          style={{ width: 170 }}
          onChange={(value) => setParams((current) => ({ ...current, page: 1, status: value === 'all' ? undefined : value }))}
          options={[{ value: 'all', label: t('orders.filters.allStatuses') }, ...quotationStatuses.map((status) => ({ value: status, label: t(`quotations.status.${status}`) }))]}
        />
        <Select<Currency | 'all'>
          aria-label={t('quotations.filters.currency')}
          value={params.currency ?? 'all'}
          style={{ width: 150 }}
          onChange={(value) => setParams((current) => ({ ...current, page: 1, currency: value === 'all' ? undefined : value }))}
          options={[{ value: 'all', label: t('quotations.filters.allCurrencies') }, ...currencies.map((value) => ({ value, label: t(`customers.currencies.${value}`) }))]}
        />
        <Space orientation="vertical" size={2}>
          <Space.Compact>
            <Input
              type="date"
              aria-label={t('quotations.filters.issueFrom')}
              title={t('quotations.filters.issueFrom')}
              status={rangeInvalid ? 'error' : undefined}
              value={issueFrom}
              onChange={(event) => applyIssueDates(event.target.value, issueTo)}
              style={{ width: 150 }}
            />
            <Input
              type="date"
              aria-label={t('quotations.filters.issueTo')}
              title={t('quotations.filters.issueTo')}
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
      {quotations.isError && quotations.data === undefined ? (
        <ErrorState error={quotations.error} onRetry={() => void quotations.refetch()} />
      ) : (
        <Table<QuotationSummary>
          rowKey="id"
          size="middle"
          loading={quotations.isFetching}
          dataSource={quotations.data?.items ?? []}
          locale={{ emptyText: t('quotations.empty') }}
          scroll={{ x: true }}
          pagination={{
            current: params.page,
            pageSize: params.pageSize,
            total: quotations.data?.totalCount ?? 0,
            showSizeChanger: true,
            onChange: (page, pageSize) => setParams((current) => ({ ...current, page: pageSize === current.pageSize ? page : 1, pageSize })),
          }}
          columns={[
            {
              key: 'number',
              title: t('quotations.fields.number'),
              render: (_, quotation) => <Link to={`/quotations/${quotation.id}`}>{quotation.number ?? t('quotations.draftLabel')}</Link>,
            },
            { key: 'customer', title: t('quotations.fields.customer'), render: (_, quotation) => quotation.customer.name },
            { key: 'issueDate', title: t('quotations.fields.issueDate'), render: (_, quotation) => formatDate(quotation.issueDate) },
            { key: 'validUntil', title: t('quotations.fields.validUntil'), render: (_, quotation) => formatDate(quotation.validUntil) },
            {
              key: 'status',
              title: t('quotations.fields.status'),
              render: (_, quotation) => <QuotationStatusTag status={quotation.status} converted={isConverted(quotation)} />,
            },
            { key: 'currency', title: t('quotations.fields.currency'), render: (_, quotation) => quotation.currency },
            ...(canSeePrices
              ? [
                  {
                    key: 'total',
                    title: t('quotations.fields.total'),
                    align: 'right' as const,
                    render: (_: unknown, quotation: QuotationSummary) => <PriceValue value={quotation.total} currency={quotation.currency} />,
                  },
                ]
              : []),
            {
              key: 'orders',
              title: t('quotations.fields.orders'),
              render: (_, quotation) => (
                <Space orientation="vertical" size={0}>
                  {quotation.sourceOrder !== null && (
                    <span>
                      {t('quotations.sourceOrderShort')} <OrderReference order={quotation.sourceOrder} />
                    </span>
                  )}
                  {quotation.convertedOrder !== undefined && quotation.convertedOrder !== null && (
                    <span>
                      {t('quotations.convertedOrderShort')} <OrderReference order={quotation.convertedOrder} />
                    </span>
                  )}
                </Space>
              ),
            },
          ]}
        />
      )}
    </Card>
  );
}
