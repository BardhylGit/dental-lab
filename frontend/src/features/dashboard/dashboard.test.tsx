import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { administrator, api, problem, testUser } from '../../test/api';
import { renderRoutes } from '../../test/render';
import { server } from '../../test/server';
import type { Permission } from '../auth/permissions';
import { formatAmount as format } from '../catalog/money';
import type { Dashboard, DashboardDeadline } from './dashboardApi';

/** The displayed text as Testing Library reads it (Intl groups with a non-breaking space). */
const formatAmount = (...args: Parameters<typeof format>) => format(...args).replace(/\s/gu, ' ');
const user = (...permissions: Permission[]) => testUser({ permissions });

const deadline = (overrides: Partial<DashboardDeadline>): DashboardDeadline => ({
  id: 'o-1',
  number: 'ORD-2026-00001',
  customerName: 'Klinika Alfa',
  dueDate: '2026-12-19',
  status: 'InProgress',
  ...overrides,
});

const full: Dashboard = {
  today: '2026-12-20',
  orders: {
    active: 14,
    dueToday: 3,
    overdue: 2,
    ready: 5,
    deadlineCount: 12,
    deadlines: [
      deadline({}),
      deadline({ id: 'o-2', number: 'ORD-2026-00002', customerName: 'Klinika Beta', dueDate: '2026-12-20', status: 'Ready' }),
    ],
  },
  finance: {
    periodStart: '2026-12-01',
    periodEnd: '2026-12-20',
    invoiced: [
      { currency: 'ALL', amount: 1234567 },
      { currency: 'EUR', amount: 980.5 },
    ],
    collected: [
      { currency: 'ALL', amount: 500000 },
      { currency: 'EUR', amount: 0 },
    ],
    outstanding: [
      { currency: 'ALL', amount: 734567 },
      { currency: 'EUR', amount: 980.5 },
    ],
  },
};

function dashboardHandler(body: Dashboard | (() => Response), calls: { count: number } = { count: 0 }) {
  return http.get(api('/api/dashboard'), () => {
    calls.count += 1;
    return typeof body === 'function' ? body() : HttpResponse.json(body);
  });
}

describe('dashboard', () => {
  it('stays the welcome page without Dashboard.View and never asks for the dashboard', async () => {
    const calls = { count: 0 };
    server.use(dashboardHandler(full, calls));
    renderRoutes('/', { user: user('Orders.View', 'Invoices.View', 'Payments.View', 'Prices.View') });

    expect(await screen.findByText('Mirë se vini në DentalLab')).toBeInTheDocument();
    expect(screen.queryByText('Paneli')).not.toBeInTheDocument();
    expect(calls.count).toBe(0);
  });

  it('shows the order indicators, the deadline list, per-currency finances and the permitted quick actions', async () => {
    server.use(dashboardHandler(full));
    renderRoutes('/', { user: administrator() });

    expect(await screen.findByTestId('dashboard-today')).toHaveTextContent('Sot: 20.12.2026');
    expect(screen.getByTestId('dashboard-orders-active')).toHaveTextContent('14');
    expect(screen.getByTestId('dashboard-orders-dueToday')).toHaveTextContent('3');
    // Due today means open orders whose due date is today, never deliveries already made.
    expect(screen.getByText('Porosi të hapura me afat dorëzimi sot; jo dorëzime të kryera')).toBeInTheDocument();
    expect(screen.getByTestId('dashboard-orders-overdue')).toHaveTextContent('2');
    expect(screen.getByTestId('dashboard-orders-ready')).toHaveTextContent('5');

    // Deadlines: linked, overdue marked for the open order past its date (Europe/Tirane today from the server).
    const late = screen.getByRole('link', { name: 'ORD-2026-00001' }).closest('tr') as HTMLElement;
    expect(within(late).getByText('19.12.2026')).toBeInTheDocument();
    expect(within(late).getByText('Me vonesë')).toBeInTheDocument();
    const dueToday = screen.getByRole('link', { name: 'ORD-2026-00002' }).closest('tr') as HTMLElement;
    expect(within(dueToday).queryByText('Me vonesë')).not.toBeInTheDocument();
    expect(screen.getByText('Shfaqen 2 nga 12.')).toBeInTheDocument();

    // Finance: one column per currency, exactly the server's amounts, never added together.
    expect(screen.getByText('Muaji aktual: 01.12.2026 – 20.12.2026', { exact: false })).toBeInTheDocument();
    expect(screen.getByTestId('dashboard-invoiced-ALL')).toHaveTextContent(formatAmount(1234567, 'ALL'));
    expect(screen.getByTestId('dashboard-invoiced-EUR')).toHaveTextContent(formatAmount(980.5, 'EUR'));
    expect(screen.getByTestId('dashboard-collected-EUR')).toHaveTextContent(formatAmount(0, 'EUR'));
    expect(screen.getByTestId('dashboard-outstanding-ALL')).toHaveTextContent(formatAmount(734567, 'ALL'));
    expect(screen.queryByText(formatAmount(1234567 + 980.5, 'ALL'))).not.toBeInTheDocument();

    const actions = screen.getByRole('navigation', { name: 'Veprime të shpejta' });
    for (const label of ['Porosi e re', 'Preventiv i ri', 'Faturë e re', 'Regjistro pagesë', 'Regjistro lëvizje inventari']) {
      expect(within(actions).getByRole('button', { name: label })).toBeInTheDocument();
    }
  });

  it('shows only the sections the server returned: no financial figure without the finance permissions', async () => {
    server.use(dashboardHandler({ today: full.today, orders: full.orders! }));
    renderRoutes('/', { user: user('Dashboard.View', 'Orders.View', 'Orders.Create') });

    expect(await screen.findByTestId('dashboard-orders-active')).toHaveTextContent('14');
    expect(screen.queryByText('Financat sipas monedhës')).not.toBeInTheDocument();
    expect(screen.queryByText(/ALL|EUR|Lekë|€/u)).not.toBeInTheDocument();
    const actions = screen.getByRole('navigation', { name: 'Veprime të shpejta' });
    expect(within(actions).getAllByRole('button')).toHaveLength(1);
    expect(within(actions).getByRole('button', { name: 'Porosi e re' })).toBeInTheDocument();
  });

  it('shows collected and outstanding amounts without the invoiced row when only payments may be seen', async () => {
    server.use(
      dashboardHandler({
        today: full.today,
        finance: { periodStart: '2026-12-01', periodEnd: '2026-12-20', collected: full.finance!.collected!, outstanding: full.finance!.outstanding! },
      }),
    );
    renderRoutes('/', { user: user('Dashboard.View', 'Payments.View', 'Prices.View') });

    expect(await screen.findByText('Financat sipas monedhës')).toBeInTheDocument();
    expect(screen.queryByText('Faturuar këtë muaj')).not.toBeInTheDocument();
    expect(screen.getByTestId('dashboard-collected-ALL')).toHaveTextContent(formatAmount(500000, 'ALL'));
    expect(screen.queryByTestId('dashboard-invoiced-ALL')).not.toBeInTheDocument();
    expect(screen.queryByText('Porositë', { selector: '.ant-card-head-title' })).not.toBeInTheDocument();
    expect(screen.queryByRole('navigation', { name: 'Veprime të shpejta' })).not.toBeInTheDocument();
  });

  it('says when there is nothing to show for the permissions', async () => {
    server.use(dashboardHandler({ today: full.today }));
    renderRoutes('/', { user: user('Dashboard.View') });

    expect(await screen.findByText('Për lejet tuaja paneli nuk ka tregues për të shfaqur.')).toBeInTheDocument();
  });

  it('shows an error with a retry and refreshes on request', async () => {
    let fail = true;
    const calls = { count: 0 };
    server.use(dashboardHandler(() => (fail ? problem(500, 'internal_error') : HttpResponse.json(full)), calls));
    renderRoutes('/', { user: administrator() });

    const retry = await screen.findByRole('button', { name: 'Provo përsëri' });
    fail = false;
    await userEvent.click(retry);
    expect(await screen.findByTestId('dashboard-orders-active')).toHaveTextContent('14');

    const before = calls.count;
    await userEvent.click(screen.getByRole('button', { name: /Rifresko/u }));
    await waitFor(() => expect(calls.count).toBe(before + 1));
  });
});
