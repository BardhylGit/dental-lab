import { PlusOutlined } from '@ant-design/icons';
import { Button, Card, Flex, Input, Select, Table, Tag, Typography } from 'antd';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { ErrorState } from '../../shared/ui/States';
import { useCan } from '../auth/AuthProvider';
import { currencies, useCustomersQuery, type Currency, type CustomerListParams, type CustomerSummary } from './customersApi';

type StatusFilter = 'all' | 'active' | 'inactive';

const defaultPageSize = 20;

/**
 * Customers (the billing parties, D001), searched, filtered and paged by the server. Requires
 * Customers.View; creating needs Customers.Manage (the button is hidden without it).
 */
export function CustomersPage() {
  const { t } = useTranslation();
  const can = useCan();
  const canManage = can('Customers.Manage');
  const [params, setParams] = useState<CustomerListParams>({ page: 1, pageSize: defaultPageSize, search: '', isActive: undefined, currency: undefined });
  const customers = useCustomersQuery(params);

  const status: StatusFilter = params.isActive === undefined ? 'all' : params.isActive ? 'active' : 'inactive';

  return (
    <Card>
      <Flex justify="space-between" align="center" wrap gap={12} style={{ marginBottom: 16 }}>
        <Typography.Title level={2} style={{ margin: 0 }}>
          {t('customers.title')}
        </Typography.Title>
        {canManage && (
          <Link to="/customers/new">
            <Button type="primary" icon={<PlusOutlined />}>
              {t('customers.create')}
            </Button>
          </Link>
        )}
      </Flex>
      <Flex wrap gap={12} style={{ marginBottom: 16 }}>
        <Input.Search
          aria-label={t('customers.search')}
          placeholder={t('customers.search')}
          allowClear
          style={{ maxWidth: 360 }}
          onSearch={(search) => setParams((current) => ({ ...current, page: 1, search }))}
        />
        <Select<StatusFilter>
          aria-label={t('customers.statusFilter')}
          value={status}
          style={{ width: 160 }}
          onChange={(value) => setParams((current) => ({ ...current, page: 1, isActive: value === 'all' ? undefined : value === 'active' }))}
          options={[
            { value: 'all', label: t('customers.filter.all') },
            { value: 'active', label: t('customers.filter.active') },
            { value: 'inactive', label: t('customers.filter.inactive') },
          ]}
        />
        <Select<Currency | 'all'>
          aria-label={t('customers.currencyFilter')}
          value={params.currency ?? 'all'}
          style={{ width: 200 }}
          onChange={(value) => setParams((current) => ({ ...current, page: 1, currency: value === 'all' ? undefined : value }))}
          options={[
            { value: 'all', label: t('customers.filter.allCurrencies') },
            ...currencies.map((currency) => ({ value: currency, label: t(`customers.currencies.${currency}`) })),
          ]}
        />
      </Flex>
      {customers.isError && customers.data === undefined ? (
        <ErrorState error={customers.error} onRetry={() => void customers.refetch()} />
      ) : (
        <Table<CustomerSummary>
          rowKey="id"
          size="middle"
          loading={customers.isFetching}
          dataSource={customers.data?.items ?? []}
          locale={{ emptyText: t('customers.empty') }}
          scroll={{ x: true }}
          pagination={{
            current: params.page,
            pageSize: params.pageSize,
            total: customers.data?.totalCount ?? 0,
            showSizeChanger: true,
            onChange: (page, pageSize) => setParams((current) => ({ ...current, page: pageSize === current.pageSize ? page : 1, pageSize })),
          }}
          columns={[
            {
              key: 'name',
              title: t('customers.fields.name'),
              render: (_, customer) => <Link to={`/customers/${customer.id}`}>{customer.name}</Link>,
            },
            { key: 'businessIdentifier', title: t('customers.fields.nipt'), render: (_, customer) => customer.businessIdentifier ?? '' },
            { key: 'phone', title: t('customers.fields.phone'), render: (_, customer) => customer.phone ?? '' },
            { key: 'email', title: t('customers.fields.email'), render: (_, customer) => customer.email ?? '' },
            { key: 'currency', title: t('customers.fields.defaultCurrency'), dataIndex: 'defaultCurrency' },
            { key: 'dentistCount', title: t('customers.fields.dentistCount'), dataIndex: 'dentistCount' },
            {
              key: 'status',
              title: t('customers.fields.status'),
              render: (_, customer) => (
                <Tag color={customer.isActive ? 'green' : 'default'}>{t(customer.isActive ? 'customers.active' : 'customers.inactive')}</Tag>
              ),
            },
          ]}
        />
      )}
    </Card>
  );
}
