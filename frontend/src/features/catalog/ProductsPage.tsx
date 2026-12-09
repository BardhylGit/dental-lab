import { PlusOutlined, TagsOutlined } from '@ant-design/icons';
import { Button, Card, Flex, Input, Select, Space, Table, Tag, Typography } from 'antd';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { ErrorState } from '../../shared/ui/States';
import { useCan } from '../auth/AuthProvider';
import { useCategoriesQuery, useProductsQuery, type Product, type ProductListParams } from './catalogApi';
import { CategoriesModal } from './CategoriesModal';
import { PriceValue } from './PriceValue';

type StatusFilter = 'all' | 'active' | 'inactive';

const defaultPageSize = 20;

/**
 * The product catalog (T12), searched, filtered and paged by the server. Requires Products.View.
 * Standard prices appear only with Prices.View (the API omits them otherwise); creating a product
 * needs Products.Manage.
 */
export function ProductsPage() {
  const { t } = useTranslation();
  const can = useCan();
  const canManage = can('Products.Manage');
  const pricesVisible = can('Prices.View');
  const [params, setParams] = useState<ProductListParams>({ page: 1, pageSize: defaultPageSize, search: '', categoryId: undefined, isActive: undefined });
  const [categoriesOpen, setCategoriesOpen] = useState(false);
  const products = useProductsQuery(params);
  const categories = useCategoriesQuery();

  const status: StatusFilter = params.isActive === undefined ? 'all' : params.isActive ? 'active' : 'inactive';

  return (
    <Card>
      <Flex justify="space-between" align="center" wrap gap={12} style={{ marginBottom: 16 }}>
        <Typography.Title level={2} style={{ margin: 0 }}>
          {t('catalog.title')}
        </Typography.Title>
        <Space wrap>
          <Button icon={<TagsOutlined />} onClick={() => setCategoriesOpen(true)}>
            {t('catalog.categories.open')}
          </Button>
          {canManage && (
            <Link to="/products/new">
              <Button type="primary" icon={<PlusOutlined />}>
                {t('catalog.create')}
              </Button>
            </Link>
          )}
        </Space>
      </Flex>
      <Flex wrap gap={12} style={{ marginBottom: 16 }}>
        <Input.Search
          aria-label={t('catalog.search')}
          placeholder={t('catalog.search')}
          allowClear
          style={{ maxWidth: 360 }}
          onSearch={(search) => setParams((current) => ({ ...current, page: 1, search }))}
        />
        <Select<string>
          aria-label={t('catalog.categoryFilter')}
          value={params.categoryId ?? 'all'}
          style={{ width: 220 }}
          onChange={(value) => setParams((current) => ({ ...current, page: 1, categoryId: value === 'all' ? undefined : value }))}
          options={[
            { value: 'all', label: t('catalog.filter.allCategories') },
            ...(categories.data ?? []).map((category) => ({ value: category.id, label: category.name })),
          ]}
        />
        <Select<StatusFilter>
          aria-label={t('catalog.statusFilter')}
          value={status}
          style={{ width: 160 }}
          onChange={(value) => setParams((current) => ({ ...current, page: 1, isActive: value === 'all' ? undefined : value === 'active' }))}
          options={[
            { value: 'all', label: t('catalog.filter.all') },
            { value: 'active', label: t('catalog.filter.active') },
            { value: 'inactive', label: t('catalog.filter.inactive') },
          ]}
        />
      </Flex>
      {products.isError && products.data === undefined ? (
        <ErrorState error={products.error} onRetry={() => void products.refetch()} />
      ) : (
        <Table<Product>
          rowKey="id"
          size="middle"
          loading={products.isFetching}
          dataSource={products.data?.items ?? []}
          locale={{ emptyText: t('catalog.empty') }}
          scroll={{ x: true }}
          pagination={{
            current: params.page,
            pageSize: params.pageSize,
            total: products.data?.totalCount ?? 0,
            showSizeChanger: true,
            onChange: (page, pageSize) => setParams((current) => ({ ...current, page: pageSize === current.pageSize ? page : 1, pageSize })),
          }}
          columns={[
            { key: 'code', title: t('catalog.fields.code'), dataIndex: 'code' },
            {
              key: 'name',
              title: t('catalog.fields.name'),
              render: (_, product) => <Link to={`/products/${product.id}`}>{product.name}</Link>,
            },
            { key: 'unit', title: t('catalog.fields.unit'), dataIndex: 'unit' },
            { key: 'category', title: t('catalog.fields.category'), render: (_, product) => product.category?.name ?? '' },
            ...(pricesVisible
              ? (['ALL', 'EUR'] as const).map((currency) => ({
                  key: `price-${currency}`,
                  title: t('catalog.prices.column', { currency }),
                  render: (_: unknown, product: Product) => (
                    <PriceValue value={product.prices === undefined ? undefined : currency === 'ALL' ? product.prices.all : product.prices.eur} currency={currency} />
                  ),
                }))
              : []),
            {
              key: 'status',
              title: t('catalog.fields.status'),
              render: (_, product) => <Tag color={product.isActive ? 'green' : 'default'}>{t(product.isActive ? 'catalog.active' : 'catalog.inactive')}</Tag>,
            },
          ]}
        />
      )}
      {categoriesOpen && <CategoriesModal onClose={() => setCategoriesOpen(false)} />}
    </Card>
  );
}
