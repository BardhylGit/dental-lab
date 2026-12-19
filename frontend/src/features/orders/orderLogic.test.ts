import i18n from 'i18next';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '../../shared/api/apiError';
import { describeError } from '../../shared/ui/errorMessages';
import type { Permission } from '../auth/permissions';
import { allowsEdits, allowsLineEdits, availableActions, isOpen } from './lifecycle';
import { businessToday, formatDate, isOverdue } from './orderDates';
import { applyLineErrors, describeOrderError, needsRefresh } from './orderErrors';
import { isConfirmedRejection } from './useIdempotentCreate';
import { lineRequest, newLine } from './OrderLinesEditor';
import { orderStatuses } from './ordersApi';
import { fromMinor, lineTotalMinor } from './previewMoney';

const t = i18n.t.bind(i18n);
const can = (...granted: Permission[]) => (permission: Permission) => granted.includes(permission);
const all = can('Orders.UpdateStatus', 'Orders.Cancel', 'Orders.Reopen');

describe('order lifecycle (UI mirror of T16)', () => {
  it('offers exactly the actions of each status', () => {
    expect(availableActions('Pending', all)).toEqual(['start', 'cancel']);
    expect(availableActions('InProgress', all)).toEqual(['ready', 'cancel']);
    expect(availableActions('Ready', all)).toEqual(['rework', 'deliver', 'cancel']);
    expect(availableActions('Delivered', all)).toEqual(['reopen']);
    expect(availableActions('Cancelled', all)).toEqual([]);
  });

  it('filters actions by the exact permissions', () => {
    expect(availableActions('Ready', can('Orders.UpdateStatus'))).toEqual(['rework', 'deliver']);
    expect(availableActions('Ready', can('Orders.Cancel'))).toEqual(['cancel']);
    expect(availableActions('Delivered', can('Orders.UpdateStatus', 'Orders.Cancel'))).toEqual([]);
    expect(availableActions('Delivered', can('Orders.Reopen'))).toEqual(['reopen']);
  });

  it('offers only Ready → Delivered for an order on an active issued invoice (T23/T25)', () => {
    expect(availableActions('Ready', all, true)).toEqual(['deliver']);
    expect(availableActions('Delivered', all, true)).toEqual([]);
    expect(availableActions('Ready', can('Orders.Cancel'), true)).toEqual([]);
  });

  it('allows line edits only before delivery and details and assignments in every status but Cancelled', () => {
    expect(orderStatuses.filter(allowsLineEdits)).toEqual(['Pending', 'InProgress', 'Ready']);
    expect(orderStatuses.filter(allowsEdits)).toEqual(['Pending', 'InProgress', 'Ready', 'Delivered']);
    expect(orderStatuses.filter(isOpen)).toEqual(['Pending', 'InProgress', 'Ready']);
  });
});

describe('business dates (Europe/Tirane)', () => {
  it('uses the Tirane calendar date whatever the browser time zone', () => {
    // 23:30 UTC on 31 Dec is already 1 Jan in Tirane (UTC+1 in winter).
    expect(businessToday(new Date('2026-12-31T23:30:00Z'))).toBe('2027-01-01');
    // 22:30 UTC on 30 Jun is 00:30 on 1 Jul in Tirane (UTC+2 in summer).
    expect(businessToday(new Date('2026-06-30T22:30:00Z'))).toBe('2026-07-01');
    expect(businessToday(new Date('2026-06-30T21:30:00Z'))).toBe('2026-06-30');
  });

  it('marks only open orders past their due date as overdue', () => {
    const today = '2026-12-12';
    expect(isOverdue({ dueDate: '2026-12-11', status: 'Pending' }, today)).toBe(true);
    expect(isOverdue({ dueDate: '2026-12-11', status: 'Ready' }, today)).toBe(true);
    expect(isOverdue({ dueDate: '2026-12-12', status: 'InProgress' }, today)).toBe(false);
    expect(isOverdue({ dueDate: null, status: 'Pending' }, today)).toBe(false);
    expect(isOverdue({ dueDate: '2026-12-01', status: 'Delivered' }, today)).toBe(false);
    expect(isOverdue({ dueDate: '2026-12-01', status: 'Cancelled' }, today)).toBe(false);
  });

  it('formats date-only values without time-zone conversion', () => {
    expect(formatDate('2026-03-01')).toBe('01.03.2026');
    expect(formatDate(null)).toBe('');
  });
});

describe('preview arithmetic (exact minor units)', () => {
  it('multiplies without floating-point error', () => {
    // 0.1 × 3 is 0.30000000000000004 in floating point.
    expect(fromMinor(lineTotalMinor(3, 0.1, 'EUR'), 'EUR')).toBe(0.3);
    expect(fromMinor(lineTotalMinor(3, 12.35, 'EUR') + lineTotalMinor(1, 0.05, 'EUR'), 'EUR')).toBe(37.1);
    expect(fromMinor(lineTotalMinor(7, 1500, 'ALL'), 'ALL')).toBe(10500);
    expect(fromMinor(lineTotalMinor(2, 0, 'ALL'), 'ALL')).toBe(0);
  });

  it('refuses totals that are not exactly representable', () => {
    expect(fromMinor(lineTotalMinor(1_000_000, 9_999_999_999_999, 'ALL'), 'ALL')).toBeUndefined();
  });
});

describe('line requests', () => {
  it('sends the line id, the product and a manual price only when one was typed; never totals or sources', () => {
    const line = { ...newLine(), lineId: 'line-1', productId: 'p-1', quantity: '2', teeth: [11, 21], arch: 'Upper' as const, shade: ' A2 ' };
    expect(lineRequest(line, 'EUR')).toEqual({ id: 'line-1', productId: 'p-1', quantity: 2, teeth: [11, 21], arch: 'Upper', shade: 'A2', unitPrice: null });
    expect(lineRequest({ ...line, lineId: null, manualPrice: '0' }, 'ALL')).toEqual({ productId: 'p-1', quantity: 2, teeth: [11, 21], arch: 'Upper', shade: 'A2', unitPrice: 0 });
    expect(lineRequest({ ...line, manualPrice: '12,50' }, 'EUR').unitPrice).toBe(12.5);
  });
});

describe('order errors', () => {
  const http = (status: number, code: string, errors: Record<string, string[]> = {}) => new ApiError({ kind: 'http', status, code, errors });

  it('tells a confirmed rejection from an uncertain outcome', () => {
    // Ambiguous: no answer, an unreadable answer, a server error...
    expect(isConfirmedRejection(ApiError.network(new TypeError('offline')))).toBe(false);
    expect(isConfirmedRejection(http(500, 'internal_error'))).toBe(false);
    expect(isConfirmedRejection(http(503, 'service_unavailable'))).toBe(false);
    expect(isConfirmedRejection(new ApiError({ kind: 'invalid-response', code: 'invalid_response', status: 200 }))).toBe(false);
    // ...or an answer given before the backend looked at the key (session, permission, antiforgery, throttling).
    expect(isConfirmedRejection(http(401, 'unauthorized'))).toBe(false);
    expect(isConfirmedRejection(http(403, 'forbidden'))).toBe(false);
    expect(isConfirmedRejection(http(403, 'password_change_required'))).toBe(false);
    expect(isConfirmedRejection(http(400, 'antiforgery_validation_failed'))).toBe(false);
    expect(isConfirmedRejection(http(429, 'too_many_requests'))).toBe(false);
    // Every 403 after an ambiguous send is treated as inconclusive (conservative).
    expect(isConfirmedRejection(http(403, 'price_override_forbidden'))).toBe(false);
    // Confirmed: the creation logic itself refused the request (after checking the key).
    expect(isConfirmedRejection(http(400, 'validation_failed'))).toBe(true);
    expect(isConfirmedRejection(http(409, 'idempotency_key_reused'))).toBe(true);
    expect(isConfirmedRejection(http(409, 'customer_inactive'))).toBe(true);
    // On an attempt's first send, any 4xx answer proves that nothing was created.
    expect(isConfirmedRejection(http(403, 'forbidden'), false)).toBe(true);
    expect(isConfirmedRejection(http(403, 'price_override_forbidden'), false)).toBe(true);
    expect(isConfirmedRejection(http(401, 'unauthorized'), false)).toBe(true);
    expect(isConfirmedRejection(http(500, 'internal_error'), false)).toBe(false);
    expect(isConfirmedRejection(ApiError.network(new TypeError('offline')), false)).toBe(false);
  });

  it('translates every order code without showing server text', () => {
    expect(describeError(http(409, 'assignee_inactive'), t)).toBe(i18n.t('errors.assigneeInactive'));
    expect(describeError(http(409, 'idempotency_key_reused'), t)).toBe(i18n.t('errors.idempotencyKeyReused'));
    expect(describeError(http(409, 'order_transition_not_allowed'), t)).toBe(i18n.t('errors.orderTransitionNotAllowed'));
    expect(describeError(http(409, 'order_not_editable'), t)).toBe(i18n.t('errors.orderNotEditable'));
    expect(describeError(http(409, 'price_missing'), t)).toBe(i18n.t('errors.priceMissing'));
    expect(describeError(http(403, 'price_override_forbidden'), t)).toBe(i18n.t('errors.priceOverrideForbidden'));
    expect(describeOrderError(http(409, 'concurrency_conflict'), t)).toBe(i18n.t('orders.errors.conflict'));
    expect(needsRefresh(http(409, 'order_not_editable'))).toBe(true);
    expect(needsRefresh(http(409, 'order_transition_not_allowed'))).toBe(true);
    expect(needsRefresh(http(409, 'concurrency_conflict'))).toBe(false);
  });

  it('puts indexed line errors on the matching line and field', () => {
    const setError = vi.fn();
    const marked = applyLineErrors(
      http(400, 'validation_failed', { 'items[1].quantity': ['x'], 'Items[0].UnitPrice': ['x'], 'items[2].productId': ['x'], items: ['x'], customerId: ['x'] }),
      setError,
      t,
    );
    expect(marked).toBe(true);
    expect(setError).toHaveBeenCalledWith('lines.1.quantity', { type: 'server', message: i18n.t('orders.validation.quantity') }, { shouldFocus: true });
    expect(setError).toHaveBeenCalledWith('lines.0.manualPrice', { type: 'server', message: i18n.t('orders.validation.manualPrice') }, { shouldFocus: false });
    expect(setError).toHaveBeenCalledWith('lines.2.productId', expect.objectContaining({ message: i18n.t('orders.validation.product') }), { shouldFocus: false });
    expect(setError).toHaveBeenCalledWith('root.lines', { type: 'server', message: i18n.t('orders.validation.lines') });
    expect(setError).toHaveBeenCalledTimes(4);
    expect(applyLineErrors(http(409, 'price_missing'), vi.fn(), t)).toBe(false);
  });
});
