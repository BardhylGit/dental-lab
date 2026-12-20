import { PlusOutlined } from '@ant-design/icons';
import { Button, Flex, Input, Select, Space, Table, Typography } from 'antd';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { ErrorState } from '../../shared/ui/States';
import { useCan } from '../auth/AuthProvider';
import { useMaterialCategoriesQuery, useStockQuery, type StockLine, type StockListParams } from './inventoryApi';
import { ActiveTag, BelowMinimumTag, InventoryPage } from './InventoryShared';
import { formatQuantity, quantityWithUnit } from './quantities';

type StatusFilter = 'all' | 'active' | 'inactive';
type LevelFilter = 'all' | 'below' | 'notBelow';

const defaultPageSize = 20;

/**
 * `/inventory/stock` (Inventory.View): every material with its stock from the ledger, filtered and paged
 * by the server, with a below-minimum marker (an indicator only: no alerts, nothing blocked). Category
 * names for the filter need Materials.View.
 */
export function StockPage() {
  const { t } = useTranslation();
  const can = useCan();
  const [params, setParams] = useState<StockListParams>({ page: 1, pageSize: defaultPageSize, search: '', categoryId: undefined, isActive: undefined, belowMinimum: undefined });
  const stock = useStockQuery(params);
  const categories = useMaterialCategoriesQuery(can('Materials.View'));

  const status: StatusFilter = params.isActive === undefined ? 'all' : params.isActive ? 'active' : 'inactive';
  const level: LevelFilter = params.belowMinimum === undefined ? 'all' : params.belowMinimum ? 'below' : 'notBelow';

  return (
    <InventoryPage
      title={t('inventory.stock.title')}
      help={t('inventory.stock.help')}
      actions={
        can('Inventory.Manage') && (
          <Link to="/inventory/movements/new">
            <Button type="primary" icon={<PlusOutlined />}>
              {t('inventory.stock.record')}
            </Button>
          </Link>
        )
      }
    >
      <Flex wrap gap={12} style={{ marginBottom: 16 }}>
        <Input.Search
          aria-label={t('inventory.stock.search')}
          placeholder={t('inventory.stock.search')}
          allowClear
          style={{ maxWidth: 320 }}
          onSearch={(search) => setParams((current) => ({ ...current, page: 1, search }))}
        />
        <Select<LevelFilter>
          aria-label={t('inventory.stock.fields.minimum')}
          value={level}
          style={{ width: 230 }}
          onChange={(value) => setParams((current) => ({ ...current, page: 1, belowMinimum: value === 'all' ? undefined : value === 'below' }))}
          options={[
            { value: 'all', label: t('inventory.filters.allLevels') },
            { value: 'below', label: t('inventory.filters.belowMinimum') },
            { value: 'notBelow', label: t('inventory.filters.atOrAboveMinimum') },
          ]}
        />
        <Select<StatusFilter>
          aria-label={t('inventory.stock.fields.status')}
          value={status}
          style={{ width: 170 }}
          onChange={(value) => setParams((current) => ({ ...current, page: 1, isActive: value === 'all' ? undefined : value === 'active' }))}
          options={[
            { value: 'all', label: t('inventory.filters.allStatuses') },
            { value: 'active', label: t('inventory.filters.active') },
            { value: 'inactive', label: t('inventory.filters.inactive') },
          ]}
        />
        {categories.data !== undefined && (
          <Select<string>
            aria-label={t('inventory.materials.categoryFilter')}
            value={params.categoryId ?? 'all'}
            style={{ width: 200 }}
            onChange={(value) => setParams((current) => ({ ...current, page: 1, categoryId: value === 'all' ? undefined : value }))}
            options={[{ value: 'all', label: t('inventory.filters.allCategories') }, ...categories.data.map((category) => ({ value: category.id, label: category.name }))]}
          />
        )}
      </Flex>
      {stock.isError && stock.data === undefined ? (
        <ErrorState error={stock.error} onRetry={() => void stock.refetch()} />
      ) : (
        <Table<StockLine>
          rowKey={(line) => line.material.id}
          size="middle"
          loading={stock.isFetching}
          dataSource={stock.data?.items ?? []}
          locale={{ emptyText: t('inventory.stock.empty') }}
          scroll={{ x: true }}
          pagination={{
            current: params.page,
            pageSize: params.pageSize,
            total: stock.data?.totalCount ?? 0,
            showSizeChanger: true,
            onChange: (page, pageSize) => setParams((current) => ({ ...current, page: pageSize === current.pageSize ? page : 1, pageSize })),
          }}
          columns={[
            { key: 'code', title: t('inventory.stock.fields.code'), render: (_, line) => line.material.code },
            {
              key: 'name',
              title: t('inventory.stock.fields.name'),
              render: (_, line) => <Link to={`/inventory/stock/${line.material.id}`}>{line.material.name}</Link>,
            },
            {
              key: 'quantity',
              title: t('inventory.stock.fields.quantity'),
              align: 'right',
              render: (_, line) => (
                <Space size={4} wrap style={{ justifyContent: 'flex-end' }}>
                  <Typography.Text strong>{quantityWithUnit(line.quantity, line.quantityDecimals, line.material.unit)}</Typography.Text>
                  {line.belowMinimum && <BelowMinimumTag />}
                </Space>
              ),
            },
            {
              key: 'minimum',
              title: t('inventory.stock.fields.minimum'),
              align: 'right',
              render: (_, line) => (line.minimumQuantity === null ? t('inventory.stock.noMinimum') : formatQuantity(line.minimumQuantity, line.quantityDecimals)),
            },
            { key: 'status', title: t('inventory.stock.fields.status'), render: (_, line) => <ActiveTag active={line.isActive} /> },
          ]}
        />
      )}
    </InventoryPage>
  );
}
