import type { TFunction } from 'i18next';
import { ApiError } from '../../shared/api/apiError';
import { describeError } from '../../shared/ui/errorMessages';
import './translations';

const paymentMessages = {
  payment_exceeds_outstanding: 'payments.errors.exceedsOutstanding',
  payment_invoice_not_payable: 'payments.errors.invoiceNotPayable',
  payment_invoices_mismatch: 'payments.errors.invoicesMismatch',
  payment_transition_not_allowed: 'payments.errors.transitionNotAllowed',
  concurrency_conflict: 'payments.errors.conflict',
} as const;

/** Payment wording for the T26 error codes; everything else uses the shared messages. Never the server's text. */
export function describePaymentError(error: unknown, t: TFunction): string {
  if (error instanceof ApiError && error.kind === 'http' && Object.hasOwn(paymentMessages, error.code)) {
    return t(paymentMessages[error.code as keyof typeof paymentMessages]);
  }

  return describeError(error, t);
}

/**
 * A 409 that says what is owed changed meanwhile (a concurrent payment, reversal or cancellation):
 * the outstanding amounts were fetched again and the operator reviews the allocations.
 */
export function isOutstandingChanged(error: unknown): boolean {
  return error instanceof ApiError && (error.code === 'payment_exceeds_outstanding' || error.code === 'payment_invoice_not_payable');
}
