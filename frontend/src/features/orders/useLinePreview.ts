import type { Currency } from '../customers/customersApi';
import type { LineForm, PreviewState } from './OrderLinesEditor';
import { usePricePreviewQuery } from './ordersApi';

/**
 * Current prices for the new lines' products (lines with a stored snapshot are never repriced and
 * aren't asked for). One batch request per customer, currency and product set.
 */
export function useLinePreview(customerId: string | undefined, currency: Currency, lines: readonly LineForm[]): PreviewState {
  const productIds = lines.filter((line) => line.snapshot === null && line.productId !== '').map((line) => line.productId);
  const preview = usePricePreviewQuery(customerId, currency, productIds);
  return {
    byProduct: new Map((preview.data ?? []).map((item) => [item.productId, item])),
    loading: preview.isFetching,
    failed: preview.isError,
  };
}
