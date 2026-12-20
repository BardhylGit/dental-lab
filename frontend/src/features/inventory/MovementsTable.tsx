import { Table, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { useCan } from '../auth/AuthProvider';
import { formatDate } from '../orders/orderDates';
import type { Movement } from './inventoryApi';
import { MovementTypeTag } from './InventoryShared';
import { formatQuantity } from './quantities';

const dateTime = new Intl.DateTimeFormat('sq-AL', { dateStyle: 'short', timeStyle: 'short' });

/**
 * Movements as recorded, read-only: no edit or delete action exists (the ledger is immutable; a
 * correction is a new movement). Quantities are the backend's signed values: stock leaving is negative.
 * The unit's decimals aren't part of a movement, so the quantity is shown exactly as returned.
 */
export function MovementsTable({
  rows,
  loading,
  paging,
  total,
  onPage,
  showMaterial = true,
}: {
  rows: readonly Movement[];
  loading: boolean;
  paging?: { page: number; pageSize: number };
  total?: number;
  onPage?: (page: number, pageSize: number) => void;
  showMaterial?: boolean;
}) {
  const { t } = useTranslation();
  const canOpenOrders = useCan()('Orders.View');

  return (
    <Table<Movement>
      rowKey="id"
      size="small"
      loading={loading}
      dataSource={[...rows]}
      locale={{ emptyText: t('inventory.movements.empty') }}
      scroll={{ x: true }}
      pagination={
        paging === undefined
          ? false
          : { current: paging.page, pageSize: paging.pageSize, total: total ?? 0, showSizeChanger: true, ...(onPage === undefined ? {} : { onChange: onPage }) }
      }
      columns={[
        { key: 'movementDate', title: t('inventory.movements.fields.movementDate'), render: (_, movement) => <span style={{ whiteSpace: 'nowrap' }}>{formatDate(movement.movementDate)}</span> },
        { key: 'type', title: t('inventory.movements.fields.type'), render: (_, movement) => <MovementTypeTag type={movement.type} /> },
        ...(showMaterial
          ? [
              {
                key: 'material',
                title: t('inventory.movements.fields.material'),
                render: (_: unknown, movement: Movement) => `${movement.material.code} · ${movement.material.name}`,
              },
            ]
          : []),
        { key: 'batch', title: t('inventory.movements.fields.batch'), render: (_, movement) => movement.batch?.lotNumber ?? '' },
        {
          key: 'quantity',
          title: t('inventory.movements.fields.quantity'),
          align: 'right',
          render: (_, movement) => (
            <Typography.Text strong type={movement.quantity < 0 ? 'danger' : 'success'} style={{ whiteSpace: 'nowrap' }}>
              {`${movement.quantity > 0 ? '+' : ''}${formatQuantity(movement.quantity, decimalsOf(movement.quantity))} ${movement.material.unit}`}
            </Typography.Text>
          ),
        },
        {
          key: 'order',
          title: t('inventory.movements.fields.order'),
          render: (_, movement) =>
            movement.order === null ? '' : canOpenOrders ? <Link to={`/orders/${movement.order.id}`}>{movement.order.number}</Link> : movement.order.number,
        },
        { key: 'reason', title: t('inventory.movements.fields.reason'), render: (_, movement) => movement.reason ?? '' },
        {
          key: 'createdAt',
          title: t('inventory.movements.fields.createdAt'),
          render: (_, movement) => <span style={{ whiteSpace: 'nowrap' }}>{dateTime.format(new Date(movement.createdAt))}</span>,
        },
      ]}
    />
  );
}

/** The decimals a returned quantity actually has (the backend already returns it at the unit's scale). */
export function decimalsOf(value: number): number {
  const text = String(Math.abs(value));
  const point = text.indexOf('.');
  return point < 0 ? 0 : Math.min(text.length - point - 1, 3);
}
