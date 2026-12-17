import type { Currency } from '../customers/customersApi';
import type { LineForm, PreviewState } from '../orders/OrderLinesEditor';
import { useQuotationPricePreviewQuery } from './quotationsApi';

/**
 * Current prices for the new lines' products in the quotation editor (lines with a stored snapshot are
 * never repriced and aren't asked for): the quotation preview endpoint, so no order permission is needed.
 */
export function useQuotationLinePreview(customerId: string | undefined, currency: Currency, lines: readonly LineForm[]): PreviewState {
  const productIds = lines.filter((line) => line.snapshot === null && line.productId !== '').map((line) => line.productId);
  const preview = useQuotationPricePreviewQuery(customerId, currency, productIds);
  return {
    byProduct: new Map((preview.data ?? []).map((item) => [item.productId, item])),
    loading: preview.isFetching,
    failed: preview.isError,
  };
}
