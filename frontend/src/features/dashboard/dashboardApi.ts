import { useQuery } from '@tanstack/react-query';
import { useApiClient } from '../../shared/api/ApiClientProvider';
import { useCan } from '../auth/AuthProvider';
import type { Currency } from '../customers/customersApi';
import type { OrderStatus } from '../orders/ordersApi';
import './translations';

/** Contracts of `GET /api/dashboard` (T31). Every figure is computed by the server; the UI only shows it. */
export interface DashboardDeadline {
  readonly id: string;
  readonly number: string;
  readonly customerName: string;
  readonly dueDate: string;
  readonly status: OrderStatus;
}

/** Order indicators (Orders.View); no amounts. */
export interface DashboardOrders {
  readonly active: number;
  readonly dueToday: number;
  readonly overdue: number;
  readonly ready: number;
  readonly deadlineCount: number;
  readonly deadlines: readonly DashboardDeadline[];
}

/** One amount per currency (ALL, then EUR); never added together. */
export interface DashboardAmount {
  readonly currency: Currency;
  readonly amount: number;
}

/** Financial indicators; each list is absent without its permissions (never shown as 0). */
export interface DashboardFinance {
  readonly periodStart: string;
  readonly periodEnd: string;
  readonly invoiced?: readonly DashboardAmount[];
  readonly collected?: readonly DashboardAmount[];
  readonly outstanding?: readonly DashboardAmount[];
}

export interface Dashboard {
  /** The Europe/Tirane business date the server used. */
  readonly today: string;
  readonly orders?: DashboardOrders;
  readonly finance?: DashboardFinance;
}

export const dashboardPath = '/api/dashboard';

/**
 * The dashboard, fetched afresh on every visit (amounts: `gcTime: 0`). The key carries the permissions
 * that decide which sections the server returns, so a permission change never shows a cached section.
 */
export function useDashboardQuery() {
  const api = useApiClient();
  const can = useCan();
  const sections = {
    orders: can('Orders.View'),
    invoices: can('Invoices.View'),
    payments: can('Payments.View'),
    prices: can('Prices.View'),
  };
  return useQuery({
    queryKey: ['dashboard', sections],
    queryFn: ({ signal }) => api.get<Dashboard>(dashboardPath, { signal }),
    staleTime: 0,
    gcTime: 0,
  });
}
