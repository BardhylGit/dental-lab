import { Button, Card, Flex, Input, Select, Space, Table, Typography } from 'antd';
import type { TFunction } from 'i18next';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { ErrorState } from '../../shared/ui/States';
import { isPermission } from '../auth/permissions';
import sq from '../../i18n/sq.json';
import sqAudit from '../../i18n/sq.audit.json';
import {
  auditActions,
  auditEntityTypes,
  isAuditAction,
  isAuditEntityType,
  useAuditQuery,
  type AuditAction,
  type AuditEntityType,
  type AuditEntry,
  type AuditListParams,
} from './auditApi';

const defaultPageSize = 20;

type AuditField = keyof typeof sqAudit.audit.fields;
type AuditReason = keyof typeof sqAudit.audit.reasons;

const isField = (key: string): key is AuditField => Object.hasOwn(sqAudit.audit.fields, key);
const isReason = (value: unknown): value is AuditReason => typeof value === 'string' && Object.hasOwn(sqAudit.audit.reasons, value);
type OrderStatusLabel = keyof typeof sq.orders.status;
const isOrderStatus = (value: unknown): value is OrderStatusLabel => typeof value === 'string' && Object.hasOwn(sq.orders.status, value);

type QuotationStatusLabel = keyof typeof sq.quotations.status;
const isQuotationStatus = (value: unknown): value is QuotationStatusLabel => typeof value === 'string' && Object.hasOwn(sq.quotations.status, value);

const isInvoiceKind = (value: unknown): value is 'Direct' | 'Orders' => value === 'Direct' || value === 'Orders';

const isLabelOf =
  <T extends Record<string, string>>(labels: T) =>
  (value: unknown): value is keyof T & string =>
    typeof value === 'string' && Object.hasOwn(labels, value);
const isPaymentMethod = isLabelOf(sqAudit.audit.values.paymentMethod);
const isPaymentStatus = isLabelOf(sqAudit.audit.values.paymentStatus);
const isMovementType = isLabelOf(sqAudit.audit.values.movementType);

/**
 * The label of an `amount` field depends on the action: a payment's amount or a material's cost;
 * otherwise (catalog and customer prices) the shared "Çmimi".
 */
function amountLabel(key: string, action: string | undefined, t: TFunction): string | undefined {
  if (key !== 'amount' && key !== 'amountChanged') {
    return undefined;
  }

  if (action === 'payment.recorded') {
    return t('audit.amountLabels.payment');
  }

  return action === 'material.cost_updated' ? t('audit.amountLabels.cost') : undefined;
}

/**
 * A field's value; order, quotation, invoice and payment statuses (`status`, the invoice ones share the
 * quotation labels), invoice kinds (`kind`), payment methods (`method`) and movement types (`type`) are
 * shown with their Albanian labels (kept in the shared audit strings, so the audit page doesn't load the
 * modules' translation files).
 */
function formatFieldValue(key: string, value: unknown, t: TFunction): string {
  if (key === 'status' && isOrderStatus(value)) {
    return t(`orders.status.${value}`);
  }

  if (key === 'status' && isPaymentStatus(value)) {
    return t(`audit.values.paymentStatus.${value}`);
  }

  if (key === 'method' && isPaymentMethod(value)) {
    return t(`audit.values.paymentMethod.${value}`);
  }

  if (key === 'type' && isMovementType(value)) {
    return t(`audit.values.movementType.${value}`);
  }

  if (key === 'kind' && isInvoiceKind(value)) {
    return t(`invoices.kind.${value}`);
  }

  return key === 'status' && isQuotationStatus(value) ? t(`quotations.status.${value}`) : formatValue(value, t);
}

/** A browser-local calendar date (yyyy-mm-dd) as the UTC instant of its start; `nextDay` for an exclusive end. */
export function dayStart(date: string, nextDay = false): string | undefined {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(date)) {
    return undefined;
  }

  const [year, month, day] = date.split('-').map(Number) as [number, number, number];
  return new Date(year, month - 1, day + (nextDay ? 1 : 0)).toISOString();
}

function formatValue(value: unknown, t: TFunction): string {
  if (value === null || value === undefined || value === '') {
    return t('audit.emptyValue');
  }

  if (typeof value === 'boolean') {
    return t(value ? 'audit.yes' : 'audit.no');
  }

  if (isReason(value)) {
    return t(`audit.reasons.${value}`);
  }

  if (Array.isArray(value)) {
    return value.length === 0 ? t('audit.emptyValue') : value.map((item) => (typeof item === 'string' && isPermission(item) ? t(`permissions.${item}`) : formatValue(item, t))).join(', ');
  }

  if (typeof value === 'object') {
    const record = value as Record<string, unknown>;
    if ('name' in record && typeof record.name === 'string') {
      return record.name;
    }

    return JSON.stringify(value);
  }

  return typeof value === 'string' || typeof value === 'number' ? String(value) : '';
}

/** Readable lines for an entry's `changes` JSON: "Field: old → new", flags and lists. `action` refines some labels. */
export function describeChanges(changes: string | null, t: TFunction, action?: string): string[] {
  if (changes === null) {
    return [];
  }

  let parsed: unknown;
  try {
    parsed = JSON.parse(changes);
  } catch {
    return [];
  }

  if (typeof parsed !== 'object' || parsed === null) {
    return [];
  }

  return Object.entries(parsed as Record<string, unknown>).map(([key, value]) => {
    const label = amountLabel(key, action, t) ?? (isField(key) ? t(`audit.fields.${key}`) : key);
    if (key.endsWith('Changed') && value === true) {
      return `${label}: ${t('audit.changed')}`;
    }

    if (typeof value === 'object' && value !== null && 'from' in value && 'to' in value) {
      return `${label}: ${formatFieldValue(key, value.from, t)} → ${formatFieldValue(key, value.to, t)}`;
    }

    return `${label}: ${formatFieldValue(key, value, t)}`;
  });
}

const dateTime = new Intl.DateTimeFormat('sq-AL', { dateStyle: 'short', timeStyle: 'medium' });

/**
 * The audit trail (T09): newest first, filtered and paged by the server. Read-only; entries can't
 * be changed or deleted. Requires Audit.View.
 */
export function AuditPage() {
  const { t } = useTranslation();
  const [params, setParams] = useState<AuditListParams>({
    page: 1,
    pageSize: defaultPageSize,
    from: undefined,
    to: undefined,
    action: undefined,
    entityType: undefined,
  });
  const [fromDate, setFromDate] = useState('');
  const [toDate, setToDate] = useState('');
  const audit = useAuditQuery(params);

  const applyDates = () =>
    setParams((current) => ({
      ...current,
      page: 1,
      from: fromDate === '' ? undefined : dayStart(fromDate),
      to: toDate === '' ? undefined : dayStart(toDate, true),
    }));

  const clear = () => {
    setFromDate('');
    setToDate('');
    setParams({ page: 1, pageSize: params.pageSize, from: undefined, to: undefined, action: undefined, entityType: undefined });
  };

  return (
    <Card>
      <Typography.Title level={2} style={{ marginTop: 0, marginBottom: 4 }}>
        {t('audit.title')}
      </Typography.Title>
      <Typography.Paragraph type="secondary">{t('audit.description')}</Typography.Paragraph>
      <Flex wrap gap={12} align="end" style={{ marginBottom: 16 }}>
        <Space.Compact>
          <Input
            type="date"
            aria-label={`${t('audit.filters.period')} (${t('audit.filters.from')})`}
            value={fromDate}
            onChange={(event) => setFromDate(event.target.value)}
            style={{ width: 160 }}
          />
          <Input
            type="date"
            aria-label={`${t('audit.filters.period')} (${t('audit.filters.to')})`}
            value={toDate}
            onChange={(event) => setToDate(event.target.value)}
            style={{ width: 160 }}
          />
          <Button onClick={applyDates}>{t('audit.filters.apply')}</Button>
        </Space.Compact>
        <Select<AuditAction | 'all'>
          aria-label={t('audit.filters.action')}
          value={params.action ?? 'all'}
          style={{ width: 230 }}
          onChange={(value) => setParams((current) => ({ ...current, page: 1, action: value !== 'all' && isAuditAction(value) ? value : undefined }))}
          options={[{ value: 'all', label: t('audit.filters.all') }, ...auditActions.map((action) => ({ value: action, label: t(`audit.actions.${action}`) }))]}
        />
        <Select<AuditEntityType | 'all'>
          aria-label={t('audit.filters.entityType')}
          value={params.entityType ?? 'all'}
          style={{ width: 170 }}
          onChange={(value) =>
            setParams((current) => ({ ...current, page: 1, entityType: value !== 'all' && isAuditEntityType(value) ? value : undefined }))
          }
          options={[
            { value: 'all', label: t('audit.filters.all') },
            ...auditEntityTypes.map((type) => ({ value: type, label: t(`audit.entityTypes.${type}`) })),
          ]}
        />
        <Button onClick={clear}>{t('audit.filters.clear')}</Button>
      </Flex>
      {audit.isError && audit.data === undefined ? (
        <ErrorState error={audit.error} onRetry={() => void audit.refetch()} />
      ) : (
        <Table<AuditEntry>
          rowKey="id"
          size="small"
          loading={audit.isFetching}
          dataSource={audit.data?.items ?? []}
          locale={{ emptyText: t('audit.empty') }}
          scroll={{ x: true }}
          pagination={{
            current: params.page,
            pageSize: params.pageSize,
            total: audit.data?.totalCount ?? 0,
            showSizeChanger: true,
            onChange: (page, pageSize) => setParams((current) => ({ ...current, page: pageSize === current.pageSize ? page : 1, pageSize })),
          }}
          columns={[
            {
              key: 'occurredAt',
              title: t('audit.columns.occurredAt'),
              render: (_, entry) => <span style={{ whiteSpace: 'nowrap' }}>{dateTime.format(new Date(entry.occurredAt))}</span>,
            },
            {
              key: 'actor',
              title: t('audit.columns.actor'),
              render: (_, entry) =>
                entry.actorUserName ?? (entry.actorUserId === null ? t(entry.action.startsWith('auth.') ? 'audit.anonymous' : 'audit.system') : entry.actorUserId),
            },
            {
              key: 'action',
              title: t('audit.columns.action'),
              render: (_, entry) => (isAuditAction(entry.action) ? t(`audit.actions.${entry.action}`) : entry.action),
            },
            {
              key: 'entity',
              title: t('audit.columns.entity'),
              render: (_, entry) => (isAuditEntityType(entry.entityType) ? t(`audit.entityTypes.${entry.entityType}`) : entry.entityType),
            },
            {
              key: 'changes',
              title: t('audit.columns.changes'),
              render: (_, entry) => {
                const lines = describeChanges(entry.changes, t, entry.action);
                return lines.length === 0 ? (
                  t('audit.noChanges')
                ) : (
                  <Space direction="vertical" size={0}>
                    {lines.map((line) => (
                      <Typography.Text key={line} style={{ fontSize: 13 }}>
                        {line}
                      </Typography.Text>
                    ))}
                  </Space>
                );
              },
            },
            {
              key: 'correlationId',
              title: t('audit.columns.correlationId'),
              render: (_, entry) => (
                <Typography.Text type="secondary" copyable={entry.correlationId === null ? false : { text: entry.correlationId }} style={{ fontSize: 12 }}>
                  {entry.correlationId?.slice(0, 8) ?? '—'}
                </Typography.Text>
              ),
            },
          ]}
        />
      )}
    </Card>
  );
}
