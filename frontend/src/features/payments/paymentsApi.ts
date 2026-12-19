import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useApiClient } from '../../shared/api/ApiClientProvider';
import { useCan } from '../auth/AuthProvider';
import type { Currency } from '../customers/customersApi';
import type { PagedResult } from '../identity/identityApi';
import type { InvoicePaymentStatus } from '../invoices/invoicesApi';
import { idempotencyKeyHeader, type PartyReference } from '../orders/ordersApi';
import './translations';

/**
 * Contracts of the T26 payment API (hand-written, like the rest of the client). The backend checks,
 * allocates and derives everything: paid and outstanding amounts and the Unpaid/PartiallyPaid/Paid
 * status come from active allocations and are never stored or computed here. Amounts are omitted
 * entirely without Prices.View (never zero). Payments are never edited or deleted; a correction is a
 * reversal (with a reason) and, if needed, a new payment.
 */
export const paymentMethods = ['Cash', 'BankTransfer', 'Other'] as const;

export type PaymentMethod = (typeof paymentMethods)[number];

export const paymentStatuses = ['Active', 'Reversed'] as const;

export type PaymentStatus = (typeof paymentStatuses)[number];

/** At most this many invoices in one payment (T26). */
export const maxPaymentAllocations = 50;

export const maxReferenceLength = 100;

export const maxReasonLength = 500;

export interface PaymentAllocation {
  readonly invoiceId: string;
  readonly invoiceNumber: string;
  /** Absent without Prices.View. */
  readonly amount?: number;
}

export interface Payment {
  readonly id: string;
  readonly customer: PartyReference;
  readonly currency: Currency;
  /** Absent without Prices.View. */
  readonly amount?: number;
  readonly method: PaymentMethod;
  readonly paymentDate: string;
  readonly reference: string | null;
  readonly notes: string | null;
  readonly status: PaymentStatus;
  readonly allocations: readonly PaymentAllocation[];
  readonly createdAt: string;
  readonly reversedAt: string | null;
  readonly reversalReason: string | null;
  readonly version: number;
}

export interface PaymentSummary {
  readonly id: string;
  readonly customer: PartyReference;
  readonly currency: Currency;
  /** Absent without Prices.View. */
  readonly amount?: number;
  readonly method: PaymentMethod;
  readonly paymentDate: string;
  readonly reference: string | null;
  readonly status: PaymentStatus;
  readonly invoiceNumbers: readonly string[];
  readonly createdAt: string;
}

/** An issued invoice with something still owed (Payments.View and Prices.View). */
export interface OutstandingInvoice {
  readonly id: string;
  readonly number: string;
  readonly customer: PartyReference;
  readonly currency: Currency;
  readonly issueDate: string;
  readonly total: number;
  readonly paidAmount: number;
  readonly outstandingAmount: number;
  readonly paymentStatus: InvoicePaymentStatus;
}

/** One currency of a customer's balance: never added to another currency. */
export interface CurrencyBalance {
  readonly currency: Currency;
  readonly invoicedAmount: number;
  readonly paidAmount: number;
  readonly outstandingAmount: number;
  readonly issuedInvoiceCount: number;
  readonly openInvoiceCount: number;
}

export interface CustomerBalance {
  readonly customerId: string;
  /** Only currencies with issued invoices. */
  readonly balances: readonly CurrencyBalance[];
}

export interface PaymentAllocationRequest {
  readonly invoiceId: string;
  readonly amount: number;
}

/** `amount` is exactly the sum of the allocations (the backend checks it again). */
export interface RecordPaymentRequest {
  readonly customerId: string;
  readonly currency: Currency;
  readonly amount: number;
  readonly method: PaymentMethod;
  readonly paymentDate: string;
  readonly reference: string | null;
  readonly notes: string | null;
  readonly allocations: readonly PaymentAllocationRequest[];
}

export interface PaymentListParams {
  readonly page: number;
  readonly pageSize: number;
  readonly customerId: string | undefined;
  readonly currency: Currency | undefined;
  readonly status: PaymentStatus | undefined;
  readonly method: PaymentMethod | undefined;
  readonly invoiceId: string | undefined;
  /** Inclusive payment-date bounds (yyyy-mm-dd). */
  readonly paymentDateFrom: string | undefined;
  readonly paymentDateTo: string | undefined;
}

export interface OutstandingInvoiceParams {
  readonly page: number;
  readonly pageSize: number;
  readonly search: string;
  readonly customerId: string | undefined;
  readonly currency: Currency | undefined;
}

const paymentsKey = ['payments'] as const;
const invoicesKey = ['invoices'] as const;

const paymentPath = (id: string) => `/api/payments/${encodeURIComponent(id)}`;

/** Whether amounts are visible: part of every price-bearing query key. */
function usePricesVisible(): boolean {
  return useCan()('Prices.View');
}

function withFilters(path: string, base: Record<string, string>, filters: readonly (readonly [string, string | undefined])[]): string {
  const query = new URLSearchParams(base);
  for (const [key, value] of filters) {
    if (value !== undefined && value.trim().length > 0) {
      query.set(key, value.trim());
    }
  }

  return `${path}?${query.toString()}`;
}

export function paymentListPath(params: PaymentListParams): string {
  return withFilters('/api/payments', { page: String(params.page), pageSize: String(params.pageSize) }, [
    ['customerId', params.customerId],
    ['currency', params.currency],
    ['status', params.status],
    ['method', params.method],
    ['invoiceId', params.invoiceId],
    ['paymentDateFrom', params.paymentDateFrom],
    ['paymentDateTo', params.paymentDateTo],
  ]);
}

export function outstandingInvoicesPath(params: OutstandingInvoiceParams): string {
  return withFilters('/api/payments/outstanding-invoices', { page: String(params.page), pageSize: String(params.pageSize) }, [
    ['search', params.search],
    ['customerId', params.customerId],
    ['currency', params.currency],
  ]);
}

export function usePaymentsQuery(params: PaymentListParams) {
  const api = useApiClient();
  const pricesVisible = usePricesVisible();
  return useQuery({
    queryKey: [...paymentsKey, 'list', { pricesVisible }, params],
    queryFn: ({ signal }) => api.get<PagedResult<PaymentSummary>>(paymentListPath(params), { signal }),
    placeholderData: keepPreviousData,
    gcTime: 0,
  });
}

export function usePaymentQuery(id: string | undefined) {
  const api = useApiClient();
  const pricesVisible = usePricesVisible();
  return useQuery({
    queryKey: [...paymentsKey, 'detail', id, { pricesVisible }],
    queryFn: ({ signal }) => api.get<Payment>(paymentPath(id ?? ''), { signal }),
    enabled: id !== undefined,
    staleTime: 0,
    gcTime: 0,
  });
}

/** Issued invoices with something still owed, oldest first (Payments.View and Prices.View). */
export function useOutstandingInvoicesQuery(params: OutstandingInvoiceParams, enabled = true) {
  const api = useApiClient();
  return useQuery({
    queryKey: [...paymentsKey, 'outstanding', params],
    queryFn: ({ signal }) => api.get<PagedResult<OutstandingInvoice>>(outstandingInvoicesPath(params), { signal }),
    enabled,
    placeholderData: keepPreviousData,
    staleTime: 0,
    gcTime: 0,
  });
}

/** A customer's invoiced, paid and outstanding amounts per currency (Payments.View and Prices.View). */
export function useCustomerBalanceQuery(customerId: string | undefined, enabled = true) {
  const api = useApiClient();
  return useQuery({
    queryKey: [...paymentsKey, 'balance', customerId],
    queryFn: ({ signal }) => api.get<CustomerBalance>(`/api/payments/balances?${new URLSearchParams({ customerId: customerId ?? '' }).toString()}`, { signal }),
    enabled: enabled && customerId !== undefined,
    staleTime: 0,
    gcTime: 0,
  });
}

/**
 * After any payment mutation, successful or not, everything that shows what is owed is fetched again:
 * payments, outstanding invoices, balances and invoices (their derived payment state). A rejected
 * payment (for example `payment_exceeds_outstanding` after a concurrent payment) therefore shows the
 * current amounts, which the operator reviews; nothing is redistributed or resent automatically.
 */
function useRefreshAfterPayment() {
  const queryClient = useQueryClient();
  return () => {
    void queryClient.invalidateQueries({ queryKey: paymentsKey });
    void queryClient.invalidateQueries({ queryKey: invoicesKey });
  };
}

/** Records a payment with the caller's Idempotency-Key (Payments.Manage and Prices.View). */
export function useRecordPaymentMutation() {
  const api = useApiClient();
  const refresh = useRefreshAfterPayment();
  return useMutation({
    mutationFn: ({ key, request }: { key: string; request: RecordPaymentRequest }) =>
      api.post<Payment>('/api/payments', request, { headers: { [idempotencyKeyHeader]: key } }),
    onSettled: refresh,
  });
}

/** Reverses an active payment with a reason and the version shown (Payments.Reverse). */
export function useReversePaymentMutation(id: string) {
  const api = useApiClient();
  const refresh = useRefreshAfterPayment();
  return useMutation({
    mutationFn: (request: { reason: string; version: number }) => api.post<Payment>(`${paymentPath(id)}/reverse`, request),
    onSettled: refresh,
  });
}
