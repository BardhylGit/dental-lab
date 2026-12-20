import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useApiClient } from '../../shared/api/ApiClientProvider';
import { useCan } from '../auth/AuthProvider';
import type { Currency } from '../customers/customersApi';
import type { PagedResult } from '../identity/identityApi';
import { idempotencyKeyHeader } from '../orders/ordersApi';
import './translations';

/**
 * Contracts of the T28 materials API and the T29 inventory ledger (hand-written, like the rest of the
 * client). Stock is never stored or computed here: it is the backend's sum of the immutable movements,
 * returned at the material's unit decimals. Movements are never edited or deleted; a correction is a
 * new movement. Costs are informational and omitted entirely without Materials.ViewCost.
 */
export const movementTypes = ['StockIn', 'StockOut', 'Adjustment'] as const;

export type MovementType = (typeof movementTypes)[number];

export const maxMovementReasonLength = 500;

export interface MaterialReference {
  readonly id: string;
  readonly code: string;
  readonly name: string;
  readonly unit: string;
}

/** A material's stock (`GET /api/inventory/stock`), derived from the ledger. */
export interface StockLine {
  readonly material: MaterialReference;
  readonly quantityDecimals: number;
  readonly tracksBatches: boolean;
  readonly isActive: boolean;
  readonly quantity: number;
  readonly minimumQuantity: number | null;
  readonly belowMinimum: boolean;
}

export interface BatchStock {
  readonly batchId: string;
  readonly lotNumber: string;
  readonly expiryDate: string | null;
  readonly isActive: boolean;
  readonly quantity: number;
}

export interface MaterialStock {
  readonly stock: StockLine;
  readonly batches: readonly BatchStock[];
}

/** An immutable ledger entry; `quantity` is signed (negative for stock leaving). */
export interface Movement {
  readonly id: string;
  readonly type: MovementType;
  readonly material: MaterialReference;
  readonly batch: { readonly id: string; readonly lotNumber: string; readonly expiryDate: string | null } | null;
  readonly quantity: number;
  readonly movementDate: string;
  readonly order: { readonly id: string; readonly number: string } | null;
  readonly reason: string | null;
  readonly createdAt: string;
  readonly createdByUserId: string;
}

/**
 * `quantity` is positive for StockIn and StockOut and signed, non-zero for an Adjustment (reason
 * required). `batchId` exactly for batch-tracked materials; `orderId` only for a StockOut.
 */
export interface RecordMovementRequest {
  readonly type: MovementType;
  readonly materialId: string;
  readonly batchId: string | null;
  readonly quantity: number;
  readonly movementDate: string;
  readonly orderId: string | null;
  readonly reason: string | null;
}

export interface StockListParams {
  readonly page: number;
  readonly pageSize: number;
  readonly search: string;
  readonly categoryId: string | undefined;
  readonly isActive: boolean | undefined;
  readonly belowMinimum: boolean | undefined;
}

export interface MovementListParams {
  readonly page: number;
  readonly pageSize: number;
  readonly materialId: string | undefined;
  readonly batchId: string | undefined;
  readonly type: MovementType | undefined;
  readonly orderId: string | undefined;
  /** Inclusive movement-date bounds (yyyy-mm-dd). */
  readonly dateFrom: string | undefined;
  readonly dateTo: string | undefined;
}

// ---- Materials, categories, suppliers, batches (T28) --------------------------------------------

export interface MaterialCategory {
  readonly id: string;
  readonly name: string;
  readonly materialCount: number;
  readonly version: number;
}

export interface Supplier {
  readonly id: string;
  readonly name: string;
  readonly phone: string | null;
  readonly email: string | null;
  readonly address: string | null;
  readonly isActive: boolean;
  readonly version: number;
}

export interface MaterialCost {
  readonly amount: number | null;
  readonly currency: Currency | null;
}

export interface Material {
  readonly id: string;
  readonly code: string;
  readonly name: string;
  readonly unit: string;
  readonly quantityDecimals: number;
  readonly minimumQuantity: number | null;
  readonly category: { readonly id: string; readonly name: string } | null;
  readonly supplier: { readonly id: string; readonly name: string } | null;
  readonly tracksBatches: boolean;
  readonly isActive: boolean;
  /** Absent without Materials.ViewCost; both values null when no cost is recorded. */
  readonly cost?: MaterialCost;
  readonly version: number;
}

export interface MaterialBatch {
  readonly id: string;
  readonly materialId: string;
  readonly lotNumber: string;
  readonly expiryDate: string | null;
  readonly isActive: boolean;
  readonly version: number;
}

export interface SaveMaterialRequest {
  readonly code: string;
  readonly name: string;
  readonly unit: string;
  readonly quantityDecimals: number;
  readonly minimumQuantity: number | null;
  readonly categoryId: string | null;
  readonly supplierId: string | null;
  readonly tracksBatches: boolean;
  /** Update only. */
  readonly isActive?: boolean;
  readonly version?: number;
}

export interface SaveSupplierRequest {
  readonly name: string;
  readonly phone: string | null;
  readonly email: string | null;
  readonly address: string | null;
  /** Update only. */
  readonly isActive?: boolean;
  readonly version?: number;
}

export interface SaveBatchRequest {
  readonly lotNumber: string;
  readonly expiryDate: string | null;
  /** Update only. */
  readonly isActive?: boolean;
  readonly version?: number;
}

export interface MaterialListParams {
  readonly page: number;
  readonly pageSize: number;
  readonly search: string;
  readonly categoryId: string | undefined;
  readonly supplierId: string | undefined;
  readonly isActive: boolean | undefined;
}

export interface SupplierListParams {
  readonly page: number;
  readonly pageSize: number;
  readonly search: string;
  readonly isActive: boolean | undefined;
}

const inventoryKey = ['inventory'] as const;
const materialsKey = ['materials'] as const;
const suppliersKey = ['suppliers'] as const;
const materialCategoriesKey = ['material-categories'] as const;

const materialPath = (id: string) => `/api/materials/${encodeURIComponent(id)}`;
const batchesPath = (materialId: string) => `${materialPath(materialId)}/batches`;
const supplierPath = (id: string) => `/api/suppliers/${encodeURIComponent(id)}`;
const categoryPath = (id: string) => `/api/material-categories/${encodeURIComponent(id)}`;

function withFilters(path: string, base: Record<string, string>, filters: readonly (readonly [string, string | boolean | undefined])[]): string {
  const query = new URLSearchParams(base);
  for (const [key, value] of filters) {
    if (typeof value === 'boolean') {
      query.set(key, String(value));
    } else if (value !== undefined && value.trim().length > 0) {
      query.set(key, value.trim());
    }
  }

  return `${path}?${query.toString()}`;
}

export function stockListPath(params: StockListParams): string {
  return withFilters('/api/inventory/stock', { page: String(params.page), pageSize: String(params.pageSize) }, [
    ['search', params.search],
    ['categoryId', params.categoryId],
    ['isActive', params.isActive],
    ['belowMinimum', params.belowMinimum],
  ]);
}

export function movementListPath(params: MovementListParams): string {
  return withFilters('/api/inventory/movements', { page: String(params.page), pageSize: String(params.pageSize) }, [
    ['materialId', params.materialId],
    ['batchId', params.batchId],
    ['type', params.type],
    ['orderId', params.orderId],
    ['dateFrom', params.dateFrom],
    ['dateTo', params.dateTo],
  ]);
}

export function materialListPath(params: MaterialListParams): string {
  return withFilters('/api/materials', { page: String(params.page), pageSize: String(params.pageSize) }, [
    ['search', params.search],
    ['categoryId', params.categoryId],
    ['supplierId', params.supplierId],
    ['isActive', params.isActive],
  ]);
}

export function supplierListPath(params: SupplierListParams): string {
  return withFilters('/api/suppliers', { page: String(params.page), pageSize: String(params.pageSize) }, [
    ['search', params.search],
    ['isActive', params.isActive],
  ]);
}

// ---- Stock and movements (Inventory.View / Inventory.Manage) --------------------------------------

export function useStockQuery(params: StockListParams, enabled = true) {
  const api = useApiClient();
  return useQuery({
    queryKey: [...inventoryKey, 'stock', params],
    queryFn: ({ signal }) => api.get<PagedResult<StockLine>>(stockListPath(params), { signal }),
    enabled,
    placeholderData: keepPreviousData,
    staleTime: 0,
  });
}

export function useMaterialStockQuery(materialId: string | undefined) {
  const api = useApiClient();
  return useQuery({
    queryKey: [...inventoryKey, 'stock', 'material', materialId],
    queryFn: ({ signal }) => api.get<MaterialStock>(`/api/inventory/stock/${encodeURIComponent(materialId ?? '')}`, { signal }),
    enabled: materialId !== undefined,
    staleTime: 0,
  });
}

export function useMovementsQuery(params: MovementListParams, enabled = true) {
  const api = useApiClient();
  return useQuery({
    queryKey: [...inventoryKey, 'movements', params],
    queryFn: ({ signal }) => api.get<PagedResult<Movement>>(movementListPath(params), { signal }),
    enabled,
    placeholderData: keepPreviousData,
    staleTime: 0,
  });
}

/**
 * Records a movement with the caller's Idempotency-Key (Inventory.Manage). After any outcome, stock and
 * movements are fetched again: a rejection such as `insufficient_stock` (for example after a concurrent
 * stock-out) then shows the current stock, which the operator reviews; nothing is resent automatically.
 */
export function useRecordMovementMutation() {
  const api = useApiClient();
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ key, request }: { key: string; request: RecordMovementRequest }) =>
      api.post<Movement>('/api/inventory/movements', request, { headers: { [idempotencyKeyHeader]: key } }),
    onSettled: () => queryClient.invalidateQueries({ queryKey: inventoryKey }),
  });
}

// ---- Materials (Materials.View / Materials.Manage / Materials.ViewCost) ------------------------------

/** Material changes also change what stock and movements show (names, units, status). */
function useRefreshAfterMaterialChange() {
  const queryClient = useQueryClient();
  return () => {
    void queryClient.invalidateQueries({ queryKey: materialsKey });
    void queryClient.invalidateQueries({ queryKey: materialCategoriesKey });
    void queryClient.invalidateQueries({ queryKey: inventoryKey });
  };
}

/** Whether costs are visible: part of every cost-bearing query key. */
function useCostVisible(): boolean {
  return useCan()('Materials.ViewCost');
}

export function useMaterialsQuery(params: MaterialListParams) {
  const api = useApiClient();
  const costVisible = useCostVisible();
  return useQuery({
    queryKey: [...materialsKey, 'list', { costVisible }, params],
    queryFn: ({ signal }) => api.get<PagedResult<Material>>(materialListPath(params), { signal }),
    placeholderData: keepPreviousData,
    gcTime: 0,
  });
}

export function useMaterialQuery(id: string | undefined) {
  const api = useApiClient();
  const costVisible = useCostVisible();
  return useQuery({
    queryKey: [...materialsKey, 'detail', id, { costVisible }],
    queryFn: ({ signal }) => api.get<Material>(materialPath(id ?? ''), { signal }),
    enabled: id !== undefined,
    staleTime: 0,
    gcTime: 0,
  });
}

export function useSaveMaterialMutation() {
  const api = useApiClient();
  const refresh = useRefreshAfterMaterialChange();
  return useMutation({
    mutationFn: ({ id, request }: { id: string | undefined; request: SaveMaterialRequest }) =>
      id === undefined ? api.post<Material>('/api/materials', request) : api.put<Material>(materialPath(id), request),
    onSuccess: refresh,
  });
}

export function useDeleteMaterialMutation() {
  const api = useApiClient();
  const refresh = useRefreshAfterMaterialChange();
  return useMutation({
    mutationFn: (id: string) => api.delete<undefined>(materialPath(id)),
    onSuccess: refresh,
  });
}

/** Sets or removes (both null) the informational cost (Materials.Manage and Materials.ViewCost). */
export function useSetMaterialCostMutation(id: string) {
  const api = useApiClient();
  const refresh = useRefreshAfterMaterialChange();
  return useMutation({
    mutationFn: (request: { amount: number | null; currency: Currency | null; version: number }) => api.put<Material>(`${materialPath(id)}/cost`, request),
    onSuccess: refresh,
  });
}

// ---- Categories ---------------------------------------------------------------------------------

export function useMaterialCategoriesQuery(enabled = true) {
  const api = useApiClient();
  return useQuery({
    queryKey: [...materialCategoriesKey],
    queryFn: ({ signal }) => api.get<MaterialCategory[]>('/api/material-categories', { signal }),
    enabled,
  });
}

export function useSaveMaterialCategoryMutation() {
  const api = useApiClient();
  const refresh = useRefreshAfterMaterialChange();
  return useMutation({
    mutationFn: ({ id, name, version }: { id: string | undefined; name: string; version?: number }) =>
      id === undefined ? api.post<MaterialCategory>('/api/material-categories', { name }) : api.put<MaterialCategory>(categoryPath(id), { name, version }),
    onSuccess: refresh,
  });
}

export function useDeleteMaterialCategoryMutation() {
  const api = useApiClient();
  const refresh = useRefreshAfterMaterialChange();
  return useMutation({
    mutationFn: (id: string) => api.delete<undefined>(categoryPath(id)),
    onSuccess: refresh,
  });
}

// ---- Suppliers ----------------------------------------------------------------------------------

export function useSuppliersQuery(params: SupplierListParams, enabled = true) {
  const api = useApiClient();
  return useQuery({
    queryKey: [...suppliersKey, 'list', params],
    queryFn: ({ signal }) => api.get<PagedResult<Supplier>>(supplierListPath(params), { signal }),
    enabled,
    placeholderData: keepPreviousData,
  });
}

export function useSaveSupplierMutation() {
  const api = useApiClient();
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ id, request }: { id: string | undefined; request: SaveSupplierRequest }) =>
      id === undefined ? api.post<Supplier>('/api/suppliers', request) : api.put<Supplier>(supplierPath(id), request),
    // Materials show their supplier's name.
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: suppliersKey });
      void queryClient.invalidateQueries({ queryKey: materialsKey });
    },
  });
}

export function useDeleteSupplierMutation() {
  const api = useApiClient();
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (id: string) => api.delete<undefined>(supplierPath(id)),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: suppliersKey }),
  });
}

// ---- Batches ------------------------------------------------------------------------------------

export function useBatchesQuery(materialId: string | undefined, enabled = true) {
  const api = useApiClient();
  return useQuery({
    queryKey: [...materialsKey, 'batches', materialId],
    queryFn: ({ signal }) => api.get<MaterialBatch[]>(batchesPath(materialId ?? ''), { signal }),
    enabled: enabled && materialId !== undefined,
    staleTime: 0,
  });
}

export function useSaveBatchMutation(materialId: string) {
  const api = useApiClient();
  const refresh = useRefreshAfterMaterialChange();
  return useMutation({
    mutationFn: ({ id, request }: { id: string | undefined; request: SaveBatchRequest }) =>
      id === undefined ? api.post<MaterialBatch>(batchesPath(materialId), request) : api.put<MaterialBatch>(`${batchesPath(materialId)}/${encodeURIComponent(id)}`, request),
    onSuccess: refresh,
  });
}

export function useDeleteBatchMutation(materialId: string) {
  const api = useApiClient();
  const refresh = useRefreshAfterMaterialChange();
  return useMutation({
    mutationFn: (id: string) => api.delete<undefined>(`${batchesPath(materialId)}/${encodeURIComponent(id)}`),
    onSuccess: refresh,
  });
}
