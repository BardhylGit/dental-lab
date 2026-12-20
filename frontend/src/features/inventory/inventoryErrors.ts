import type { TFunction } from 'i18next';
import { ApiError } from '../../shared/api/apiError';
import { describeError } from '../../shared/ui/errorMessages';
import './translations';

const inventoryMessages = {
  insufficient_stock: 'inventory.errors.insufficientStock',
  insufficient_batch_stock: 'inventory.errors.insufficientBatchStock',
  material_inactive: 'inventory.errors.materialInactive',
  batch_inactive: 'inventory.errors.batchInactive',
  movement_order_cancelled: 'inventory.errors.orderCancelled',
  idempotency_key_reused: 'inventory.errors.idempotencyKeyReused',
  material_has_movements: 'inventory.errors.materialHasMovements',
  material_quantity_decimals_incompatible: 'inventory.errors.decimalsIncompatible',
  material_code_taken: 'inventory.errors.materialCodeTaken',
  material_category_name_taken: 'inventory.errors.categoryNameTaken',
  material_category_in_use: 'inventory.errors.categoryInUse',
  supplier_name_taken: 'inventory.errors.supplierNameTaken',
  supplier_has_history: 'inventory.errors.supplierHasHistory',
  supplier_inactive: 'inventory.errors.supplierInactive',
  material_has_history: 'inventory.errors.materialHasHistory',
  material_has_batches: 'inventory.errors.materialHasBatches',
  material_not_batch_tracked: 'inventory.errors.materialNotBatchTracked',
  batch_lot_taken: 'inventory.errors.batchLotTaken',
  batch_has_history: 'inventory.errors.batchHasHistory',
  concurrency_conflict: 'inventory.errors.conflict',
} as const;

/** Inventory wording for the T28/T29 error codes; everything else uses the shared messages. Never the server's text. */
export function describeInventoryError(error: unknown, t: TFunction): string {
  if (error instanceof ApiError && error.kind === 'http' && Object.hasOwn(inventoryMessages, error.code)) {
    return t(inventoryMessages[error.code as keyof typeof inventoryMessages]);
  }

  return describeError(error, t);
}

/** The error's stable code, when it is an API answer. */
export function errorCode(error: unknown): string | undefined {
  return error instanceof ApiError && error.kind === 'http' ? error.code : undefined;
}

/** A 409 saying the stock changed (or was never enough): stock was fetched again and the operator reviews it. */
export function isStockShortage(error: unknown): boolean {
  const code = errorCode(error);
  return code === 'insufficient_stock' || code === 'insufficient_batch_stock';
}
