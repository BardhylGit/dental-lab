import { PlusOutlined } from '@ant-design/icons';
import { Button, Flex, Input, Select, Space, Table, Tag } from 'antd';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { ErrorState } from '../../shared/ui/States';
import { useCan } from '../auth/AuthProvider';
import { useMaterialCategoriesQuery, useMaterialsQuery, useSuppliersQuery, type Material, type MaterialListParams } from './inventoryApi';
import { ActiveTag, InventoryPage } from './InventoryShared';
import { MaterialCategoriesModal } from './MaterialCategoriesModal';
import { formatQuantity } from './quantities';

type StatusFilter = 'all' | 'active' | 'inactive';

const defaultPageSize = 20;

/**
 * `/inventory/materials` (Materials.View): the material register (configuration only; stock is in the
 * stock section). Created and changed with Materials.Manage. Costs are never listed here.
 */
export function MaterialsPage() {
  const { t } = useTranslation();
  const can = useCan();
  const [params, setParams] = useState<MaterialListParams>({ page: 1, pageSize: defaultPageSize, search: '', categoryId: undefined, supplierId: undefined, isActive: undefined });
  const [categoriesOpen, setCategoriesOpen] = useState(false);
  const materials = useMaterialsQuery(params);
  const categories = useMaterialCategoriesQuery();
  const suppliers = useSuppliersQuery({ page: 1, pageSize: 100, search: '', isActive: undefined });
  const status: StatusFilter = params.isActive === undefined ? 'all' : params.isActive ? 'active' : 'inactive';

  return (
    <InventoryPage
      title={t('inventory.materials.title')}
      actions={
        <Space wrap>
          <Button onClick={() => setCategoriesOpen(true)}>{t('inventory.categories.open')}</Button>
          {can('Materials.Manage') && (
            <Link to="/inventory/materials/new">
              <Button type="primary" icon={<PlusOutlined />}>
                {t('inventory.materials.create')}
              </Button>
            </Link>
          )}
        </Space>
      }
    >
      {categoriesOpen && <MaterialCategoriesModal onClose={() => setCategoriesOpen(false)} />}
      <Flex wrap gap={12} style={{ marginBottom: 16 }}>
        <Input.Search
          aria-label={t('inventory.materials.search')}
          placeholder={t('inventory.materials.search')}
          allowClear
          style={{ maxWidth: 320 }}
          onSearch={(search) => setParams((current) => ({ ...current, page: 1, search }))}
        />
        <Select<StatusFilter>
          aria-label={t('inventory.materials.statusFilter')}
          value={status}
          style={{ width: 170 }}
          onChange={(value) => setParams((current) => ({ ...current, page: 1, isActive: value === 'all' ? undefined : value === 'active' }))}
          options={[
            { value: 'all', label: t('inventory.filters.allStatuses') },
            { value: 'active', label: t('inventory.filters.active') },
            { value: 'inactive', label: t('inventory.filters.inactive') },
          ]}
        />
        <Select<string>
          aria-label={t('inventory.materials.categoryFilter')}
          value={params.categoryId ?? 'all'}
          style={{ width: 200 }}
          loading={categories.isFetching}
          onChange={(value) => setParams((current) => ({ ...current, page: 1, categoryId: value === 'all' ? undefined : value }))}
          options={[{ value: 'all', label: t('inventory.filters.allCategories') }, ...(categories.data ?? []).map((category) => ({ value: category.id, label: category.name }))]}
        />
        <Select<string>
          aria-label={t('inventory.materials.supplierFilter')}
          value={params.supplierId ?? 'all'}
          style={{ width: 220 }}
          loading={suppliers.isFetching}
          onChange={(value) => setParams((current) => ({ ...current, page: 1, supplierId: value === 'all' ? undefined : value }))}
          options={[{ value: 'all', label: t('inventory.filters.allSuppliers') }, ...(suppliers.data?.items ?? []).map((supplier) => ({ value: supplier.id, label: supplier.name }))]}
        />
      </Flex>
      {materials.isError && materials.data === undefined ? (
        <ErrorState error={materials.error} onRetry={() => void materials.refetch()} />
      ) : (
        <Table<Material>
          rowKey="id"
          size="middle"
          loading={materials.isFetching}
          dataSource={materials.data?.items ?? []}
          locale={{ emptyText: t('inventory.materials.empty') }}
          scroll={{ x: true }}
          pagination={{
            current: params.page,
            pageSize: params.pageSize,
            total: materials.data?.totalCount ?? 0,
            showSizeChanger: true,
            onChange: (page, pageSize) => setParams((current) => ({ ...current, page: pageSize === current.pageSize ? page : 1, pageSize })),
          }}
          columns={[
            { key: 'code', title: t('inventory.materials.fields.code'), dataIndex: 'code' },
            { key: 'name', title: t('inventory.materials.fields.name'), render: (_, material) => <Link to={`/inventory/materials/${material.id}`}>{material.name}</Link> },
            { key: 'unit', title: t('inventory.materials.fields.unit'), dataIndex: 'unit' },
            {
              key: 'minimum',
              title: t('inventory.materials.fields.minimum'),
              align: 'right',
              render: (_, material) => (material.minimumQuantity === null ? t('inventory.stock.noMinimum') : formatQuantity(material.minimumQuantity, material.quantityDecimals)),
            },
            { key: 'category', title: t('inventory.materials.fields.categoryColumn'), render: (_, material) => material.category?.name ?? '—' },
            { key: 'supplier', title: t('inventory.materials.fields.supplierColumn'), render: (_, material) => material.supplier?.name ?? '—' },
            {
              key: 'batches',
              title: t('inventory.materials.fields.tracksBatches'),
              render: (_, material) => (material.tracksBatches ? <Tag>{t('inventory.yes')}</Tag> : t('inventory.no')),
            },
            { key: 'status', title: t('inventory.materials.fields.status'), render: (_, material) => <ActiveTag active={material.isActive} /> },
          ]}
        />
      )}
    </InventoryPage>
  );
}
