import type { TFunction } from 'i18next';
import type { UseFormSetError } from 'react-hook-form';
import { ApiError } from '../../shared/api/apiError';
import { normalizeFieldKey } from '../../shared/forms/serverErrors';
import { describeError } from '../../shared/ui/errorMessages';
import type { LineForm, LinesFormValues } from './OrderLinesEditor';

/** Order-specific wording: a stale version means the order itself changed. */
export function describeOrderError(error: unknown, t: TFunction): string {
  return isConflict(error) ? t('orders.errors.conflict') : describeError(error, t);
}

export function isConflict(error: unknown): boolean {
  return error instanceof ApiError && error.code === 'concurrency_conflict';
}

/** The order's status no longer allows the operation (it changed meanwhile): the page reloads the order. */
export function needsRefresh(error: unknown): boolean {
  return error instanceof ApiError && (error.code === 'order_not_editable' || error.code === 'order_transition_not_allowed');
}

/**
 * Whether the outcome of a request is unknown: no answer (network), an unreadable answer, or a server
 * error. A 4xx answer is a confirmed rejection: nothing was saved.
 */
export function isUncertain(error: unknown): boolean {
  if (!(error instanceof ApiError)) {
    return true;
  }

  return error.kind !== 'http' || error.status === undefined || error.status >= 500;
}

type LineField = keyof Pick<LineForm, 'productId' | 'quantity' | 'teeth' | 'arch' | 'shade' | 'manualPrice'>;

const lineFieldByApiName: Readonly<Record<string, LineField>> = {
  id: 'productId',
  productid: 'productId',
  quantity: 'quantity',
  teeth: 'teeth',
  arch: 'arch',
  shade: 'shade',
  unitprice: 'manualPrice',
};

/**
 * Puts indexed line errors (`items[2].quantity`) on the matching line and field with the form's own
 * Albanian messages. `indexOf` maps the request position to the form line (they are equal when every
 * line is sent in order). Returns true when at least one line error was shown.
 */
export function applyLineErrors(error: unknown, setError: UseFormSetError<LinesFormValues>, t: TFunction, indexOf: (position: number) => number = (position) => position): boolean {
  if (!(error instanceof ApiError) || error.code !== 'validation_failed') {
    return false;
  }

  const messages: Readonly<Record<LineField, string>> = {
    productId: t('orders.validation.product'),
    quantity: t('orders.validation.quantity'),
    teeth: t('orders.validation.teeth'),
    arch: t('orders.validation.arch'),
    shade: t('orders.validation.shade'),
    manualPrice: t('orders.validation.manualPrice'),
  };

  let marked = false;
  for (const key of Object.keys(error.errors)) {
    const normalized = normalizeFieldKey(key).toLowerCase();
    const match = /^items\[(\d+)\]\.(\w+)$/.exec(normalized);
    if (match === null) {
      if (normalized === 'items') {
        setError('root.lines', { type: 'server', message: t('orders.validation.lines') });
        marked = true;
      }

      continue;
    }

    const field = lineFieldByApiName[match[2]!];
    if (field !== undefined) {
      setError(`lines.${indexOf(Number(match[1]))}.${field}`, { type: 'server', message: messages[field] }, { shouldFocus: !marked });
      marked = true;
    }
  }

  return marked;
}
