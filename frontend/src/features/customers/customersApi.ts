import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useApiClient } from '../../shared/api/ApiClientProvider';
import type { PagedResult } from '../identity/identityApi';

/**
 * Contracts of the T10 customer API (hand-written, like the rest of the client). The customer is the
 * billing party (D001); dentist contacts belong to one customer and are always addressed through it.
 * The backend validates everything.
 */
export const currencies = ['ALL', 'EUR'] as const;

export type Currency = (typeof currencies)[number];

export interface CustomerSummary {
  readonly id: string;
  readonly name: string;
  readonly businessIdentifier: string | null;
  readonly phone: string | null;
  readonly email: string | null;
  readonly defaultCurrency: Currency;
  readonly isActive: boolean;
  readonly dentistCount: number;
}

export interface Dentist {
  readonly id: string;
  readonly customerId: string;
  readonly fullName: string;
  readonly phone: string | null;
  readonly email: string | null;
  readonly isActive: boolean;
  readonly version: number;
}

export interface CustomerDetails {
  readonly id: string;
  readonly name: string;
  readonly businessIdentifier: string | null;
  readonly phone: string | null;
  readonly email: string | null;
  readonly address: string | null;
  readonly defaultCurrency: Currency;
  readonly isActive: boolean;
  readonly dentists: readonly Dentist[];
  readonly version: number;
}

export interface CustomerListParams {
  readonly page: number;
  readonly pageSize: number;
  readonly search: string;
  readonly isActive: boolean | undefined;
  readonly currency: Currency | undefined;
}

export interface SaveCustomerRequest {
  readonly name: string;
  readonly businessIdentifier: string | null;
  readonly phone: string | null;
  readonly email: string | null;
  readonly address: string | null;
  readonly defaultCurrency: Currency;
}

export interface UpdateCustomerRequest extends SaveCustomerRequest {
  readonly isActive: boolean;
  readonly version: number;
}

export interface SaveDentistRequest {
  readonly fullName: string;
  readonly phone: string | null;
  readonly email: string | null;
}

export interface UpdateDentistRequest extends SaveDentistRequest {
  readonly isActive: boolean;
  readonly version: number;
}

const customersKey = ['customers'] as const;
const listKey = [...customersKey, 'list'] as const;
const detailKey = (id: string | undefined) => [...customersKey, 'detail', id] as const;
const dentistsKey = (customerId: string) => [...customersKey, 'dentists', customerId] as const;

const customerPath = (id: string) => `/api/customers/${encodeURIComponent(id)}`;
const dentistPath = (customerId: string, dentistId: string) => `${customerPath(customerId)}/dentists/${encodeURIComponent(dentistId)}`;

export function customerListPath(params: CustomerListParams): string {
  const query = new URLSearchParams({ page: String(params.page), pageSize: String(params.pageSize) });
  if (params.search.trim().length > 0) {
    query.set('search', params.search.trim());
  }

  if (params.isActive !== undefined) {
    query.set('isActive', String(params.isActive));
  }

  if (params.currency !== undefined) {
    query.set('currency', params.currency);
  }

  return `/api/customers?${query.toString()}`;
}

export function useCustomersQuery(params: CustomerListParams) {
  const api = useApiClient();
  return useQuery({
    queryKey: [...listKey, params],
    queryFn: ({ signal }) => api.get<PagedResult<CustomerSummary>>(customerListPath(params), { signal }),
    placeholderData: keepPreviousData,
  });
}

export function useCustomerQuery(id: string | undefined) {
  const api = useApiClient();
  return useQuery({
    queryKey: detailKey(id),
    queryFn: ({ signal }) => api.get<CustomerDetails>(customerPath(id ?? ''), { signal }),
    enabled: id !== undefined,
    // Always edit the latest version (optimistic concurrency).
    staleTime: 0,
    gcTime: 0,
  });
}

export function useCreateCustomerMutation() {
  const api = useApiClient();
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (request: SaveCustomerRequest) => api.post<CustomerDetails>('/api/customers', request),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: listKey }),
  });
}

export function useUpdateCustomerMutation(id: string) {
  const api = useApiClient();
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (request: UpdateCustomerRequest) => api.put<CustomerDetails>(customerPath(id), request),
    // The response is the saved customer with its new version.
    onSuccess: (saved) => {
      queryClient.setQueryData(detailKey(id), saved);
      return queryClient.invalidateQueries({ queryKey: listKey });
    },
  });
}

export function useDeleteCustomerMutation() {
  const api = useApiClient();
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (id: string) => api.delete<undefined>(customerPath(id)),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: listKey }),
  });
}

export function useDentistsQuery(customerId: string) {
  const api = useApiClient();
  return useQuery({
    queryKey: dentistsKey(customerId),
    queryFn: ({ signal }) => api.get<Dentist[]>(`${customerPath(customerId)}/dentists`, { signal }),
  });
}

export function useDentistQuery(customerId: string, dentistId: string | undefined) {
  const api = useApiClient();
  return useQuery({
    queryKey: [...dentistsKey(customerId), 'detail', dentistId],
    queryFn: ({ signal }) => api.get<Dentist>(dentistPath(customerId, dentistId ?? ''), { signal }),
    enabled: dentistId !== undefined,
    staleTime: 0,
    gcTime: 0,
  });
}

/** Creates (no id) or updates a dentist contact of the customer. */
export function useSaveDentistMutation(customerId: string) {
  const api = useApiClient();
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ dentistId, request }: { dentistId: string | undefined; request: SaveDentistRequest | UpdateDentistRequest }) =>
      dentistId === undefined
        ? api.post<Dentist>(`${customerPath(customerId)}/dentists`, request)
        : api.put<Dentist>(dentistPath(customerId, dentistId), request),
    onSuccess: () => Promise.all([queryClient.invalidateQueries({ queryKey: dentistsKey(customerId) }), queryClient.invalidateQueries({ queryKey: listKey })]),
  });
}

export function useDeleteDentistMutation(customerId: string) {
  const api = useApiClient();
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (dentistId: string) => api.delete<undefined>(dentistPath(customerId, dentistId)),
    onSuccess: () => Promise.all([queryClient.invalidateQueries({ queryKey: dentistsKey(customerId) }), queryClient.invalidateQueries({ queryKey: listKey })]),
  });
}
