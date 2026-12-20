import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useApiClient } from '../../shared/api/ApiClientProvider';
import type { PagedResult } from '../identity/identityApi';
import './translations';

/** Contracts of the T09 audit API (read-only; there are no write endpoints). */
export const auditActions = [
  'auth.login_succeeded',
  'auth.login_failed',
  'auth.logout',
  'auth.password_changed',
  'user.created',
  'user.updated',
  'user.password_reset',
  'role.created',
  'role.updated',
  'role.deleted',
  'settings.updated',
  'settings.logo_changed',
  'settings.logo_removed',
  'customer.created',
  'customer.updated',
  'customer.deleted',
  'dentist.created',
  'dentist.updated',
  'dentist.deleted',
  'product_category.created',
  'product_category.updated',
  'product_category.deleted',
  'product.created',
  'product.updated',
  'product.deleted',
  'product.prices_updated',
  'customer_price.created',
  'customer_price.updated',
  'customer_price.deleted',
  'order.created',
  'order.updated',
  'order.items_updated',
  'order.assignments_updated',
  'order.status_changed',
  'order.cancelled',
  'order.reopened',
  'order_attachment.added',
  'order_attachment.removed',
  'quotation.created',
  'quotation.updated',
  'quotation.items_updated',
  'quotation.issued',
  'quotation.cancelled',
  'quotation.converted',
  'invoice.created',
  'invoice.updated',
  'invoice.items_updated',
  'invoice.orders_updated',
  'invoice.issued',
  'invoice.cancelled',
  'payment.recorded',
  'payment.reversed',
  'material_category.created',
  'material_category.updated',
  'material_category.deleted',
  'supplier.created',
  'supplier.updated',
  'supplier.deleted',
  'material.created',
  'material.updated',
  'material.deleted',
  'material.cost_updated',
  'material_batch.created',
  'material_batch.updated',
  'material_batch.deleted',
  'inventory_movement.recorded',
] as const;

export type AuditAction = (typeof auditActions)[number];

export const auditEntityTypes = [
  'user',
  'role',
  'settings',
  'customer',
  'dentist',
  'product_category',
  'product',
  'customer_price',
  'order',
  'order_attachment',
  'quotation',
  'invoice',
  'payment',
  'material_category',
  'supplier',
  'material',
  'material_batch',
  'inventory_movement',
] as const;

export type AuditEntityType = (typeof auditEntityTypes)[number];

export interface AuditEntry {
  readonly id: number;
  readonly occurredAt: string;
  readonly actorUserId: string | null;
  readonly actorUserName: string | null;
  readonly action: string;
  readonly entityType: string;
  readonly entityId: string | null;
  readonly correlationId: string | null;
  /** A JSON object with the necessary values only (never secrets). */
  readonly changes: string | null;
}

export interface AuditListParams {
  readonly page: number;
  readonly pageSize: number;
  /** Inclusive lower bound, ISO 8601. */
  readonly from: string | undefined;
  /** Exclusive upper bound, ISO 8601. */
  readonly to: string | undefined;
  readonly action: AuditAction | undefined;
  readonly entityType: AuditEntityType | undefined;
}

export function isAuditAction(value: string): value is AuditAction {
  return (auditActions as readonly string[]).includes(value);
}

export function isAuditEntityType(value: string): value is AuditEntityType {
  return (auditEntityTypes as readonly string[]).includes(value);
}

export function auditListPath(params: AuditListParams): string {
  const query = new URLSearchParams({ page: String(params.page), pageSize: String(params.pageSize) });
  for (const [key, value] of [
    ['from', params.from],
    ['to', params.to],
    ['action', params.action],
    ['entityType', params.entityType],
  ] as const) {
    if (value !== undefined) {
      query.set(key, value);
    }
  }

  return `/api/audit?${query.toString()}`;
}

export function useAuditQuery(params: AuditListParams) {
  const api = useApiClient();
  return useQuery({
    queryKey: ['audit', 'list', params],
    queryFn: ({ signal }) => api.get<PagedResult<AuditEntry>>(auditListPath(params), { signal }),
    placeholderData: keepPreviousData,
  });
}
