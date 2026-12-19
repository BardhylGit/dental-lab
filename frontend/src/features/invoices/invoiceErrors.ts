import type { TFunction } from 'i18next';
import { ApiError } from '../../shared/api/apiError';
import { describeError } from '../../shared/ui/errorMessages';

/** Invoice wording: a stale version means the invoice itself changed meanwhile. */
export function describeInvoiceError(error: unknown, t: TFunction): string {
  return isConflict(error) ? t('invoices.errors.conflict') : describeError(error, t);
}

export function isConflict(error: unknown): boolean {
  return error instanceof ApiError && error.code === 'concurrency_conflict';
}

/** The invoice's state no longer allows the operation (it changed meanwhile): the page reloads it. */
export function needsRefresh(error: unknown): boolean {
  return (
    error instanceof ApiError &&
    (error.code === 'invoice_not_editable' || error.code === 'invoice_transition_not_allowed' || error.code === 'invoice_kind_mismatch')
  );
}

/** 409 `invoice_has_active_payments` (T26): the payments must be reversed before the invoice is cancelled. */
export function hasActivePayments(error: unknown): boolean {
  return error instanceof ApiError && error.code === 'invoice_has_active_payments';
}

/**
 * 409 `invoice_billing_data_changed`: an order's billing data changed after it was copied into the draft.
 * The draft is never refreshed silently; the page offers the explicit "refresh the orders" recovery.
 */
export function isBillingDataChanged(error: unknown): boolean {
  return error instanceof ApiError && error.code === 'invoice_billing_data_changed';
}
