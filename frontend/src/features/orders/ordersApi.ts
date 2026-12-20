import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useApiClient } from '../../shared/api/ApiClientProvider';
import { useCan } from '../auth/AuthProvider';
import type { Currency } from '../customers/customersApi';
import type { PagedResult } from '../identity/identityApi';

/**
 * Contracts of the T15/T16 order API and the T17 order-entry lookups (hand-written, like the rest of
 * the client). The backend validates, prices and totals everything; amounts (`items[].prices`,
 * `total`) are omitted entirely without Prices.View, which differs from a missing price (null).
 */
export const orderStatuses = ['Pending', 'InProgress', 'Ready', 'Delivered', 'Cancelled'] as const;

export type OrderStatus = (typeof orderStatuses)[number];

export const dentalArches = ['Upper', 'Lower', 'Both'] as const;

export type DentalArch = (typeof dentalArches)[number];

export type PriceSource = 'Standard' | 'Customer' | 'Manual';

export interface PartyReference {
  readonly id: string;
  readonly name: string;
}

/** A line's stored price snapshot (present only with Prices.View). */
export interface OrderItemPrices {
  readonly standardPrice: number | null;
  readonly suggestedPrice: number | null;
  readonly unitPrice: number;
  readonly priceSource: PriceSource;
  readonly lineTotal: number;
}

export interface OrderItem {
  readonly id: string;
  readonly lineNumber: number;
  readonly productId: string;
  readonly productCode: string;
  readonly productName: string;
  readonly productUnit: string;
  readonly quantity: number;
  readonly teeth: readonly number[];
  readonly arch: DentalArch | null;
  readonly shade: string | null;
  /** Absent without Prices.View. */
  readonly prices?: OrderItemPrices;
}

export interface Order {
  readonly id: string;
  readonly number: string;
  readonly customer: PartyReference;
  readonly dentist: PartyReference | null;
  readonly patientReference: string | null;
  readonly receivedDate: string;
  readonly dueDate: string | null;
  readonly notes: string | null;
  readonly currency: Currency;
  readonly status: OrderStatus;
  readonly items: readonly OrderItem[];
  readonly assignees: readonly PartyReference[];
  /** Absent without Prices.View. */
  readonly total?: number;
  readonly createdAt: string;
  readonly updatedAt: string;
  readonly version: number;
  /**
   * The quotation the order was converted from (T22): only in `GET /api/orders/{id}` for Quotations.View
   * (null otherwise, and in mutation responses). The link never changes once set.
   */
  readonly sourceQuotation?: { readonly id: string; readonly number: string } | null;
  /**
   * On an active issued invoice (T25): a non-financial flag in every order response, for every order
   * viewer. While true only Ready → Delivered, details, assignments and attachments are allowed (D005).
   */
  readonly invoiced?: boolean;
  /** The active issued invoice: only in `GET /api/orders/{id}` for Invoices.View (null otherwise, and in mutation responses). */
  readonly activeInvoice?: { readonly id: string; readonly number: string } | null;
}

export interface OrderSummary {
  readonly id: string;
  readonly number: string;
  readonly customer: PartyReference;
  readonly dentist: PartyReference | null;
  readonly patientReference: string | null;
  readonly receivedDate: string;
  readonly dueDate: string | null;
  readonly currency: Currency;
  readonly status: OrderStatus;
  readonly itemCount: number;
  /** Absent without Prices.View. */
  readonly total?: number;
  readonly createdAt: string;
  readonly assignees: readonly PartyReference[];
}

export interface OrderListParams {
  readonly page: number;
  readonly pageSize: number;
  readonly search: string;
  readonly customerId: string | undefined;
  readonly status: OrderStatus | undefined;
  readonly assigneeId: string | undefined;
  /** Inclusive due-date bounds (yyyy-mm-dd business dates); orders without a due date are left out when set. */
  readonly dueDateFrom?: string | undefined;
  readonly dueDateTo?: string | undefined;
  /** Leaves cancelled orders out on the server, before paging (inventory order picker). */
  readonly excludeCancelled?: boolean;
}

/** A line in a request. `unitPrice` is only an authorized manual price; prices and totals are never sent. */
export interface OrderItemRequest {
  readonly id?: string;
  readonly productId: string;
  readonly quantity: number;
  readonly teeth: readonly number[];
  readonly arch: DentalArch | null;
  readonly shade: string | null;
  readonly unitPrice: number | null;
}

export interface CreateOrderRequest {
  readonly customerId: string;
  readonly dentistId: string | null;
  readonly currency: Currency;
  readonly patientReference: string | null;
  readonly receivedDate: string;
  readonly dueDate: string | null;
  readonly notes: string | null;
  readonly items: readonly OrderItemRequest[];
  readonly assigneeIds: readonly string[];
}

export interface UpdateOrderRequest {
  readonly dentistId: string | null;
  readonly patientReference: string | null;
  readonly receivedDate: string;
  readonly dueDate: string | null;
  readonly notes: string | null;
  readonly version: number;
}

/** A lifecycle operation (T16); each needs its own permission and the order's current version. */
export type OrderTransition =
  | { readonly kind: 'status'; readonly status: OrderStatus; readonly version: number }
  | { readonly kind: 'cancel'; readonly reason: string; readonly version: number }
  | { readonly kind: 'reopen'; readonly reason: string; readonly version: number };

/** What a new line of the product would be priced at now (T17 preview); null amounts are missing prices. */
export interface PricePreviewItem {
  readonly productId: string;
  readonly standardPrice: number | null;
  readonly suggestedPrice: number | null;
  readonly source: 'Customer' | 'Standard' | null;
}

/** An active employee that may be assigned (with or without application access). */
export interface EmployeeReference {
  readonly id: string;
  readonly fullName: string;
}

export const idempotencyKeyHeader = 'Idempotency-Key';

const ordersKey = ['orders'] as const;
const listKey = [...ordersKey, 'list'] as const;
const detailKey = (id: string | undefined, pricesVisible: boolean) => [...ordersKey, 'detail', id, { pricesVisible }] as const;

const orderPath = (id: string) => `/api/orders/${encodeURIComponent(id)}`;

/** Whether amounts are visible: part of every price-bearing query key (see catalogApi). */
function usePricesVisible(): boolean {
  return useCan()('Prices.View');
}

export function orderListPath(params: OrderListParams): string {
  const query = new URLSearchParams({ page: String(params.page), pageSize: String(params.pageSize) });
  if (params.search.trim().length > 0) {
    query.set('search', params.search.trim());
  }

  for (const [key, value] of [
    ['customerId', params.customerId],
    ['status', params.status],
    ['assigneeId', params.assigneeId],
    ['dueDateFrom', params.dueDateFrom],
    ['dueDateTo', params.dueDateTo],
  ] as const) {
    if (value !== undefined) {
      query.set(key, value);
    }
  }

  if (params.excludeCancelled === true) {
    query.set('excludeCancelled', 'true');
  }

  return `/api/orders?${query.toString()}`;
}

export function useOrdersQuery(params: OrderListParams) {
  const api = useApiClient();
  const pricesVisible = usePricesVisible();
  return useQuery({
    queryKey: [...listKey, { pricesVisible }, params],
    queryFn: ({ signal }) => api.get<PagedResult<OrderSummary>>(orderListPath(params), { signal }),
    placeholderData: keepPreviousData,
    gcTime: 0,
  });
}

export function useOrderQuery(id: string | undefined) {
  const api = useApiClient();
  const pricesVisible = usePricesVisible();
  return useQuery({
    queryKey: detailKey(id, pricesVisible),
    queryFn: ({ signal }) => api.get<Order>(orderPath(id ?? ''), { signal }),
    enabled: id !== undefined,
    staleTime: 0,
    gcTime: 0,
  });
}

/**
 * Creates an order with the caller's Idempotency-Key (see useIdempotentCreate). Never retried
 * automatically: a retry is an explicit user action with the same key and request.
 */
export function useCreateOrderMutation() {
  const api = useApiClient();
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ key, request }: { key: string; request: CreateOrderRequest }) =>
      api.post<Order>('/api/orders', request, { headers: { [idempotencyKeyHeader]: key } }),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: listKey }),
  });
}

/** Stores the saved order (with its new version) and refreshes the lists. */
function useOrderSaved(id: string) {
  const queryClient = useQueryClient();
  const pricesVisible = usePricesVisible();
  return (saved: Order) => {
    // Mutation responses don't carry the (immutable) source-quotation reference: keep the one shown.
    const previous = queryClient.getQueryData<Order>(detailKey(id, pricesVisible));
    const sourceQuotation = saved.sourceQuotation ?? previous?.sourceQuotation;
    // Nor the active-invoice reference (T25): it is kept while the order stays invoiced and dropped once
    // it no longer is. An order that became invoiced meanwhile is read again to get the reference.
    const activeInvoice = saved.invoiced === true ? (saved.activeInvoice ?? previous?.activeInvoice ?? null) : null;
    queryClient.setQueryData(detailKey(id, pricesVisible), { ...saved, ...(sourceQuotation === undefined ? {} : { sourceQuotation }), activeInvoice });
    void queryClient.invalidateQueries({ queryKey: listKey });
    if (saved.invoiced === true && previous?.invoiced !== true) {
      void queryClient.invalidateQueries({ queryKey: detailKey(id, pricesVisible) });
    }
  };
}

/** Details only (dentist, patient reference, dates, notes): Orders.Edit. */
export function useUpdateOrderDetailsMutation(id: string) {
  const api = useApiClient();
  const saved = useOrderSaved(id);
  return useMutation({ mutationFn: (request: UpdateOrderRequest) => api.put<Order>(orderPath(id), request), onSuccess: saved });
}

/** The complete line list: Orders.Edit and Prices.View; existing lines keep their snapshots. */
export function useReplaceOrderItemsMutation(id: string) {
  const api = useApiClient();
  const saved = useOrderSaved(id);
  return useMutation({
    mutationFn: (request: { items: readonly OrderItemRequest[]; version: number }) => api.put<Order>(`${orderPath(id)}/items`, request),
    onSuccess: saved,
  });
}

/** The complete list of assigned employees: Orders.Assign. */
export function useUpdateOrderAssignmentsMutation(id: string) {
  const api = useApiClient();
  const saved = useOrderSaved(id);
  return useMutation({
    mutationFn: (request: { assigneeIds: readonly string[]; version: number }) => api.put<Order>(`${orderPath(id)}/assignments`, request),
    onSuccess: saved,
  });
}

/** Status change, cancel or reopen (T16): separate endpoints and permissions. */
export function useOrderTransitionMutation(id: string) {
  const api = useApiClient();
  const saved = useOrderSaved(id);
  return useMutation({
    mutationFn: (transition: OrderTransition) => {
      switch (transition.kind) {
        case 'status':
          return api.post<Order>(`${orderPath(id)}/status`, { status: transition.status, version: transition.version });
        case 'cancel':
          return api.post<Order>(`${orderPath(id)}/cancel`, { reason: transition.reason, version: transition.version });
        default:
          return api.post<Order>(`${orderPath(id)}/reopen`, { reason: transition.reason, version: transition.version });
      }
    },
    onSuccess: saved,
  });
}

/**
 * Prices new lines of these products would get now (T17; Orders.Create or Orders.Edit with
 * Prices.View). Only a preview: the backend prices again when the order is saved.
 */
export function usePricePreviewQuery(customerId: string | undefined, currency: Currency, productIds: readonly string[]) {
  const api = useApiClient();
  const pricesVisible = usePricesVisible();
  const ids = [...new Set(productIds)].sort();
  return useQuery({
    queryKey: [...ordersKey, 'price-preview', { pricesVisible }, customerId, currency, ids],
    queryFn: ({ signal }) => {
      const query = new URLSearchParams({ customerId: customerId ?? '', currency });
      for (const id of ids) {
        query.append('productIds', id);
      }

      return api.get<PricePreviewItem[]>(`/api/orders/price-preview?${query.toString()}`, { signal });
    },
    enabled: pricesVisible && customerId !== undefined && ids.length > 0,
    // No placeholder: prices of another customer, currency or product set are never shown.
    gcTime: 0,
  });
}

/** Active employees by name (Orders.View or Orders.Assign), one server-side page. */
export function useAssignableUsersQuery(search: string, enabled = true) {
  const api = useApiClient();
  return useQuery({
    queryKey: [...ordersKey, 'assignable-users', search],
    queryFn: ({ signal }) => {
      const query = new URLSearchParams({ page: '1', pageSize: '20' });
      if (search.trim().length > 0) {
        query.set('search', search.trim());
      }

      return api.get<PagedResult<EmployeeReference>>(`/api/orders/assignable-users?${query.toString()}`, { signal });
    },
    enabled,
    placeholderData: keepPreviousData,
  });
}
