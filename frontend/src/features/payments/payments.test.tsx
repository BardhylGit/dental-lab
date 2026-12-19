import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import i18n from 'i18next';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { administrator, api, problem, testUser } from '../../test/api';
import { renderRoutes } from '../../test/render';
import { server } from '../../test/server';
import { RequireAuth } from '../auth/guards';
import { permissionCatalog, type Permission } from '../auth/permissions';
import { formatAmount as format } from '../catalog/money';
import type { Invoice, InvoiceSummary } from '../invoices/invoicesApi';
import { businessToday } from '../orders/orderDates';
import { CustomerBalanceCard } from './CustomerBalanceCard';
import { allocationProblem, paymentTotal } from './paymentRules';
import type { CustomerBalance, OutstandingInvoice, Payment, PaymentSummary } from './paymentsApi';

/** The displayed amount as Testing Library reads it (Intl groups with a non-breaking space). */
const formatAmount = (...args: Parameters<typeof format>) => format(...args).replace(/\s/gu, ' ');

const allBut = (...excluded: Permission[]) => administrator({ permissions: permissionCatalog.filter((permission) => !excluded.includes(permission)) });
const user = (...permissions: Permission[]) => testUser({ permissions });

const paged = <T,>(items: T[]) => ({ items, page: 1, pageSize: 20, totalCount: items.length });

/** A button's exact name; Ant Design keeps its (animated) loading icon in jsdom once a request ran. */
const named = (label: string) => new RegExp(`^(loading )?${label}$`, 'u');

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/u;

const outstandingInvoice = (index: number, overrides: Partial<OutstandingInvoice> = {}): OutstandingInvoice => ({
  id: `inv-${index}`,
  number: `INV-2026-${String(index).padStart(5, '0')}`,
  customer: { id: 'c-1', name: 'Klinika Dent' },
  currency: 'EUR',
  issueDate: `2026-12-${String(index).padStart(2, '0')}`,
  total: 100 + index / 10,
  paidAmount: 0,
  outstandingAmount: 100 + index / 10,
  paymentStatus: 'Unpaid',
  ...overrides,
});

/** Twelve Klinika Dent EUR invoices (two pages of ten) and one Studio Smile ALL invoice. */
const outstandingInvoices: OutstandingInvoice[] = [
  ...Array.from({ length: 12 }, (_, index) => outstandingInvoice(index + 1)),
  outstandingInvoice(20, { customer: { id: 'c-2', name: 'Studio Smile' }, currency: 'ALL', total: 15000, outstandingAmount: 15000 }),
];

const customers = [
  { id: 'c-1', name: 'Klinika Dent', businessIdentifier: null, phone: null, email: null, address: null, defaultCurrency: 'EUR', isActive: true, version: 1 },
  { id: 'c-2', name: 'Studio Smile', businessIdentifier: null, phone: null, email: null, address: null, defaultCurrency: 'ALL', isActive: true, version: 1 },
];

/** The customer lookup and the server-side filtered, paged outstanding invoices (requests recorded). */
function lookups(requests: URL[] = []) {
  return [
    http.get(api('/api/customers'), () => HttpResponse.json(paged(customers))),
    http.get(api('/api/payments/outstanding-invoices'), ({ request }) => {
      const url = new URL(request.url);
      requests.push(url);
      const customerId = url.searchParams.get('customerId');
      const currency = url.searchParams.get('currency');
      const search = url.searchParams.get('search') ?? '';
      const page = Number(url.searchParams.get('page'));
      const pageSize = Number(url.searchParams.get('pageSize'));
      const matching = outstandingInvoices.filter(
        (invoice) => (customerId === null || invoice.customer.id === customerId) && (currency === null || invoice.currency === currency) && invoice.number.includes(search),
      );
      return HttpResponse.json({ items: matching.slice((page - 1) * pageSize, page * pageSize), page, pageSize, totalCount: matching.length });
    }),
  ];
}

const recorded: Payment = {
  id: 'pay-1',
  customer: { id: 'c-1', name: 'Klinika Dent' },
  currency: 'EUR',
  amount: 150.6,
  method: 'BankTransfer',
  paymentDate: '2026-12-18',
  reference: 'TRF-77',
  notes: null,
  status: 'Active',
  allocations: [
    { invoiceId: 'inv-1', invoiceNumber: 'INV-2026-00001', amount: 40.5 },
    { invoiceId: 'inv-11', invoiceNumber: 'INV-2026-00011', amount: 110.1 },
  ],
  createdAt: '2026-12-18T09:00:00Z',
  reversedAt: null,
  reversalReason: null,
  version: 3,
};

/** `GET /api/payments/:id` answering with the current value (tests change it as the server would). */
function paymentDetail(state: { current: Payment }) {
  return http.get(api(`/api/payments/${state.current.id}`), () => HttpResponse.json(state.current));
}

interface Captured {
  bodies: unknown[];
  keys: (string | null)[];
}

/** `POST /api/payments` answering with each response in turn (the last one repeats). */
function recordHandler(captured: Captured, ...responses: (() => Response | Promise<Response>)[]) {
  return http.post(api('/api/payments'), async ({ request }) => {
    captured.bodies.push(await request.json());
    captured.keys.push(request.headers.get('Idempotency-Key'));
    return responses[Math.min(captured.bodies.length - 1, responses.length - 1)]!();
  });
}

async function choose(label: string, option: string) {
  await userEvent.click(await screen.findByLabelText(label));
  const options = await screen.findAllByTitle(option);
  await userEvent.click(options[options.length - 1]!);
}

const sleep = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));

/** The value as the API returns it without some properties (hidden amounts are omitted, never zero). */
function without<T extends object, K extends keyof T>(value: T, ...keys: K[]): Omit<T, K> {
  const copy: Partial<T> = { ...value };
  for (const key of keys) {
    delete copy[key];
  }

  return copy as Omit<T, K>;
}

const allocationsCard = () => screen.getByText(/^Alokimet \(/u).closest('.ant-card') as HTMLElement;

describe('payment navigation and permissions', () => {
  it('shows "Pagesat" only with Payments.View and guards every payment route', async () => {
    server.use(http.get(api('/api/payments'), () => HttpResponse.json(paged([]))));
    const first = renderRoutes('/payments', { user: user('Payments.View') });
    expect(await screen.findByRole('heading', { name: 'Pagesat' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Pagesat' })).toBeInTheDocument();
    // Recording needs Payments.Manage (and Prices.View): no action offered.
    expect(screen.queryByRole('button', { name: /Regjistro pagesë/u })).not.toBeInTheDocument();
    first.unmount();

    const second = renderRoutes('/payments', { user: user('Invoices.View') });
    expect(await screen.findByText('Nuk keni akses')).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Pagesat' })).not.toBeInTheDocument();
    second.unmount();

    renderRoutes('/payments/new', { user: user('Payments.View', 'Prices.View') });
    expect(await screen.findByText('Nuk keni akses')).toBeInTheDocument();
  });

  it('asks for Payments.View and Prices.View before showing the payment form', async () => {
    renderRoutes('/payments/new', { user: user('Payments.Manage', 'Payments.View') });
    expect(await screen.findByText(/Për të regjistruar pagesa duhen edhe këto leje/u)).toBeInTheDocument();
    expect(screen.queryByText('Faturat e papaguara')).not.toBeInTheDocument();
  });

  it('lists payments without amounts for Payments.View alone and never loads the outstanding amounts', async () => {
    const outstandingRequests: URL[] = [];
    const summary: PaymentSummary = {
      id: 'pay-1',
      customer: { id: 'c-1', name: 'Klinika Dent' },
      currency: 'EUR',
      method: 'Cash',
      paymentDate: '2026-12-18',
      reference: 'R-1',
      status: 'Reversed',
      invoiceNumbers: ['INV-2026-00001', 'INV-2026-00002'],
      createdAt: '2026-12-18T09:00:00Z',
    };
    server.use(http.get(api('/api/payments'), () => HttpResponse.json(paged([summary]))), ...lookups(outstandingRequests));
    renderRoutes('/payments', { user: user('Payments.View') });

    expect(await screen.findByRole('link', { name: '18.12.2026' })).toHaveAttribute('href', '/payments/pay-1');
    expect(screen.getByText('INV-2026-00001, INV-2026-00002')).toBeInTheDocument();
    expect(screen.getByText('Para në dorë')).toBeInTheDocument();
    expect(screen.getByText('E kthyer')).toBeInTheDocument();
    expect(screen.queryByRole('columnheader', { name: 'Shuma' })).not.toBeInTheDocument();

    await userEvent.click(screen.getByRole('tab', { name: 'Faturat e papaguara' }));
    expect(await screen.findByText(/kërkon lejen për të parë çmimet/u)).toBeInTheDocument();
    expect(outstandingRequests).toHaveLength(0);
  });

  it('shows the outstanding invoices with Prices.View and starts a payment for one of them', async () => {
    server.use(http.get(api('/api/payments'), () => HttpResponse.json(paged([]))), ...lookups());
    const view = renderRoutes('/payments?view=outstanding', { user: user('Payments.View', 'Payments.Manage', 'Prices.View') });

    const row = (await screen.findByText('INV-2026-00003')).closest('tr') as HTMLElement;
    // Total and outstanding (nothing paid yet).
    expect(within(row).getAllByText(formatAmount(100.3, 'EUR'))).toHaveLength(2);
    expect(within(row).getByText('E papaguar')).toBeInTheDocument();
    await userEvent.click(within(row).getByRole('button', { name: 'Regjistro pagesë' }));
    await waitFor(() => expect(view.router.state.location.search).toBe('?invoiceId=inv-3&invoiceNumber=INV-2026-00003'));
  });
});

describe('recording payments', () => {
  it('allocates partial and full amounts across pages and records the exact derived total once', async () => {
    const requests: URL[] = [];
    const captured: Captured = { bodies: [], keys: [] };
    server.use(...lookups(requests), recordHandler(captured, () => HttpResponse.json(recorded, { status: 201 })), paymentDetail({ current: recorded }));
    const view = renderRoutes('/payments/new', { user: administrator() });

    await userEvent.click(await screen.findByLabelText('Zgjidh faturën INV-2026-00001'));
    // The first invoice fixes the customer and currency: the list is filtered to them on the server.
    expect(await screen.findByText('Pagesa është për Klinika Dent në EUR. Hiqni të gjitha faturat për të zgjedhur një klient ose monedhë tjetër.')).toBeInTheDocument();
    await waitFor(() => expect(requests.at(-1)?.searchParams.get('customerId')).toBe('c-1'));
    expect(requests.at(-1)?.searchParams.get('currency')).toBe('EUR');
    await userEvent.type(screen.getByLabelText('Shuma për INV-2026-00001'), '40,5');

    // Page 2: the allocation on page 1 stays.
    await userEvent.click(within(screen.getByRole('listitem', { name: '2' })).getByText('2'));
    await userEvent.click(await screen.findByRole('button', { name: 'Paguaj plotësisht INV-2026-00011' }));
    expect(screen.getByLabelText('Shuma për INV-2026-00011')).toHaveValue('101.10');
    expect(screen.getByLabelText('Shuma për INV-2026-00001')).toHaveValue('40,5');
    expect(screen.getByTestId('payment-total')).toHaveTextContent(formatAmount(141.6, 'EUR'));

    await choose('Metoda', 'Transfertë bankare');
    await userEvent.type(screen.getByLabelText('Referenca (opsionale)'), ' TRF-77 ');
    const save = screen.getByRole('button', { name: named('Regjistro pagesën') });
    await userEvent.dblClick(save);

    await waitFor(() => expect(view.router.state.location.pathname).toBe('/payments/pay-1'));
    expect(captured.bodies).toEqual([
      {
        customerId: 'c-1',
        currency: 'EUR',
        amount: 141.6,
        method: 'BankTransfer',
        paymentDate: businessToday(),
        reference: 'TRF-77',
        notes: null,
        allocations: [
          { invoiceId: 'inv-1', amount: 40.5 },
          { invoiceId: 'inv-11', amount: 101.1 },
        ],
      },
    ]);
    expect(captured.keys[0]).toMatch(uuid);
    expect(await screen.findByRole('heading', { name: 'Pagesë e 18.12.2026 · Klinika Dent' })).toBeInTheDocument();
  });

  it('checks each allocation before sending and never sends an invalid payment', async () => {
    const captured: Captured = { bodies: [], keys: [] };
    server.use(...lookups(), recordHandler(captured, () => HttpResponse.json(recorded, { status: 201 })));
    renderRoutes('/payments/new', { user: administrator() });

    await userEvent.click(await screen.findByLabelText('Zgjidh faturën INV-2026-00001'));
    await userEvent.click(screen.getByRole('button', { name: named('Regjistro pagesën') }));
    expect(await screen.findByText('Shkruani shumën për këtë faturë.')).toBeInTheDocument();
    expect(screen.getByText('Zgjidhni metodën e pagesës.')).toBeInTheDocument();

    const amount = screen.getByLabelText('Shuma për INV-2026-00001');
    await userEvent.type(amount, '100.11');
    expect(screen.getByText('Shuma kalon detyrimin e mbetur (100,10 EUR).')).toBeInTheDocument();
    await userEvent.clear(amount);
    await userEvent.type(amount, '0');
    expect(screen.getByText('Shuma duhet të jetë më e madhe se zero.')).toBeInTheDocument();
    await userEvent.clear(amount);
    await userEvent.type(amount, '1.005');
    expect(screen.getByText(i18n.t('catalog.validation.amountScaleEUR'))).toBeInTheDocument();
    expect(screen.getByText('Shuma e pagesës (totali i alokimeve):').closest('[aria-live]')).toHaveTextContent(/:\s*—/u);

    await userEvent.click(screen.getByRole('button', { name: named('Regjistro pagesën') }));
    await sleep(50);
    expect(captured.bodies).toHaveLength(0);
  });

  it('keeps ALL amounts whole and removes an allocation explicitly', async () => {
    server.use(...lookups());
    renderRoutes('/payments/new', { user: administrator() });

    await choose('Filtro sipas monedhës', i18n.t('customers.currencies.ALL'));
    await userEvent.click(await screen.findByLabelText('Zgjidh faturën INV-2026-00020'));
    await userEvent.type(screen.getByLabelText('Shuma për INV-2026-00020'), '100.5');
    expect(screen.getByText(i18n.t('catalog.validation.amountScaleALL'))).toBeInTheDocument();
    await userEvent.clear(screen.getByLabelText('Shuma për INV-2026-00020'));
    await userEvent.type(screen.getByLabelText('Shuma për INV-2026-00020'), '15000');
    expect(screen.getByTestId('payment-total')).toHaveTextContent(formatAmount(15000, 'ALL'));

    await userEvent.click(screen.getByRole('button', { name: 'Hiq INV-2026-00020' }));
    expect(screen.queryByLabelText('Shuma për INV-2026-00020')).not.toBeInTheDocument();
    expect(screen.getByText('Zgjidhni të paktën një faturë nga lista e mësipërme.')).toBeInTheDocument();
  });

  it('preselects the invoice opened from its details page', async () => {
    server.use(...lookups());
    renderRoutes('/payments/new?invoiceId=inv-3&invoiceNumber=INV-2026-00003', { user: administrator() });

    expect(await screen.findByLabelText('Shuma për INV-2026-00003')).toHaveValue('');
    expect(within(allocationsCard()).getByText('INV-2026-00003')).toBeInTheDocument();
    await userEvent.click(within(allocationsCard()).getByRole('button', { name: 'Shuma e plotë e detyrimit për INV-2026-00003' }));
    expect(screen.getByLabelText('Shuma për INV-2026-00003')).toHaveValue('100.30');
  });

  it('says so when the preselected invoice no longer owes anything', async () => {
    server.use(...lookups());
    renderRoutes('/payments/new?invoiceId=inv-99&invoiceNumber=INV-2026-00099', { user: administrator() });
    expect(await screen.findByText('Fatura INV-2026-00099 nuk ka detyrim të papaguar (ose nuk është e lëshuar).')).toBeInTheDocument();
  });

  it('keeps an uncertain attempt and retries it only explicitly, with the same key and request', async () => {
    const captured: Captured = { bodies: [], keys: [] };
    server.use(
      ...lookups(),
      recordHandler(captured, () => HttpResponse.error(), () => HttpResponse.json(recorded, { status: 201 })),
      paymentDetail({ current: recorded }),
    );
    const view = renderRoutes('/payments/new', { user: administrator() });

    await userEvent.click(await screen.findByLabelText('Zgjidh faturën INV-2026-00001'));
    await userEvent.type(screen.getByLabelText('Shuma për INV-2026-00001'), '40');
    await choose('Metoda', 'Para në dorë');
    await userEvent.click(screen.getByRole('button', { name: named('Regjistro pagesën') }));

    expect(await screen.findByText('Nuk dihet nëse pagesa u regjistrua')).toBeInTheDocument();
    await sleep(50);
    expect(captured.bodies).toHaveLength(1);

    // A changed request is never sent under a new key while the first one is unresolved.
    await userEvent.type(screen.getByLabelText('Shuma për INV-2026-00001'), '{backspace}1');
    await userEvent.click(screen.getByRole('button', { name: named('Regjistro pagesën') }));
    expect(await screen.findByText(/Të dhënat ndryshuan pas përpjekjes së pasigurt/u)).toBeInTheDocument();
    expect(captured.bodies).toHaveLength(1);

    await userEvent.click(screen.getByRole('button', { name: named('Provo përsëri') }));
    await waitFor(() => expect(view.router.state.location.pathname).toBe('/payments/pay-1'));
    expect(captured.bodies).toHaveLength(2);
    expect(captured.bodies[1]).toEqual(captured.bodies[0]);
    expect(captured.keys[1]).toBe(captured.keys[0]);
    expect((captured.bodies[0] as { amount: number }).amount).toBe(40);
  });

  it('explains a concurrent overpayment, refreshes the amounts and never redistributes or resends', async () => {
    const requests: URL[] = [];
    const captured: Captured = { bodies: [], keys: [] };
    server.use(...lookups(requests), recordHandler(captured, () => problem(409, 'payment_exceeds_outstanding')));
    renderRoutes('/payments/new', { user: administrator() });

    await userEvent.click(await screen.findByLabelText('Zgjidh faturën INV-2026-00001'));
    await userEvent.click(screen.getByRole('button', { name: 'Paguaj plotësisht INV-2026-00001' }));
    await choose('Metoda', 'Tjetër');
    const loadsBefore = requests.length;
    await userEvent.click(screen.getByRole('button', { name: named('Regjistro pagesën') }));

    expect(await screen.findByText('Një alokim kalon detyrimin e mbetur të faturës (ndoshta u regjistrua ndërkohë një pagesë tjetër).')).toBeInTheDocument();
    expect(screen.getByText(/Detyrimet u rifreskuan me vlerat aktuale/u)).toBeInTheDocument();
    await waitFor(() => expect(requests.length).toBeGreaterThan(loadsBefore));
    expect(screen.getByLabelText('Shuma për INV-2026-00001')).toHaveValue('100.10');
    await sleep(100);
    expect(captured.bodies).toHaveLength(1);
  });

  it('shows the other T26 rejections in Albanian without the server text', async () => {
    const captured: Captured = { bodies: [], keys: [] };
    server.use(...lookups(), recordHandler(captured, () => problem(409, 'payment_invoices_mismatch', { detail: 'server text' })));
    renderRoutes('/payments/new', { user: administrator() });

    await userEvent.click(await screen.findByLabelText('Zgjidh faturën INV-2026-00002'));
    await userEvent.type(screen.getByLabelText('Shuma për INV-2026-00002'), '1');
    await choose('Metoda', 'Tjetër');
    await userEvent.click(screen.getByRole('button', { name: named('Regjistro pagesën') }));

    expect(await screen.findByText('Faturat duhet të jenë të të njëjtit klient dhe monedhë me pagesën.')).toBeInTheDocument();
    expect(screen.queryByText('server text')).not.toBeInTheDocument();
  });
});

describe('payment details and reversal', () => {
  it('reverses an active payment after a confirmation with a reason and the version shown', async () => {
    const state = { current: recorded };
    const bodies: unknown[] = [];
    server.use(
      paymentDetail(state),
      http.post(api('/api/payments/pay-1/reverse'), async ({ request }) => {
        bodies.push(await request.json());
        state.current = { ...recorded, status: 'Reversed', reversedAt: '2026-12-19T10:00:00Z', reversalReason: 'Transfertë e kthyer nga banka', version: 4 };
        return HttpResponse.json(state.current);
      }),
    );
    renderRoutes('/payments/pay-1', { user: user('Payments.View', 'Payments.Reverse', 'Prices.View', 'Invoices.View') });

    expect(await screen.findByRole('link', { name: 'INV-2026-00011' })).toHaveAttribute('href', '/invoices/inv-11');
    expect(screen.getByText(formatAmount(150.6, 'EUR'))).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Kthe pagesën' }));
    const dialog = screen.getByRole('dialog');
    await userEvent.click(within(dialog).getByRole('button', { name: named('Kthe pagesën') }));
    expect(await screen.findByText('Shkruani arsyen.')).toBeInTheDocument();
    expect(bodies).toHaveLength(0);

    await userEvent.type(screen.getByLabelText('Arsyeja e kthimit'), '  Transfertë e kthyer nga banka ');
    await userEvent.click(within(dialog).getByRole('button', { name: named('Kthe pagesën') }));
    await waitFor(() => expect(bodies).toEqual([{ reason: 'Transfertë e kthyer nga banka', version: 3 }]));
    expect(await screen.findByText('Pagesa u kthye.')).toBeInTheDocument();
    expect(await screen.findByText(/Kjo pagesë është kthyer/u)).toBeInTheDocument();
    expect(screen.getByText('Transfertë e kthyer nga banka')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Kthe pagesën' })).not.toBeInTheDocument();
  });

  it('explains a stale version and never repeats the reversal', async () => {
    let posts = 0;
    server.use(
      paymentDetail({ current: recorded }),
      http.post(api('/api/payments/pay-1/reverse'), () => {
        posts += 1;
        return problem(409, 'concurrency_conflict');
      }),
    );
    renderRoutes('/payments/pay-1', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: 'Kthe pagesën' }));
    await userEvent.type(screen.getByLabelText('Arsyeja e kthimit'), 'Gabim');
    await userEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: named('Kthe pagesën') }));
    expect(await screen.findByText('Pagesa u ndryshua nga dikush tjetër. Ringarkojeni dhe rishikojeni.')).toBeInTheDocument();
    await sleep(100);
    expect(posts).toBe(1);
  });

  it('hides amounts without Prices.View and the reversal without Payments.Reverse', async () => {
    const hidden: Payment = { ...without(recorded, 'amount'), allocations: recorded.allocations.map(({ invoiceId, invoiceNumber }) => ({ invoiceId, invoiceNumber })) };
    server.use(paymentDetail({ current: hidden }));
    renderRoutes('/payments/pay-1', { user: user('Payments.View') });

    expect(await screen.findByText('INV-2026-00001')).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'INV-2026-00001' })).not.toBeInTheDocument();
    expect(screen.getAllByText(i18n.t('catalog.prices.hidden'))).toHaveLength(3);
    expect(screen.queryByText(formatAmount(150.6, 'EUR'))).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Kthe pagesën' })).not.toBeInTheDocument();
  });
});

const issued: Invoice = {
  id: 'inv-1',
  number: 'INV-2026-00001',
  status: 'Issued',
  kind: 'Direct',
  customer: { id: 'c-1', name: 'Klinika Dent' },
  dentist: null,
  patientReference: null,
  currency: 'EUR',
  issueDate: '2026-12-18',
  notes: null,
  orders: [],
  items: [],
  total: 250.5,
  createdAt: '2026-12-17T08:00:00Z',
  updatedAt: '2026-12-17T08:00:00Z',
  issuedAt: '2026-12-18T09:00:00Z',
  version: 8,
  payment: { status: 'PartiallyPaid', paidAmount: 50, outstandingAmount: 200.5 },
};

describe('invoice payment state', () => {
  it('shows the derived status, paid and outstanding amounts and records a payment for the invoice', async () => {
    server.use(http.get(api('/api/invoices/inv-1'), () => HttpResponse.json(issued)));
    renderRoutes('/invoices/inv-1', { user: administrator() });

    const card = (await screen.findByText('Pagesa e faturës')).closest('.ant-card') as HTMLElement;
    expect(within(card).getByText('Pjesërisht e paguar')).toBeInTheDocument();
    expect(within(card).getByText(formatAmount(50, 'EUR'))).toBeInTheDocument();
    expect(within(card).getByText(formatAmount(200.5, 'EUR'))).toBeInTheDocument();
    expect(within(card).getByRole('link', { name: 'Regjistro pagesë' })).toHaveAttribute('href', '/payments/new?invoiceId=inv-1&invoiceNumber=INV-2026-00001');
    expect(within(card).getByRole('link', { name: 'Pagesat e kësaj fature' })).toHaveAttribute('href', '/payments?invoiceId=inv-1&invoiceNumber=INV-2026-00001');
  });

  it('shows only the status without Prices.View and nothing without Payments.View', async () => {
    server.use(http.get(api('/api/invoices/inv-1'), () => HttpResponse.json({ ...without(issued, 'total'), payment: { status: 'Paid' } })));
    const first = renderRoutes('/invoices/inv-1', { user: user('Invoices.View', 'Payments.View', 'Payments.Manage') });

    const card = (await screen.findByText('Pagesa e faturës')).closest('.ant-card') as HTMLElement;
    expect(within(card).getByText('E paguar')).toBeInTheDocument();
    expect(within(card).getAllByText(i18n.t('catalog.prices.hidden'))).toHaveLength(2);
    expect(within(card).queryByRole('link', { name: 'Regjistro pagesë' })).not.toBeInTheDocument();
    first.unmount();

    server.use(http.get(api('/api/invoices/inv-1'), () => HttpResponse.json({ ...issued, payment: undefined })));
    renderRoutes('/invoices/inv-1', { user: user('Invoices.View', 'Prices.View') });
    expect(await screen.findByRole('heading', { name: 'Fatura INV-2026-00001' })).toBeInTheDocument();
    expect(screen.queryByText('Pagesa e faturës')).not.toBeInTheDocument();
  });

  it('fetches the invoice again after a successful issue, so its payment state appears without a manual reload', async () => {
    const draft: Invoice = { ...without(issued, 'payment'), number: null, status: 'Draft', issueDate: null, issuedAt: null, version: 7 };
    const state: { current: Invoice } = { current: draft };
    let loads = 0;
    server.use(
      http.get(api('/api/invoices/inv-1'), () => {
        loads += 1;
        return HttpResponse.json(state.current);
      }),
      http.post(api('/api/invoices/inv-1/issue'), () => {
        state.current = { ...issued, payment: { status: 'Unpaid', paidAmount: 0, outstandingAmount: 250.5 } };
        // Like the API: the issue response carries no payment state.
        return HttpResponse.json(without(issued, 'payment'));
      }),
    );
    renderRoutes('/invoices/inv-1', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: i18n.t('invoices.issue.action') }));
    await userEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: named(i18n.t('invoices.issue.confirm')) }));

    const card = (await screen.findByText('Pagesa e faturës')).closest('.ant-card') as HTMLElement;
    expect(await within(card).findByText('E papaguar')).toBeInTheDocument();
    expect(within(card).getByText(formatAmount(250.5, 'EUR'))).toBeInTheDocument();
    expect(within(card).queryByText(/shfaqet pas ringarkimit/u)).not.toBeInTheDocument();
    expect(loads).toBe(2);
  });

  it('offers no payment for a paid invoice', async () => {
    server.use(http.get(api('/api/invoices/inv-1'), () => HttpResponse.json({ ...issued, payment: { status: 'Paid', paidAmount: 250.5, outstandingAmount: 0 } })));
    renderRoutes('/invoices/inv-1', { user: administrator() });
    const card = (await screen.findByText('Pagesa e faturës')).closest('.ant-card') as HTMLElement;
    expect(within(card).getByText('E paguar')).toBeInTheDocument();
    expect(within(card).queryByRole('link', { name: 'Regjistro pagesë' })).not.toBeInTheDocument();
  });

  it('refuses to cancel an invoice with active payments and points to them', async () => {
    let posts = 0;
    server.use(
      http.get(api('/api/invoices/inv-1'), () => HttpResponse.json(issued)),
      http.post(api('/api/invoices/inv-1/cancel'), () => {
        posts += 1;
        return problem(409, 'invoice_has_active_payments');
      }),
    );
    renderRoutes('/invoices/inv-1', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: 'Anulo faturën' }));
    await userEvent.type(screen.getByLabelText('Arsyeja e anulimit'), 'Gabim');
    await userEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: named('Anulo faturën') }));

    const alert = await screen.findByText('Fatura ka pagesa aktive; kthe pagesat para anulimit.');
    const box = alert.closest('[role="alert"]') as HTMLElement;
    expect(within(box).getByRole('link', { name: 'Pagesat e kësaj fature' })).toHaveAttribute('href', '/payments?invoiceId=inv-1&invoiceNumber=INV-2026-00001');
    await sleep(50);
    expect(posts).toBe(1);
  });

  it('shows the payment status in the invoice list with Payments.View only', async () => {
    const row: InvoiceSummary = {
      id: 'inv-1',
      number: 'INV-2026-00001',
      status: 'Issued',
      kind: 'Direct',
      customer: { id: 'c-1', name: 'Klinika Dent' },
      currency: 'EUR',
      issueDate: '2026-12-18',
      orderCount: 0,
      itemCount: 1,
      total: 250.5,
      createdAt: '2026-12-17T08:00:00Z',
      payment: { status: 'Unpaid', paidAmount: 0, outstandingAmount: 250.5 },
    };
    server.use(http.get(api('/api/invoices'), () => HttpResponse.json(paged([row]))), http.get(api('/api/customers'), () => HttpResponse.json(paged(customers))));
    const first = renderRoutes('/invoices', { user: administrator() });
    expect(await screen.findByText('E papaguar')).toBeInTheDocument();
    first.unmount();

    server.use(http.get(api('/api/invoices'), () => HttpResponse.json(paged([without(row, 'payment')]))));
    renderRoutes('/invoices', { user: allBut('Payments.View') });
    expect(await screen.findByRole('link', { name: 'INV-2026-00001' })).toBeInTheDocument();
    expect(screen.queryByRole('columnheader', { name: 'Pagesa' })).not.toBeInTheDocument();
  });
});

describe('customer balance', () => {
  const routes = (customer: { id: string; name: string }) => [{ element: <RequireAuth />, children: [{ path: '/balance', element: <CustomerBalanceCard customer={customer} /> }] }];

  it('shows invoiced, paid and outstanding amounts separately for ALL and EUR, as the API returns them', async () => {
    const balance: CustomerBalance = {
      customerId: 'c-1',
      balances: [
        { currency: 'ALL', invoicedAmount: 30000, paidAmount: 12000, outstandingAmount: 18000, issuedInvoiceCount: 3, openInvoiceCount: 2 },
        { currency: 'EUR', invoicedAmount: 250.5, paidAmount: 50, outstandingAmount: 200.5, issuedInvoiceCount: 1, openInvoiceCount: 1 },
      ],
    };
    const requests: URL[] = [];
    server.use(
      http.get(api('/api/payments/balances'), ({ request }) => {
        requests.push(new URL(request.url));
        return HttpResponse.json(balance);
      }),
    );
    renderRoutes('/balance', { routes: routes({ id: 'c-1', name: 'Klinika Dent' }), user: administrator() });

    const all = await screen.findByRole('region', { name: 'Në ALL' });
    const eur = screen.getByRole('region', { name: 'Në EUR' });
    expect(within(all).getByText(formatAmount(30000, 'ALL'))).toBeInTheDocument();
    expect(within(all).getByText(formatAmount(12000, 'ALL'))).toBeInTheDocument();
    expect(within(all).getByText(formatAmount(18000, 'ALL'))).toBeInTheDocument();
    expect(within(all).getByText('3 të lëshuara, 2 me detyrim')).toBeInTheDocument();
    expect(within(eur).getByText(formatAmount(200.5, 'EUR'))).toBeInTheDocument();
    // Never a mixed total: every amount sits in its own currency.
    expect(within(all).queryByText(/EUR/u)).not.toBeInTheDocument();
    expect(within(eur).queryByText(/ALL/u)).not.toBeInTheDocument();
    expect(requests[0]?.searchParams.get('customerId')).toBe('c-1');
    expect(screen.getByRole('link', { name: 'Pagesat e klientit' })).toHaveAttribute('href', '/payments?customerId=c-1&customerName=Klinika+Dent');
  });

  it('says when the customer has no issued invoices', async () => {
    server.use(http.get(api('/api/payments/balances'), () => HttpResponse.json({ customerId: 'c-1', balances: [] })));
    renderRoutes('/balance', { routes: routes({ id: 'c-1', name: 'Klinika Dent' }), user: administrator() });
    expect(await screen.findByText('Klienti nuk ka fatura të lëshuara.')).toBeInTheDocument();
  });
});

describe('payment rules', () => {
  it('derives the payment total exactly from the allocations', () => {
    expect(paymentTotal([{ text: '0.1', outstanding: 1 }, { text: '0,2', outstanding: 1 }], 'EUR')).toBe(0.3);
    expect(paymentTotal([{ text: '999999999999.99', outstanding: 999999999999.99 }], 'EUR')).toBe(999999999999.99);
    expect(paymentTotal([{ text: '1500', outstanding: 2000 }, { text: '1', outstanding: 2000 }], 'ALL')).toBe(1501);
    expect(paymentTotal([], 'EUR')).toBeUndefined();
    expect(paymentTotal([{ text: '1', outstanding: 1 }, { text: '', outstanding: 1 }], 'EUR')).toBeUndefined();
  });

  it('flags missing, non-positive, mis-scaled and excessive allocations', () => {
    expect(allocationProblem('', 'EUR', 10)).toBe('required');
    expect(allocationProblem('0', 'EUR', 10)).toBe('positive');
    expect(allocationProblem('1.5', 'ALL', 10)).toBe('scale');
    expect(allocationProblem('10.01', 'EUR', 10)).toBe('exceeds');
    expect(allocationProblem('-1', 'EUR', 10)).toBe('negative');
    expect(allocationProblem('abc', 'EUR', 10)).toBe('format');
    expect(allocationProblem('10', 'EUR', 10)).toBeUndefined();
  });
});
