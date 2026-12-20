import { PlusOutlined } from '@ant-design/icons';
import { Button, Card, Descriptions, Space, Table, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';
import { ErrorState, LoadingState } from '../../shared/ui/States';
import { useCan } from '../auth/AuthProvider';
import { businessToday } from '../orders/orderDates';
import { useMaterialStockQuery, useMovementsQuery, type BatchStock } from './inventoryApi';
import { ActiveTag, BelowMinimumTag, ExpiryValue, InventoryPage } from './InventoryShared';
import { MovementsTable } from './MovementsTable';
import { formatQuantity, quantityWithUnit } from './quantities';

const recentCount = 10;

/**
 * `/inventory/stock/:materialId` (Inventory.View): one material's stock, the stock of each of its
 * batches (expired ones marked, never blocked) and its latest movements (read-only).
 */
export function StockDetailsPage() {
  const { t } = useTranslation();
  const can = useCan();
  const { materialId } = useParams();
  const stock = useMaterialStockQuery(materialId);
  const recent = useMovementsQuery(
    { page: 1, pageSize: recentCount, materialId, batchId: undefined, type: undefined, orderId: undefined, dateFrom: undefined, dateTo: undefined },
    materialId !== undefined,
  );
  const today = businessToday();

  if (stock.isPending) {
    return <LoadingState />;
  }

  if (stock.isError) {
    return <ErrorState error={stock.error} onRetry={() => void stock.refetch()} />;
  }

  const { stock: line, batches } = stock.data;
  const material = line.material;

  return (
    <InventoryPage
      title={t('inventory.stock.details.title', { code: material.code, name: material.name })}
      actions={
        <Space wrap>
          {can('Inventory.Manage') && (
            <Link to={`/inventory/movements/new?materialId=${encodeURIComponent(material.id)}`}>
              <Button type="primary" icon={<PlusOutlined />}>
                {t('inventory.stock.record')}
              </Button>
            </Link>
          )}
          {can('Materials.View') && <Link to={`/inventory/materials/${material.id}`}>{t('inventory.stock.details.openMaterial')}</Link>}
          <Link to="/inventory/stock">{t('inventory.stock.details.back')}</Link>
        </Space>
      }
    >
      <Space orientation="vertical" size={16} style={{ width: '100%' }}>
        <Descriptions size="small" bordered column={{ xs: 1, md: 2 }}>
          <Descriptions.Item label={t('inventory.stock.details.quantity')}>
            <Space size={4} wrap>
              <Typography.Text strong data-testid="material-stock">
                {quantityWithUnit(line.quantity, line.quantityDecimals, material.unit)}
              </Typography.Text>
              {line.belowMinimum && <BelowMinimumTag />}
            </Space>
          </Descriptions.Item>
          <Descriptions.Item label={t('inventory.stock.details.minimum')}>
            {line.minimumQuantity === null ? t('inventory.stock.noMinimum') : quantityWithUnit(line.minimumQuantity, line.quantityDecimals, material.unit)}
          </Descriptions.Item>
          <Descriptions.Item label={t('inventory.stock.details.tracksBatches')}>{t(line.tracksBatches ? 'inventory.yes' : 'inventory.no')}</Descriptions.Item>
          <Descriptions.Item label={t('inventory.stock.fields.status')}>
            <ActiveTag active={line.isActive} />
          </Descriptions.Item>
        </Descriptions>

        {line.tracksBatches && (
          <Card size="small" title={t('inventory.stock.details.batchesTitle')}>
            <Table<BatchStock>
              rowKey="batchId"
              size="small"
              pagination={false}
              dataSource={[...batches]}
              locale={{ emptyText: t('inventory.stock.details.batchesEmpty') }}
              scroll={{ x: true }}
              columns={[
                { key: 'lot', title: t('inventory.batch.lotNumber'), render: (_, batch) => batch.lotNumber },
                { key: 'expiry', title: t('inventory.batch.expiryDate'), render: (_, batch) => <ExpiryValue expiryDate={batch.expiryDate} today={today} /> },
                {
                  key: 'quantity',
                  title: t('inventory.batch.quantity'),
                  align: 'right',
                  render: (_, batch) => formatQuantity(batch.quantity, line.quantityDecimals),
                },
                { key: 'status', title: t('inventory.batch.status'), render: (_, batch) => <ActiveTag active={batch.isActive} /> },
              ]}
            />
          </Card>
        )}

        <Card
          size="small"
          title={t('inventory.stock.details.recentTitle')}
          extra={<Link to={`/inventory/movements?materialId=${encodeURIComponent(material.id)}`}>{t('inventory.stock.details.allMovements')}</Link>}
        >
          {recent.isError && recent.data === undefined ? (
            <ErrorState error={recent.error} onRetry={() => void recent.refetch()} />
          ) : (
            <MovementsTable rows={recent.data?.items ?? []} loading={recent.isFetching} showMaterial={false} />
          )}
        </Card>
      </Space>
    </InventoryPage>
  );
}
