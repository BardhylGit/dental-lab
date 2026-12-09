import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useApiClient } from '../../shared/api/ApiClientProvider';
import { useCan } from '../auth/AuthProvider';
import type { Currency } from '../customers/customersApi';
import type { PagedResult } from '../identity/identityApi';

/**
 * Contracts of the T12 catalog and T13 customer-price APIs (hand-written, like the rest of the
 * client). The backend validates everything and decides what the caller may see: `prices` is
 * omitted entirely without Prices.View, which is different from a price that is missing (null).
 */
export interface CategoryReference {
  readonly id: string;
  readonly name: string;
}

export interface ProductCategory {
  readonly id: string;
  readonly name: string;
  readonly productCount: number;
  readonly version: number;
}

/** Standard prices: null means "no price in this currency" (never zero). */
export interface StandardPrices {
  readonly all: number | null;
  readonly eur: number | null;
}

export interface Product {
  readonly id: string;
  readonly code: string;
  readonly name: string;
  readonly unit: string;
  readonly category: CategoryReference | null;
  readonly isActive: boolean;
  /** Absent without Prices.View. */
  readonly prices?: StandardPrices;
  readonly version: number;
}

export interface ProductListParams {
  readonly page: number;
  readonly pageSize: number;
  readonly search: string;
  readonly categoryId: string | undefined;
  readonly isActive: boolean | undefined;
}

export interface SaveProductRequest {
  readonly code: string;
  readonly name: string;
  readonly unit: string;
  readonly categoryId: string | null;
}

export interface UpdateProductRequest extends SaveProductRequest {
  readonly isActive: boolean;
  readonly version: number;
}

export interface UpdateStandardPricesRequest {
  readonly all: number | null;
  readonly eur: number | null;
  readonly version: number;
}

export interface CustomerPriceAmounts {
  readonly amount: number;
  /** The product's standard price in the same currency, for comparison; null when it has none. */
  readonly standardAmount: number | null;
}

export interface CustomerPrice {
  readonly id: string;
  readonly customerId: string;
  readonly productId: string;
  readonly productCode: string;
  readonly productName: string;
  readonly productIsActive: boolean;
  readonly currency: Currency;
  /** Absent without Prices.View. */
  readonly prices?: CustomerPriceAmounts;
  readonly version: number;
}

export interface CustomerPriceListParams {
  readonly page: number;
  readonly pageSize: number;
  readonly search: string;
  readonly currency: Currency | undefined;
}

export interface CreateCustomerPriceRequest {
  readonly productId: string;
  readonly currency: Currency;
  readonly amount: number;
}

export interface UpdateCustomerPriceRequest {
  readonly amount: number;
  readonly version: number;
}

const catalogKey = ['catalog'] as const;
const categoriesKey = [...catalogKey, 'categories'] as const;
const productsKey = [...catalogKey, 'products'] as const;
const productListKey = [...productsKey, 'list'] as const;
const customerPricesKey = (customerId: string) => [...catalogKey, 'customer-prices', customerId] as const;

/**
 * Whether the signed-in user may see prices. It is part of every price-bearing query key, so data
 * fetched while the user could see prices is never shown after Prices.View is revoked (the next
 * `me` refresh changes the key); such queries are also dropped as soon as nothing shows them.
 */
function usePricesVisible(): boolean {
  return useCan()('Prices.View');
}

const productPath = (id: string) => `/api/products/${encodeURIComponent(id)}`;
const categoryPath = (id: string) => `/api/product-categories/${encodeURIComponent(id)}`;
const customerPricesPath = (customerId: string) => `/api/customers/${encodeURIComponent(customerId)}/prices`;

export function productListPath(params: ProductListParams): string {
  const query = new URLSearchParams({ page: String(params.page), pageSize: String(params.pageSize) });
  if (params.search.trim().length > 0) {
    query.set('search', params.search.trim());
  }

  if (params.categoryId !== undefined) {
    query.set('categoryId', params.categoryId);
  }

  if (params.isActive !== undefined) {
    query.set('isActive', String(params.isActive));
  }

  return `/api/products?${query.toString()}`;
}

export function customerPriceListPath(customerId: string, params: CustomerPriceListParams): string {
  const query = new URLSearchParams({ page: String(params.page), pageSize: String(params.pageSize) });
  if (params.search.trim().length > 0) {
    query.set('search', params.search.trim());
  }

  if (params.currency !== undefined) {
    query.set('currency', params.currency);
  }

  return `${customerPricesPath(customerId)}?${query.toString()}`;
}

// ---- Categories -------------------------------------------------------------------------------

export function useCategoriesQuery(enabled = true) {
  const api = useApiClient();
  return useQuery({
    queryKey: categoriesKey,
    queryFn: ({ signal }) => api.get<ProductCategory[]>('/api/product-categories', { signal }),
    enabled,
  });
}

/** Creates (no id) or renames a category. */
export function useSaveCategoryMutation() {
  const api = useApiClient();
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ id, name, version }: { id: string | undefined; name: string; version?: number }) =>
      id === undefined ? api.post<ProductCategory>('/api/product-categories', { name }) : api.put<ProductCategory>(categoryPath(id), { name, version }),
    // Product rows show category names.
    onSuccess: () => queryClient.invalidateQueries({ queryKey: catalogKey }),
  });
}

export function useDeleteCategoryMutation() {
  const api = useApiClient();
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (id: string) => api.delete<undefined>(categoryPath(id)),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: categoriesKey }),
  });
}

// ---- Products ---------------------------------------------------------------------------------

export function useProductsQuery(params: ProductListParams, enabled = true) {
  const api = useApiClient();
  const pricesVisible = usePricesVisible();
  return useQuery({
    queryKey: [...productListKey, { pricesVisible }, params],
    queryFn: ({ signal }) => api.get<PagedResult<Product>>(productListPath(params), { signal }),
    placeholderData: keepPreviousData,
    enabled,
    gcTime: 0,
  });
}

const productDetailKey = (id: string | undefined, pricesVisible: boolean) => [...productsKey, 'detail', id, { pricesVisible }] as const;

export function useProductQuery(id: string | undefined) {
  const api = useApiClient();
  const pricesVisible = usePricesVisible();
  return useQuery({
    queryKey: productDetailKey(id, pricesVisible),
    queryFn: ({ signal }) => api.get<Product>(productPath(id ?? ''), { signal }),
    enabled: id !== undefined,
    // Always edit the latest version (optimistic concurrency).
    staleTime: 0,
    gcTime: 0,
  });
}

export function useCreateProductMutation() {
  const api = useApiClient();
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (request: SaveProductRequest) => api.post<Product>('/api/products', request),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: catalogKey }),
  });
}

/**
 * Saves the response (with the new version) as the product, then refreshes lists and category
 * counts in the background (the save itself is finished; the form isn't kept waiting for them).
 */
function useProductSaved(id: string) {
  const queryClient = useQueryClient();
  const pricesVisible = usePricesVisible();
  return (saved: Product) => {
    queryClient.setQueryData(productDetailKey(id, pricesVisible), saved);
    void queryClient.invalidateQueries({ queryKey: productListKey });
    void queryClient.invalidateQueries({ queryKey: categoriesKey });
    void queryClient.invalidateQueries({ queryKey: [...catalogKey, 'customer-prices'] });
  };
}

export function useUpdateProductMutation(id: string) {
  const api = useApiClient();
  const saved = useProductSaved(id);
  return useMutation({
    mutationFn: (request: UpdateProductRequest) => api.put<Product>(productPath(id), request),
    onSuccess: saved,
  });
}

/** Standard prices: a separate operation (Prices.Manage) from the product data (Products.Manage). */
export function useUpdateStandardPricesMutation(id: string) {
  const api = useApiClient();
  const saved = useProductSaved(id);
  return useMutation({
    mutationFn: (request: UpdateStandardPricesRequest) => api.put<Product>(`${productPath(id)}/prices`, request),
    onSuccess: saved,
  });
}

export function useDeleteProductMutation() {
  const api = useApiClient();
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (id: string) => api.delete<undefined>(productPath(id)),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: catalogKey }),
  });
}

// ---- Customer prices (T13) --------------------------------------------------------------------

/** Needs Customers.View and Prices.View; callers render it only then. */
export function useCustomerPricesQuery(customerId: string, params: CustomerPriceListParams) {
  const api = useApiClient();
  return useQuery({
    queryKey: [...customerPricesKey(customerId), 'list', params],
    queryFn: ({ signal }) => api.get<PagedResult<CustomerPrice>>(customerPriceListPath(customerId, params), { signal }),
    placeholderData: keepPreviousData,
    gcTime: 0,
  });
}

export function useCustomerPriceQuery(customerId: string, id: string | undefined) {
  const api = useApiClient();
  return useQuery({
    queryKey: [...customerPricesKey(customerId), 'detail', id],
    queryFn: ({ signal }) => api.get<CustomerPrice>(`${customerPricesPath(customerId)}/${encodeURIComponent(id ?? '')}`, { signal }),
    enabled: id !== undefined,
    staleTime: 0,
    gcTime: 0,
  });
}

/** Creates (no id) or changes a customer price (Prices.ManageCustomerPrices). */
export function useSaveCustomerPriceMutation(customerId: string) {
  const api = useApiClient();
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ id, request }: { id: string | undefined; request: CreateCustomerPriceRequest | UpdateCustomerPriceRequest }) =>
      id === undefined
        ? api.post<CustomerPrice>(customerPricesPath(customerId), request)
        : api.put<CustomerPrice>(`${customerPricesPath(customerId)}/${encodeURIComponent(id)}`, request),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: customerPricesKey(customerId) }),
  });
}

export function useDeleteCustomerPriceMutation(customerId: string) {
  const api = useApiClient();
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (id: string) => api.delete<undefined>(`${customerPricesPath(customerId)}/${encodeURIComponent(id)}`),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: customerPricesKey(customerId) }),
  });
}
