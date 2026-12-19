import type { Currency } from '../customers/customersApi';
import type { LineForm, PreviewState } from '../orders/OrderLinesEditor';
import { useInvoicePricePreviewQuery } from './invoicesApi';

/**
 * Current prices for the new direct lines' products (lines with a stored snapshot are never repriced and
 * aren't asked for): the invoice preview endpoint, so no order or quotation permission is needed.
 */
export function useInvoiceLinePreview(customerId: string | undefined, currency: Currency, lines: readonly LineForm[]): PreviewState {
  const productIds = lines.filter((line) => line.snapshot === null && line.productId !== '').map((line) => line.productId);
  const preview = useInvoicePricePreviewQuery(customerId, currency, productIds);
  return {
    byProduct: new Map((preview.data ?? []).map((item) => [item.productId, item])),
    loading: preview.isFetching,
    failed: preview.isError,
  };
}
