import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useCallback } from 'react';
import { useApiClient } from '../../shared/api/ApiClientProvider';
import { useCan } from '../auth/AuthProvider';
import type { Currency } from '../customers/customersApi';
import type { PagedResult } from '../identity/identityApi';
import { idempotencyKeyHeader, type Order, type OrderItem, type OrderItemRequest, type PartyReference, type PricePreviewItem } from '../orders/ordersApi';

/**
 * Contracts of the T20/T21 quotation API (hand-written, like the rest of the client). The backend
 * validates, prices, numbers and totals everything; amounts (`items[].prices`, `total`) are omitted
 * entirely without Prices.View, which differs from a missing price (null). Quotation lines have the
 * same shape as order lines, so the order line editor is reused.
 */
export const quotationStatuses = ['Draft', 'Issued', 'Cancelled'] as const;

export type QuotationStatus = (typeof quotationStatuses)[number];

/** An order linked to a quotation: its source order or the order it was converted into. */
export interface QuotationOrderReference {
  readonly id: string;
  readonly number: string;
}

export type QuotationItem = OrderItem;

export interface Quotation {
  readonly id: string;
  /** Null for drafts (drafts consume no number). */
  readonly number: string | null;
  readonly status: QuotationStatus;
  readonly customer: PartyReference;
  readonly dentist: PartyReference | null;
  readonly patientReference: string | null;
  readonly sourceOrder: QuotationOrderReference | null;
  readonly currency: Currency;
  readonly issueDate: string | null;
  readonly validUntil: string | null;
  readonly notes: string | null;
  readonly items: readonly QuotationItem[];
  /** Absent without Prices.View. */
  readonly total?: number;
  readonly createdAt: string;
  readonly updatedAt: string;
  readonly issuedAt: string | null;
  readonly version: number;
  readonly convertedOrder?: QuotationOrderReference | null;
}

export interface QuotationSummary {
  readonly id: string;
  readonly number: string | null;
  readonly status: QuotationStatus;
  readonly customer: PartyReference;
  readonly dentist: PartyReference | null;
  readonly patientReference: string | null;
  readonly sourceOrder: QuotationOrderReference | null;
  readonly currency: Currency;
  readonly issueDate: string | null;
  readonly validUntil: string | null;
  readonly itemCount: number;
  /** Absent without Prices.View. */
  readonly total?: number;
  readonly createdAt: string;
  readonly convertedOrder?: QuotationOrderReference | null;
}

export interface QuotationListParams {
  readonly page: number;
  readonly pageSize: number;
  readonly search: string;
  readonly customerId: string | undefined;
  readonly status: QuotationStatus | undefined;
  readonly currency: Currency | undefined;
  /** Inclusive issue-date bounds (yyyy-mm-dd); drafts have no issue date and are left out when set. */
  readonly issueDateFrom: string | undefined;
  readonly issueDateTo: string | undefined;
}

export interface CreateQuotationRequest {
  readonly customerId: string;
  readonly dentistId: string | null;
  readonly currency: Currency;
  readonly patientReference: string | null;
  readonly validUntil: string | null;
  readonly notes: string | null;
  readonly items: readonly OrderItemRequest[];
}

export interface CreateQuotationFromOrderRequest {
  readonly orderId: string;
  readonly validUntil: string | null;
  readonly notes: string | null;
}

export interface UpdateQuotationRequest {
  readonly dentistId: string | null;
  readonly patientReference: string | null;
  readonly validUntil: string | null;
  readonly notes: string | null;
  readonly version: number;
}

/** A keyed request (issue, convert): the client's Idempotency-Key and the version reviewed. */
export interface KeyedRequest {
  readonly key: string;
  readonly version: number;
}

const quotationsKey = ['quotations'] as const;
const listKey = [...quotationsKey, 'list'] as const;
const detailKey = (id: string | undefined, pricesVisible: boolean) => [...quotationsKey, 'detail', id, { pricesVisible }] as const;

const quotationPath = (id: string) => `/api/quotations/${encodeURIComponent(id)}`;

/** Whether amounts are visible: part of every price-bearing query key. */
function usePricesVisible(): boolean {
  return useCan()('Prices.View');
}

export function quotationListPath(params: QuotationListParams): string {
  const query = new URLSearchParams({ page: String(params.page), pageSize: String(params.pageSize) });
  if (params.search.trim().length > 0) {
    query.set('search', params.search.trim());
  }

  for (const [key, value] of [
    ['customerId', params.customerId],
    ['status', params.status],
    ['currency', params.currency],
    ['issueDateFrom', params.issueDateFrom],
    ['issueDateTo', params.issueDateTo],
  ] as const) {
    if (value !== undefined) {
      query.set(key, value);
    }
  }

  return `/api/quotations?${query.toString()}`;
}

export function useQuotationsQuery(params: QuotationListParams) {
  const api = useApiClient();
  const pricesVisible = usePricesVisible();
  return useQuery({
    queryKey: [...listKey, { pricesVisible }, params],
    queryFn: ({ signal }) => api.get<PagedResult<QuotationSummary>>(quotationListPath(params), { signal }),
    placeholderData: keepPreviousData,
    gcTime: 0,
  });
}

export function useQuotationQuery(id: string | undefined) {
  const api = useApiClient();
  const pricesVisible = usePricesVisible();
  return useQuery({
    queryKey: detailKey(id, pricesVisible),
    queryFn: ({ signal }) => api.get<Quotation>(quotationPath(id ?? ''), { signal }),
    enabled: id !== undefined,
    staleTime: 0,
    gcTime: 0,
  });
}

/**
 * Creates a direct draft. Not idempotent (the backend takes no key for drafts, which consume no
 * number): never retried automatically; an uncertain outcome is explained by the page.
 */
export function useCreateQuotationMutation() {
  const api = useApiClient();
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (request: CreateQuotationRequest) => api.post<Quotation>('/api/quotations', request),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: listKey }),
  });
}

/** Creates a draft from an order (its lines and price snapshots are copied). Not idempotent either. */
export function useCreateQuotationFromOrderMutation() {
  const api = useApiClient();
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (request: CreateQuotationFromOrderRequest) => api.post<Quotation>('/api/quotations/from-order', request),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: listKey }),
  });
}

/** Stores the saved quotation (with its new version) and refreshes the lists. */
function useQuotationSaved(id: string) {
  const queryClient = useQueryClient();
  const pricesVisible = usePricesVisible();
  return (saved: Quotation) => {
    queryClient.setQueryData(detailKey(id, pricesVisible), saved);
    void queryClient.invalidateQueries({ queryKey: listKey });
  };
}

/** Draft details (dentist, patient reference, validity, notes): Quotations.Manage. */
export function useUpdateQuotationMutation(id: string) {
  const api = useApiClient();
  const saved = useQuotationSaved(id);
  return useMutation({ mutationFn: (request: UpdateQuotationRequest) => api.put<Quotation>(quotationPath(id), request), onSuccess: saved });
}

/** The complete line list of a draft: Quotations.Manage and Prices.View; existing lines keep their snapshots. */
export function useReplaceQuotationItemsMutation(id: string) {
  const api = useApiClient();
  const saved = useQuotationSaved(id);
  return useMutation({
    mutationFn: (request: { items: readonly OrderItemRequest[]; version: number }) => api.put<Quotation>(`${quotationPath(id)}/items`, request),
    onSuccess: saved,
  });
}

/** Issues a draft with the caller's Idempotency-Key (Quotations.Issue and Prices.View). */
export function useIssueQuotationMutation(id: string) {
  const api = useApiClient();
  const saved = useQuotationSaved(id);
  return useMutation({
    mutationFn: ({ key, version }: KeyedRequest) => api.post<Quotation>(`${quotationPath(id)}/issue`, { version }, { headers: { [idempotencyKeyHeader]: key } }),
    onSuccess: saved,
  });
}

/** Cancels a draft or an issued, unconverted quotation with a reason (Quotations.Cancel). */
export function useCancelQuotationMutation(id: string) {
  const api = useApiClient();
  const saved = useQuotationSaved(id);
  return useMutation({
    mutationFn: (request: { reason: string; version: number }) => api.post<Quotation>(`${quotationPath(id)}/cancel`, request),
    onSuccess: saved,
  });
}

/**
 * Converts an issued direct quotation into an order with the caller's Idempotency-Key (Orders.Create,
 * Quotations.View and Prices.View). Answers with the new order; the quotation is then reloaded.
 */
export function useConvertQuotationMutation(id: string) {
  const api = useApiClient();
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ key, version }: KeyedRequest) =>
      api.post<Order>(`${quotationPath(id)}/convert-to-order`, { version }, { headers: { [idempotencyKeyHeader]: key } }),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: quotationsKey });
      void queryClient.invalidateQueries({ queryKey: ['orders', 'list'] });
    },
  });
}

/**
 * Prices new lines of these products would get now in the quotation editor (Quotations.Manage and
 * Prices.View; T22 endpoint, same answer as the order preview). Only a preview.
 */
export function useQuotationPricePreviewQuery(customerId: string | undefined, currency: Currency, productIds: readonly string[]) {
  const api = useApiClient();
  const pricesVisible = usePricesVisible();
  const ids = [...new Set(productIds)].sort();
  return useQuery({
    queryKey: [...quotationsKey, 'price-preview', { pricesVisible }, customerId, currency, ids],
    queryFn: ({ signal }) => {
      const query = new URLSearchParams({ customerId: customerId ?? '', currency });
      for (const id of ids) {
        query.append('productIds', id);
      }

      return api.get<PricePreviewItem[]>(`/api/quotations/price-preview?${query.toString()}`, { signal });
    },
    enabled: pricesVisible && customerId !== undefined && ids.length > 0,
    // No placeholder: prices of another customer, currency or product set are never shown.
    gcTime: 0,
  });
}

/** The original PDF through the authenticated download endpoint, as a Blob (never cached or stored). */
export function useQuotationPdfDownload() {
  const api = useApiClient();
  return useCallback(
    async (id: string, signal?: AbortSignal): Promise<Blob> => {
      const response = await api.send(`${quotationPath(id)}/pdf`, { signal, headers: { Accept: 'application/pdf, application/problem+json' } });
      return response.blob();
    },
    [api],
  );
}

/** A safe download name from the quotation number (only letters, digits and dashes are kept). */
export function pdfFileName(number: string | null): string {
  const safe = (number ?? '').replace(/[^A-Za-z0-9-]/gu, '');
  return `${safe.length === 0 ? 'preventiv' : safe}.pdf`;
}
