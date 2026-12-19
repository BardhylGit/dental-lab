import type { Permission } from '../auth/permissions';
import type { OrderStatus } from './ordersApi';

/**
 * The order lifecycle as the UI mirrors it (T16, D005). It only decides which actions and editors to
 * offer; the backend's OrderLifecycle is the authority and rejects anything else (409).
 */
export type LifecycleAction = 'start' | 'ready' | 'rework' | 'deliver' | 'cancel' | 'reopen';

const actionsByStatus: Readonly<Record<OrderStatus, readonly LifecycleAction[]>> = {
  Pending: ['start', 'cancel'],
  InProgress: ['ready', 'cancel'],
  Ready: ['rework', 'deliver', 'cancel'],
  Delivered: ['reopen'],
  Cancelled: [],
};

export const actionPermission: Readonly<Record<LifecycleAction, Permission>> = {
  start: 'Orders.UpdateStatus',
  ready: 'Orders.UpdateStatus',
  rework: 'Orders.UpdateStatus',
  deliver: 'Orders.UpdateStatus',
  cancel: 'Orders.Cancel',
  reopen: 'Orders.Reopen',
};

/** Target of the work-progress actions (POST /status); cancel and reopen have their own endpoints. */
export const statusTarget: Readonly<Record<'start' | 'ready' | 'rework' | 'deliver', OrderStatus>> = {
  start: 'InProgress',
  ready: 'Ready',
  rework: 'InProgress',
  deliver: 'Delivered',
};

/**
 * The actions offered for an order: allowed by its status and by the user's permissions. An order on an
 * active issued invoice (T23, `invoiced`) only moves Ready → Delivered; rework, cancel and reopen wait
 * until the invoice is cancelled.
 */
export function availableActions(status: OrderStatus, can: (permission: Permission) => boolean, invoiced = false): LifecycleAction[] {
  return actionsByStatus[status].filter((action) => can(actionPermission[action]) && (!invoiced || action === 'deliver'));
}

/** Lines and amounts: only before delivery and while not cancelled. */
export function allowsLineEdits(status: OrderStatus): boolean {
  return status === 'Pending' || status === 'InProgress' || status === 'Ready';
}

/** Details and assignments: every status except Cancelled. */
export function allowsEdits(status: OrderStatus): boolean {
  return status !== 'Cancelled';
}

/** Orders still in work, which can be overdue. */
export function isOpen(status: OrderStatus): boolean {
  return allowsLineEdits(status);
}

/** Reasons for cancel and reopen: non-blank, at most 500 characters (T16). */
export const maxReasonLength = 500;
