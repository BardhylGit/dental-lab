import type { TFunction } from 'i18next';
import { ApiError } from '../../shared/api/apiError';
import { describeError } from '../../shared/ui/errorMessages';

/** Quotation wording: a stale version means the quotation itself changed meanwhile. */
export function describeQuotationError(error: unknown, t: TFunction): string {
  return isConflict(error) ? t('quotations.errors.conflict') : describeError(error, t);
}

export function isConflict(error: unknown): boolean {
  return error instanceof ApiError && error.code === 'concurrency_conflict';
}

/** The quotation's state no longer allows the operation (it changed meanwhile): the page reloads it. */
export function needsRefresh(error: unknown): boolean {
  return (
    error instanceof ApiError &&
    (error.code === 'quotation_not_editable' ||
      error.code === 'quotation_transition_not_allowed' ||
      error.code === 'quotation_already_converted' ||
      error.code === 'quotation_created_from_order')
  );
}

/** 503 `document_pdf_unavailable`: the PDF is still being prepared (not a failure of the quotation). */
export function isPdfPending(error: unknown): error is ApiError {
  return error instanceof ApiError && error.code === 'document_pdf_unavailable';
}
