import { Card, Flex, Tabs, Tag, Typography } from 'antd';
import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Navigate, useLocation, useNavigate } from 'react-router';
import { NotFoundPage } from '../../shared/ui/States';
import { useCan } from '../auth/AuthProvider';
import type { Permission } from '../auth/permissions';
import { formatDate } from '../orders/orderDates';
import type { MovementType } from './inventoryApi';
import { isExpired } from './quantities';
import './translations';

interface Section {
  readonly key: 'stock' | 'movements' | 'materials' | 'suppliers';
  readonly path: string;
  /** The section's own permission (the route checks the same one). */
  readonly permission: Permission;
}

/**
 * The four inventory sections, each with its own permission: stock and movements need Inventory.View,
 * materials and suppliers need Materials.View. A user sees only the sections they may open.
 */
export const inventorySections: readonly Section[] = [
  { key: 'stock', path: '/inventory/stock', permission: 'Inventory.View' },
  { key: 'movements', path: '/inventory/movements', permission: 'Inventory.View' },
  { key: 'materials', path: '/inventory/materials', permission: 'Materials.View' },
  { key: 'suppliers', path: '/inventory/suppliers', permission: 'Materials.View' },
];

/** The inventory menu entry is shown with either permission. */
export const inventoryPermissions: readonly Permission[] = ['Inventory.View', 'Materials.View'];

/** `/inventory`: opens the first section the user may see (the route requires one of the two permissions). */
export function InventoryIndex() {
  const can = useCan();
  const first = inventorySections.find((section) => can(section.permission));
  return first === undefined ? <NotFoundPage /> : <Navigate to={first.path} replace />;
}

/** The page frame of an inventory section: title, the section tabs the user may open, optional actions. */
export function InventoryPage({ title, actions, help, children }: { title: string; actions?: ReactNode; help?: ReactNode; children: ReactNode }) {
  const { t } = useTranslation();
  const can = useCan();
  const location = useLocation();
  const navigate = useNavigate();
  const sections = inventorySections.filter((section) => can(section.permission));
  const active = sections.find((section) => location.pathname.startsWith(section.path));

  return (
    <Card>
      <Typography.Text type="secondary">{t('inventory.title')}</Typography.Text>
      <nav aria-label={t('inventory.sections.label')}>
        <Tabs
          activeKey={active?.key}
          onChange={(key) => {
            const target = sections.find((section) => section.key === key);
            if (target !== undefined) {
              void navigate(target.path);
            }
          }}
          items={sections.map((section) => ({ key: section.key, label: t(`inventory.sections.${section.key}`) }))}
        />
      </nav>
      <Flex justify="space-between" align="center" wrap gap={12} style={{ marginBottom: 8 }}>
        <Typography.Title level={2} style={{ margin: 0 }}>
          {title}
        </Typography.Title>
        {actions}
      </Flex>
      {help !== undefined && <Typography.Paragraph type="secondary">{help}</Typography.Paragraph>}
      {children}
    </Card>
  );
}

export function ActiveTag({ active }: { active: boolean }) {
  const { t } = useTranslation();
  return <Tag color={active ? 'green' : 'default'}>{t(active ? 'inventory.active' : 'inventory.inactive')}</Tag>;
}

const typeColors: Readonly<Record<MovementType, string>> = { StockIn: 'green', StockOut: 'blue', Adjustment: 'orange' };

export function MovementTypeTag({ type }: { type: MovementType }) {
  const { t } = useTranslation();
  return <Tag color={typeColors[type]}>{t(`inventory.type.${type}`)}</Tag>;
}

/** A batch's expiry date, marked when it has passed (an indicator only: expired batches are not blocked). */
export function ExpiryValue({ expiryDate, today }: { expiryDate: string | null; today: string }) {
  const { t } = useTranslation();
  if (expiryDate === null) {
    return <Typography.Text type="secondary">{t('inventory.batch.noExpiry')}</Typography.Text>;
  }

  return isExpired(expiryDate, today) ? (
    <Flex gap={4} wrap align="center">
      <span>{formatDate(expiryDate)}</span>
      <Tag color="red">{t('inventory.batch.expired')}</Tag>
    </Flex>
  ) : (
    <span>{formatDate(expiryDate)}</span>
  );
}

export function BelowMinimumTag() {
  const { t } = useTranslation();
  return <Tag color="orange">{t('inventory.stock.belowMinimum')}</Tag>;
}
