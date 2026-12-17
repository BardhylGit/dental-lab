import type { Permission } from '../auth/permissions';
import type { Quotation, QuotationStatus } from './quotationsApi';

/**
 * The quotation lifecycle as the UI mirrors it (T20/T21, D011). It only decides which actions and
 * editors to offer; the backend's QuotationLifecycle is the authority and refuses anything else (409).
 */
type Can = (permission: Permission | readonly Permission[]) => boolean;

/** Only drafts are edited (details and lines). */
export function isEditable(status: QuotationStatus): boolean {
  return status === 'Draft';
}

export function canEditDetails(quotation: Quotation, can: Can): boolean {
  return isEditable(quotation.status) && can('Quotations.Manage');
}

/** Lines carry prices: also Prices.View, and Products.View to choose products. */
export function canEditLines(quotation: Quotation, can: Can): boolean {
  return canEditDetails(quotation, can) && can('Prices.View') && can('Products.View');
}

export function canIssue(quotation: Quotation, can: Can): boolean {
  return quotation.status === 'Draft' && can('Quotations.Issue') && can('Prices.View');
}

export function isConverted(quotation: { readonly convertedOrder?: unknown }): boolean {
  return quotation.convertedOrder !== undefined && quotation.convertedOrder !== null;
}

/** Drafts, and issued quotations that were not converted (a converted quotation is never cancelled). */
export function canCancel(quotation: Quotation, can: Can): boolean {
  const allowed = quotation.status === 'Draft' || (quotation.status === 'Issued' && !isConverted(quotation));
  return allowed && can('Quotations.Cancel');
}

/**
 * Issued direct quotations not converted yet (an elapsed ValidUntil or a pending PDF doesn't block it);
 * Orders.Create (it creates an order), Quotations.View and Prices.View.
 */
export function canConvert(quotation: Quotation, can: Can): boolean {
  return (
    quotation.status === 'Issued' &&
    quotation.sourceOrder === null &&
    !isConverted(quotation) &&
    can('Orders.Create') &&
    can('Quotations.View') &&
    can('Prices.View')
  );
}

/** The original PDF exists once issued (also after a later cancellation); it shows amounts (Prices.View). */
export function hasPdf(quotation: { readonly status: QuotationStatus; readonly number: string | null }): boolean {
  return quotation.number !== null && (quotation.status === 'Issued' || quotation.status === 'Cancelled');
}

/** Cancellation reasons: non-blank, at most 500 characters. */
export const maxReasonLength = 500;
