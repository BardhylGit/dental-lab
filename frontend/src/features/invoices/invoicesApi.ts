import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useCallback } from 'react';
import { useApiClient } from '../../shared/api/ApiClientProvider';
import { useCan } from '../auth/AuthProvider';
import type { Currency } from '../customers/customersApi';
import type { PagedResult } from '../identity/identityApi';
import { idempotencyKeyHeader, type OrderItemPrices, type OrderStatus, type PartyReference, type PricePreviewItem } from '../orders/ordersApi';
import type { KeyedRequest } from '../quotations/quotationsApi';

/**
 * Contracts of the T23/T24 invoice API and the T25 price preview (hand-written, like the rest of the
 * client). The backend validates, prices, numbers and totals everything; amounts (`items[].prices`,
 * `total`) are omitted entirely without Prices.View, which differs from a missing price (null).
 * Invoices are never deleted; issued ones are immutable; cancellation keeps the number and the PDF.
 */
export const invoiceStatuses = ['Draft', 'Issued', 'Cancelled'] as const;

export type InvoiceStatus = (typeof invoiceStatuses)[number];

/** Direct (lines priced now, no order) or Orders (whole orders: one is individual, several consolidated). */
export const invoiceKinds = ['Direct', 'Orders'] as const;

export type InvoiceKind = (typeof invoiceKinds)[number];

/** An order on an invoice (its number; a link only with Orders.View). */
export interface InvoiceOrderReference {
  readonly id: string;
  readonly number: string;
}

/** An invoice line: product snapshot, whole quantity and (with Prices.View) the stored price snapshot. No teeth, arch or shade. */
export interface InvoiceItem {
  readonly id: string;
  readonly lineNumber: number;
  /** The order the line was copied from (order invoices only). */
  readonly sourceOrder: InvoiceOrderReference | null;
  readonly sourceOrderItemId: string | null;
  readonly productId: string;
  readonly productCode: string;
  readonly productName: string;
  readonly productUnit: string;
  readonly quantity: number;
  /** Absent without Prices.View. */
  readonly prices?: OrderItemPrices;
}

/** Derived from active payment allocations (D016, T26); never stored. */
export const invoicePaymentStatuses = ['Unpaid', 'PartiallyPaid', 'Paid'] as const;

export type InvoicePaymentStatus = (typeof invoicePaymentStatuses)[number];

/**
 * The payment state of an issued invoice, on `GET` responses for Payments.View only (absent for drafts,
 * cancelled invoices, mutation responses and callers without Payments.View); the amounts also need
 * Prices.View (omitted otherwise, never zero).
 */
export interface InvoicePaymentState {
  readonly status: InvoicePaymentStatus;
  readonly paidAmount?: number;
  readonly outstandingAmount?: number;
}

export interface Invoice {
  readonly id: string;
  /** Null for drafts (drafts consume no number). */
  readonly number: string | null;
  readonly status: InvoiceStatus;
  readonly kind: InvoiceKind;
  readonly customer: PartyReference;
  /** Direct invoices only. */
  readonly dentist: PartyReference | null;
  /** Direct invoices only (order invoices keep it on their orders). */
  readonly patientReference: string | null;
  readonly currency: Currency;
  readonly issueDate: string | null;
  readonly notes: string | null;
  readonly orders: readonly InvoiceOrderReference[];
  readonly items: readonly InvoiceItem[];
  /** Absent without Prices.View. */
  readonly total?: number;
  readonly createdAt: string;
  readonly updatedAt: string;
  readonly issuedAt: string | null;
  readonly version: number;
  readonly payment?: InvoicePaymentState;
}

/** A row of the invoice list; no patient references. */
export interface InvoiceSummary {
  readonly id: string;
  readonly number: string | null;
  readonly status: InvoiceStatus;
  readonly kind: InvoiceKind;
  readonly customer: PartyReference;
  readonly currency: Currency;
  readonly issueDate: string | null;
  readonly orderCount: number;
  readonly itemCount: number;
  /** Absent without Prices.View. */
  readonly total?: number;
  readonly createdAt: string;
  readonly payment?: InvoicePaymentState;
}

/** An order that can be invoiced now (Ready/Delivered, not on an active issued invoice). Advisory only. */
export interface EligibleOrder {
  readonly id: string;
  readonly number: string;
  readonly customer: PartyReference;
  readonly status: OrderStatus;
  readonly receivedDate: string;
  readonly currency: Currency;
  readonly itemCount: number;
  /** Absent without Prices.View. */
  readonly total?: number;
}

export interface InvoiceListParams {
  readonly page: number;
  readonly pageSize: number;
  readonly search: string;
  readonly customerId: string | undefined;
  readonly status: InvoiceStatus | undefined;
  readonly currency: Currency | undefined;
  readonly kind: InvoiceKind | undefined;
  /** Inclusive issue-date bounds (yyyy-mm-dd); drafts have no issue date and are left out when set. */
  readonly issueDateFrom: string | undefined;
  readonly issueDateTo: string | undefined;
}

export interface EligibleOrderParams {
  readonly page: number;
  readonly pageSize: number;
  readonly search: string;
  readonly customerId: string | undefined;
  readonly currency: Currency | undefined;
}

/** A direct line in a request. `unitPrice` is only an authorized manual price; prices and totals are never sent. */
export interface InvoiceItemRequest {
  readonly id?: string;
  readonly productId: string;
  readonly quantity: number;
  readonly unitPrice: number | null;
}

export interface CreateInvoiceRequest {
  readonly customerId: string;
  readonly dentistId: string | null;
  readonly currency: Currency;
  readonly patientReference: string | null;
  readonly notes: string | null;
  readonly items: readonly InvoiceItemRequest[];
}

export interface CreateInvoiceFromOrdersRequest {
  readonly orderIds: readonly string[];
  readonly notes: string | null;
}

export interface UpdateInvoiceRequest {
  readonly dentistId: string | null;
  readonly patientReference: string | null;
  readonly notes: string | null;
  readonly version: number;
}

/** At most this many orders on one invoice (T23). */
export const maxInvoiceOrders = 50;

const invoicesKey = ['invoices'] as const;
const listKey = [...invoicesKey, 'list'] as const;
const eligibleKey = [...invoicesKey, 'eligible-orders'] as const;
const detailKey = (id: string | undefined, pricesVisible: boolean) => [...invoicesKey, 'detail', id, { pricesVisible }] as const;

const invoicePath = (id: string) => `/api/invoices/${encodeURIComponent(id)}`;

/** Whether amounts are visible: part of every price-bearing query key. */
function usePricesVisible(): boolean {
  return useCan()('Prices.View');
}

export function invoiceListPath(params: InvoiceListParams): string {
  const query = new URLSearchParams({ page: String(params.page), pageSize: String(params.pageSize) });
  if (params.search.trim().length > 0) {
    query.set('search', params.search.trim());
  }

  for (const [key, value] of [
    ['customerId', params.customerId],
    ['status', params.status],
    ['currency', params.currency],
    ['kind', params.kind],
    ['issueDateFrom', params.issueDateFrom],
    ['issueDateTo', params.issueDateTo],
  ] as const) {
    if (value !== undefined) {
      query.set(key, value);
    }
  }

  return `/api/invoices?${query.toString()}`;
}

export function eligibleOrdersPath(params: EligibleOrderParams): string {
  const query = new URLSearchParams({ page: String(params.page), pageSize: String(params.pageSize) });
  if (params.search.trim().length > 0) {
    query.set('search', params.search.trim());
  }

  for (const [key, value] of [
    ['customerId', params.customerId],
    ['currency', params.currency],
  ] as const) {
    if (value !== undefined) {
      query.set(key, value);
    }
  }

  return `/api/invoices/eligible-orders?${query.toString()}`;
}

export function useInvoicesQuery(params: InvoiceListParams) {
  const api = useApiClient();
  const pricesVisible = usePricesVisible();
  return useQuery({
    queryKey: [...listKey, { pricesVisible }, params],
    queryFn: ({ signal }) => api.get<PagedResult<InvoiceSummary>>(invoiceListPath(params), { signal }),
    placeholderData: keepPreviousData,
    gcTime: 0,
  });
}

export function useInvoiceQuery(id: string | undefined) {
  const api = useApiClient();
  const pricesVisible = usePricesVisible();
  return useQuery({
    queryKey: detailKey(id, pricesVisible),
    queryFn: ({ signal }) => api.get<Invoice>(invoicePath(id ?? ''), { signal }),
    enabled: id !== undefined,
    staleTime: 0,
    gcTime: 0,
  });
}

/** Orders that can be invoiced now (Invoices.Create and Orders.View; totals only with Prices.View). */
export function useEligibleOrdersQuery(params: EligibleOrderParams, enabled = true) {
  const api = useApiClient();
  const pricesVisible = usePricesVisible();
  return useQuery({
    queryKey: [...eligibleKey, { pricesVisible }, params],
    queryFn: ({ signal }) => api.get<PagedResult<EligibleOrder>>(eligibleOrdersPath(params), { signal }),
    enabled,
    placeholderData: keepPreviousData,
    staleTime: 0,
    gcTime: 0,
  });
}

/**
 * Creates a direct draft. Not idempotent (the backend takes no key for drafts, which consume no
 * number): never retried automatically; an uncertain outcome is explained by the page.
 */
export function useCreateInvoiceMutation() {
  const api = useApiClient();
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (request: CreateInvoiceRequest) => api.post<Invoice>('/api/invoices', request),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: listKey }),
  });
}

/** Creates a draft of whole orders (their lines and price snapshots are copied). Not idempotent either. */
export function useCreateInvoiceFromOrdersMutation() {
  const api = useApiClient();
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (request: CreateInvoiceFromOrdersRequest) => api.post<Invoice>('/api/invoices/from-orders', request),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: listKey }),
  });
}

/**
 * Stores the saved invoice (with its new version) and refreshes the lists; after issue or cancel also
 * the eligible orders, the orders (their invoicing state changed) and the payment views (what is owed
 * changed). A mutation response carries no payment state: after issue the details are fetched again
 * (useIssueInvoiceMutation); otherwise the details page says so and offers a reload.
 */
function useInvoiceSaved(id: string, affectsOrders = false) {
  const queryClient = useQueryClient();
  const pricesVisible = usePricesVisible();
  return (saved: Invoice) => {
    queryClient.setQueryData(detailKey(id, pricesVisible), saved);
    void queryClient.invalidateQueries({ queryKey: listKey });
    if (affectsOrders) {
      void queryClient.invalidateQueries({ queryKey: eligibleKey });
      void queryClient.invalidateQueries({ queryKey: ['orders'] });
      void queryClient.invalidateQueries({ queryKey: ['payments'] });
    }
  };
}

/** Draft details (notes; dentist and patient reference on direct invoices): Invoices.Create. */
export function useUpdateInvoiceMutation(id: string) {
  const api = useApiClient();
  const saved = useInvoiceSaved(id);
  return useMutation({ mutationFn: (request: UpdateInvoiceRequest) => api.put<Invoice>(invoicePath(id), request), onSuccess: saved });
}

/** The complete line list of a direct draft: Invoices.Create and Prices.View; existing lines keep their snapshots. */
export function useReplaceInvoiceItemsMutation(id: string) {
  const api = useApiClient();
  const saved = useInvoiceSaved(id);
  return useMutation({
    mutationFn: (request: { items: readonly InvoiceItemRequest[]; version: number }) => api.put<Invoice>(`${invoicePath(id)}/items`, request),
    onSuccess: saved,
  });
}

/**
 * The orders of an order draft, copied again from their current state (Invoices.Create, Prices.View,
 * Orders.View). Sending the same list is the explicit recovery after `invoice_billing_data_changed`.
 */
export function useReplaceInvoiceOrdersMutation(id: string) {
  const api = useApiClient();
  const saved = useInvoiceSaved(id);
  return useMutation({
    mutationFn: (request: { orderIds: readonly string[]; version: number }) => api.put<Invoice>(`${invoicePath(id)}/orders`, request),
    onSuccess: saved,
  });
}

/**
 * Issues a draft with the caller's Idempotency-Key (Invoices.Create and Prices.View). The issued invoice
 * is shown at once from the response, then its details are fetched again: only `GET` carries the
 * derived payment state (Unpaid right after issue), which the response doesn't.
 */
export function useIssueInvoiceMutation(id: string) {
  const api = useApiClient();
  const queryClient = useQueryClient();
  const saved = useInvoiceSaved(id, true);
  return useMutation({
    mutationFn: ({ key, version }: KeyedRequest) => api.post<Invoice>(`${invoicePath(id)}/issue`, { version }, { headers: { [idempotencyKeyHeader]: key } }),
    onSuccess: (invoice) => {
      saved(invoice);
      void queryClient.invalidateQueries({ queryKey: [...invoicesKey, 'detail', id] });
    },
  });
}

/** Cancels a draft or an issued invoice with a reason (Invoices.Cancel); an issued invoice releases its orders. */
export function useCancelInvoiceMutation(id: string) {
  const api = useApiClient();
  const saved = useInvoiceSaved(id, true);
  return useMutation({
    mutationFn: (request: { reason: string; version: number }) => api.post<Invoice>(`${invoicePath(id)}/cancel`, request),
    onSuccess: saved,
  });
}

/**
 * Prices new direct lines of these products would get now (Invoices.Create and Prices.View; T25
 * endpoint, same answer as the order preview). Only a preview.
 */
export function useInvoicePricePreviewQuery(customerId: string | undefined, currency: Currency, productIds: readonly string[]) {
  const api = useApiClient();
  const pricesVisible = usePricesVisible();
  const ids = [...new Set(productIds)].sort();
  return useQuery({
    queryKey: [...invoicesKey, 'price-preview', { pricesVisible }, customerId, currency, ids],
    queryFn: ({ signal }) => {
      const query = new URLSearchParams({ customerId: customerId ?? '', currency });
      for (const id of ids) {
        query.append('productIds', id);
      }

      return api.get<PricePreviewItem[]>(`/api/invoices/price-preview?${query.toString()}`, { signal });
    },
    enabled: pricesVisible && customerId !== undefined && ids.length > 0,
    // No placeholder: prices of another customer, currency or product set are never shown.
    gcTime: 0,
  });
}

/** The original PDF through the authenticated download endpoint, as a Blob (never cached or stored). */
export function useInvoicePdfDownload() {
  const api = useApiClient();
  return useCallback(
    async (id: string, signal?: AbortSignal): Promise<Blob> => {
      const response = await api.send(`${invoicePath(id)}/pdf`, { signal, headers: { Accept: 'application/pdf, application/problem+json' } });
      return response.blob();
    },
    [api],
  );
}

/** A safe download name from the invoice number (only letters, digits and dashes are kept). */
export function invoicePdfFileName(number: string | null): string {
  const safe = (number ?? '').replace(/[^A-Za-z0-9-]/gu, '');
  return `${safe.length === 0 ? 'fature' : safe}.pdf`;
}
