import { PlusOutlined } from '@ant-design/icons';
import { Button, Flex, Input, Select } from 'antd';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useSearchParams } from 'react-router';
import { ErrorState } from '../../shared/ui/States';
import { useCan } from '../auth/AuthProvider';
import { movementTypes, useMaterialStockQuery, useMovementsQuery, type MovementListParams, type MovementType, type StockLine } from './inventoryApi';
import { InventoryPage } from './InventoryShared';
import { MaterialPicker } from './MaterialPicker';
import { MovementsTable } from './MovementsTable';

const defaultPageSize = 20;
const datePattern = /^\d{4}-\d{2}-\d{2}$/u;

/**
 * `/inventory/movements` (Inventory.View): the ledger, newest first, filtered (material, type, movement
 * date) and paged by the server. Read-only: movements are never changed or deleted. `?materialId=`
 * starts filtered to a material (from its stock page).
 */
export function MovementsPage() {
  const { t } = useTranslation();
  const can = useCan();
  const [searchParams] = useSearchParams();
  const initialMaterialId = searchParams.get('materialId') ?? undefined;
  const [params, setParams] = useState<MovementListParams>({
    page: 1,
    pageSize: defaultPageSize,
    materialId: initialMaterialId,
    batchId: undefined,
    type: undefined,
    orderId: undefined,
    dateFrom: undefined,
    dateTo: undefined,
  });
  // `undefined` until the user picks or clears a material: the preselected one (once loaded) is shown.
  const [chosen, setChosen] = useState<StockLine | null | undefined>(undefined);
  const initialMaterial = useMaterialStockQuery(initialMaterialId);
  const material = chosen === undefined ? initialMaterial.data?.stock : (chosen ?? undefined);
  const setMaterial = (line: StockLine | undefined) => setChosen(line ?? null);
  const movements = useMovementsQuery(params);

  const setDate = (key: 'dateFrom' | 'dateTo', value: string) =>
    setParams((current) => ({ ...current, page: 1, [key]: datePattern.test(value) ? value : undefined }));

  return (
    <InventoryPage
      title={t('inventory.movements.title')}
      help={t('inventory.movements.help')}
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
      <Flex wrap gap={12} align="end" style={{ marginBottom: 16 }}>
        <MaterialPicker
          ariaLabel={t('inventory.movements.materialFilter')}
          placeholder={t('inventory.filters.allMaterials')}
          allowClear
          style={{ width: 300 }}
          value={material}
          onChange={(line) => {
            setMaterial(line);
            setParams((current) => ({ ...current, page: 1, materialId: line?.material.id }));
          }}
        />
        <Select<MovementType | 'all'>
          aria-label={t('inventory.movements.typeFilter')}
          value={params.type ?? 'all'}
          style={{ width: 180 }}
          onChange={(value) => setParams((current) => ({ ...current, page: 1, type: value === 'all' ? undefined : value }))}
          options={[{ value: 'all', label: t('inventory.filters.allTypes') }, ...movementTypes.map((type) => ({ value: type, label: t(`inventory.type.${type}`) }))]}
        />
        <Input type="date" aria-label={t('inventory.filters.from')} style={{ width: 170 }} value={params.dateFrom ?? ''} onChange={(event) => setDate('dateFrom', event.target.value)} />
        <Input type="date" aria-label={t('inventory.filters.to')} style={{ width: 170 }} value={params.dateTo ?? ''} onChange={(event) => setDate('dateTo', event.target.value)} />
        <Button
          onClick={() => {
            setMaterial(undefined);
            setParams({ page: 1, pageSize: params.pageSize, materialId: undefined, batchId: undefined, type: undefined, orderId: undefined, dateFrom: undefined, dateTo: undefined });
          }}
        >
          {t('inventory.filters.clear')}
        </Button>
      </Flex>
      {movements.isError && movements.data === undefined ? (
        <ErrorState error={movements.error} onRetry={() => void movements.refetch()} />
      ) : (
        <MovementsTable
          rows={movements.data?.items ?? []}
          loading={movements.isFetching}
          paging={params}
          total={movements.data?.totalCount ?? 0}
          onPage={(page, pageSize) => setParams((current) => ({ ...current, page: pageSize === current.pageSize ? page : 1, pageSize }))}
        />
      )}
    </InventoryPage>
  );
}
