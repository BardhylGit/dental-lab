import type { Permission } from '../auth/permissions';
import { amountOf } from '../catalog/money';
import type { Currency } from '../customers/customersApi';
import type { LineForm } from '../orders/OrderLinesEditor';
import type { Invoice, InvoiceItem, InvoiceItemRequest, InvoiceStatus } from './invoicesApi';

/**
 * The invoice lifecycle as the UI mirrors it (T23/T24, D012/D013). It only decides which actions and
 * editors to offer; the backend's InvoiceLifecycle is the authority and refuses anything else (409).
 */
type Can = (permission: Permission | readonly Permission[]) => boolean;

/** Only drafts are edited. */
export function isEditable(status: InvoiceStatus): boolean {
  return status === 'Draft';
}

/** Notes (and on direct invoices dentist and patient reference): Invoices.Create. */
export function canEditDetails(invoice: Invoice, can: Can): boolean {
  return isEditable(invoice.status) && can('Invoices.Create');
}

/** Direct lines carry prices: also Prices.View, and Products.View to choose products. */
export function canEditLines(invoice: Invoice, can: Can): boolean {
  return canEditDetails(invoice, can) && invoice.kind === 'Direct' && can('Prices.View') && can('Products.View');
}

/** Copying the draft's orders again (the recovery after `invoice_billing_data_changed`). */
export function canRefreshOrders(invoice: Invoice, can: Can): boolean {
  return canEditDetails(invoice, can) && invoice.kind === 'Orders' && can('Prices.View') && can('Orders.View');
}

export function canIssue(invoice: Invoice, can: Can): boolean {
  return invoice.status === 'Draft' && can('Invoices.Create') && can('Prices.View');
}

/** Drafts and issued invoices (T24); a cancelled invoice stays cancelled. Prices.View isn't needed. */
export function canCancel(invoice: Invoice, can: Can): boolean {
  return (invoice.status === 'Draft' || invoice.status === 'Issued') && can('Invoices.Cancel');
}

/** Cancellation reasons: non-blank, at most 500 characters. */
export const maxReasonLength = 500;

/** A stored direct line in the shared line editor (it keeps its id and price snapshot; no teeth, arch or shade). */
export function lineFromInvoiceItem(item: InvoiceItem): LineForm {
  return {
    lineId: item.id,
    productId: item.productId,
    productLabel: `${item.productCode} · ${item.productName}`,
    quantity: String(item.quantity),
    quantityTouched: true,
    teeth: [],
    arch: '',
    shade: '',
    manualPrice: '',
    snapshot: item.prices ?? null,
  };
}

/** The request line: client totals, sources and snapshots are never sent; `unitPrice` only for a manual price. */
export function invoiceLineRequest(line: LineForm, currency: Currency): InvoiceItemRequest {
  return {
    ...(line.lineId === null ? {} : { id: line.lineId }),
    productId: line.productId,
    quantity: Number(line.quantity),
    unitPrice: line.manualPrice.trim().length === 0 ? null : amountOf(line.manualPrice, currency),
  };
}
