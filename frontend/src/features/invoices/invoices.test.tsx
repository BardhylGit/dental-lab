import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import i18n from 'i18next';
import { http, HttpResponse, delay } from 'msw';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ApiError } from '../../shared/api/apiError';
import { describeError } from '../../shared/ui/errorMessages';
import { administrator, api, meHandler, problem, testUser } from '../../test/api';
import { renderRoutes } from '../../test/render';
import { server } from '../../test/server';
import { describeChanges } from '../audit/AuditPage';
import { currentUserKey } from '../auth/authApi';
import { permissionCatalog, type Permission } from '../auth/permissions';
import { formatAmount as format } from '../catalog/money';
import type { Order, PricePreviewItem } from '../orders/ordersApi';
import type { EligibleOrder, Invoice, InvoiceSummary } from './invoicesApi';

/** The displayed amount as Testing Library reads it (Intl groups with a non-breaking space). */
const formatAmount = (...args: Parameters<typeof format>) => format(...args).replace(/\s/gu, ' ');

const allBut = (...excluded: Permission[]) => administrator({ permissions: permissionCatalog.filter((permission) => !excluded.includes(permission)) });
const user = (...permissions: Permission[]) => testUser({ permissions });

const prices = (unitPrice: number, quantity: number) => ({ standardPrice: unitPrice, suggestedPrice: unitPrice, unitPrice, priceSource: 'Standard' as const, lineTotal: unitPrice * quantity });

/** A consolidated draft of two orders (lines copied from the orders' snapshots). */
const draft: Invoice = {
  id: 'inv-1',
  number: null,
  status: 'Draft',
  kind: 'Orders',
  customer: { id: 'c-1', name: 'Klinika Dent' },
  dentist: null,
  patientReference: null,
  currency: 'EUR',
  issueDate: null,
  notes: null,
  orders: [
    { id: 'o-1', number: 'ORD-2026-00001' },
    { id: 'o-2', number: 'ORD-2026-00002' },
  ],
  items: [
    {
      id: 'ii-1',
      lineNumber: 1,
      sourceOrder: { id: 'o-1', number: 'ORD-2026-00001' },
      sourceOrderItemId: 'oi-1',
      productId: 'p-1',
      productCode: 'ZR-01',
      productName: 'Kurorë zirkoni',
      productUnit: 'copë',
      quantity: 2,
      prices: prices(100, 2),
    },
    {
      id: 'ii-2',
      lineNumber: 2,
      sourceOrder: { id: 'o-2', number: 'ORD-2026-00002' },
      sourceOrderItemId: 'oi-2',
      productId: 'p-2',
      productCode: 'MOD-1',
      productName: 'Model studimi',
      productUnit: 'copë',
      quantity: 1,
      prices: prices(50.5, 1),
    },
  ],
  total: 250.5,
  createdAt: '2026-12-17T08:00:00Z',
  updatedAt: '2026-12-17T08:00:00Z',
  issuedAt: null,
  version: 7,
};

const issued: Invoice = { ...draft, number: 'INV-2026-00001', status: 'Issued', issueDate: '2026-12-18', issuedAt: '2026-12-18T09:00:00Z', version: 8 };

const directDraft: Invoice = {
  ...draft,
  id: 'inv-2',
  kind: 'Direct',
  dentist: { id: 'd-1', name: 'Dr. Elira' },
  patientReference: 'AB-12',
  orders: [],
  items: [{ ...draft.items[0]!, sourceOrder: null, sourceOrderItemId: null }],
  total: 200,
};

/** The invoice as the API returns it without Prices.View: no amounts at all. */
function withoutPrices(value: Invoice): Invoice {
  const copy: { -readonly [K in keyof Invoice]: Invoice[K] } = { ...value };
  delete copy.total;
  copy.items = value.items.map((item) => {
    const line: { -readonly [K in keyof typeof item]: (typeof item)[K] } = { ...item };
    delete line.prices;
    return line;
  });
  return copy;
}

const summary = (value: Invoice): InvoiceSummary => ({
  id: value.id,
  number: value.number,
  status: value.status,
  kind: value.kind,
  customer: value.customer,
  currency: value.currency,
  issueDate: value.issueDate,
  orderCount: value.orders.length,
  itemCount: value.items.length,
  ...(value.total === undefined ? {} : { total: value.total }),
  createdAt: value.createdAt,
});

const baseOrder: Order = {
  id: 'o-1',
  number: 'ORD-2026-00001',
  customer: { id: 'c-1', name: 'Klinika Dent' },
  dentist: null,
  patientReference: null,
  receivedDate: '2026-12-01',
  dueDate: null,
  notes: null,
  currency: 'EUR',
  status: 'Ready',
  items: [],
  assignees: [],
  total: 100.1,
  createdAt: '2026-12-01T08:00:00Z',
  updatedAt: '2026-12-01T08:00:00Z',
  version: 2,
  sourceQuotation: null,
  invoiced: false,
  activeInvoice: null,
};

const eligibleOrder = (index: number, overrides: Partial<EligibleOrder> = {}): EligibleOrder => ({
  id: `o-${index}`,
  number: `ORD-2026-${String(index).padStart(5, '0')}`,
  customer: { id: 'c-1', name: 'Klinika Dent' },
  status: 'Delivered',
  receivedDate: '2026-12-01',
  currency: 'EUR',
  itemCount: 1,
  total: 10,
  ...overrides,
});

/** Eleven Klinika Dent EUR orders (two pages of ten) and one Studio Smile ALL order on the first page. */
const eligibleOrders: EligibleOrder[] = [
  eligibleOrder(1, { total: 100.1 }),
  eligibleOrder(90, { customer: { id: 'c-2', name: 'Studio Smile' }, currency: 'ALL', total: 5000 }),
  ...Array.from({ length: 9 }, (_, index) => eligibleOrder(index + 2)),
  eligibleOrder(11, { total: 0.2 }),
];

const customers = [
  { id: 'c-1', name: 'Klinika Dent', businessIdentifier: null, phone: null, email: null, defaultCurrency: 'EUR', isActive: true, dentistCount: 1 },
  { id: 'c-2', name: 'Studio Smile', businessIdentifier: null, phone: null, email: null, defaultCurrency: 'ALL', isActive: true, dentistCount: 0 },
];

const products = [
  { id: 'p-1', code: 'ZR-01', name: 'Kurorë zirkoni', unit: 'copë', category: null, isActive: true, version: 1 },
  { id: 'p-2', code: 'MOD-1', name: 'Model studimi', unit: 'copë', category: null, isActive: true, version: 1 },
];

const previews: Record<string, PricePreviewItem> = {
  'p-1': { productId: 'p-1', standardPrice: 120, suggestedPrice: 120, source: 'Standard' },
  'p-2': { productId: 'p-2', standardPrice: null, suggestedPrice: null, source: null },
};

const paged = <T,>(items: T[]) => ({ items, page: 1, pageSize: 20, totalCount: items.length });

/** Lookups and the server-side filtered, paged eligible orders; only the invoice price preview is handled. */
function lookups(requests: { eligible: URL[]; preview: URL[] } = { eligible: [], preview: [] }) {
  return [
    http.get(api('/api/customers'), () => HttpResponse.json(paged(customers))),
    http.get(api('/api/customers/c-1/dentists'), () =>
      HttpResponse.json([{ id: 'd-1', customerId: 'c-1', fullName: 'Dr. Elira', phone: null, email: null, isActive: true, version: 1 }]),
    ),
    http.get(api('/api/products'), () => HttpResponse.json(paged(products))),
    http.get(api('/api/orders/:orderId/attachments'), () => HttpResponse.json([])),
    http.get(api('/api/invoices/price-preview'), ({ request }) => {
      const url = new URL(request.url);
      requests.preview.push(url);
      return HttpResponse.json(url.searchParams.getAll('productIds').map((id) => previews[id]).filter(Boolean));
    }),
    http.get(api('/api/invoices/eligible-orders'), ({ request }) => {
      const url = new URL(request.url);
      requests.eligible.push(url);
      const customerId = url.searchParams.get('customerId');
      const currency = url.searchParams.get('currency');
      const page = Number(url.searchParams.get('page'));
      const pageSize = Number(url.searchParams.get('pageSize'));
      const matching = eligibleOrders.filter((order) => (customerId === null || order.customer.id === customerId) && (currency === null || order.currency === currency));
      return HttpResponse.json({ items: matching.slice((page - 1) * pageSize, page * pageSize), page, pageSize, totalCount: matching.length });
    }),
  ];
}

/** `GET /api/invoices/:id` answering with the current value (tests change it as the server would). */
function detail(state: { current: Invoice }) {
  return http.get(api(`/api/invoices/${state.current.id}`), () => HttpResponse.json(state.current));
}

/** A button's exact name; Ant Design keeps its (animated) loading icon in jsdom once a request ran. */
const named = (label: string) => new RegExp(`^(loading )?${label}$`, 'u');

async function choose(label: string | HTMLElement, option: string) {
  await userEvent.click(typeof label === 'string' ? screen.getByLabelText(label) : label);
  const options = await screen.findAllByTitle(option);
  await userEvent.click(options[options.length - 1]!);
}

const sleep = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));

interface Captured {
  bodies: unknown[];
  keys: (string | null)[];
}

/** A POST handler answering with each response in turn (the last one repeats). */
function capture(path: string, captured: Captured, ...responses: (() => Response | Promise<Response>)[]) {
  return http.post(api(path), async ({ request }) => {
    captured.bodies.push(await request.json());
    captured.keys.push(request.headers.get('Idempotency-Key'));
    return responses[Math.min(captured.bodies.length - 1, responses.length - 1)]!();
  });
}

// jsdom has no object URLs.
const createObjectURL = vi.fn<(blob: Blob) => string>(() => 'blob:invoice');
const revokeObjectURL = vi.fn<(url: string) => void>();

beforeEach(() => {
  createObjectURL.mockClear();
  revokeObjectURL.mockClear();
  URL.createObjectURL = createObjectURL;
  URL.revokeObjectURL = revokeObjectURL;
});

afterEach(() => {
  vi.restoreAllMocks();
});

describe('invoice navigation', () => {
  it('shows "Faturat" only with Invoices.View, and guards every invoice route by permission', async () => {
    server.use(http.get(api('/api/invoices'), () => HttpResponse.json(paged([summary(withoutPrices(draft))]))));
    const first = renderRoutes('/invoices', { user: user('Invoices.View') });
    expect(await screen.findByRole('heading', { name: 'Faturat' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Faturat' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Faturë e re/u })).not.toBeInTheDocument();
    first.unmount();

    const second = renderRoutes('/invoices', { user: user('Orders.View') });
    expect(await screen.findByText('Nuk keni akses')).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Faturat' })).not.toBeInTheDocument();
    second.unmount();

    const third = renderRoutes('/invoices/new', { user: user('Invoices.View', 'Prices.View', 'Orders.View') });
    expect(await screen.findByText('Nuk keni akses')).toBeInTheDocument();
    third.unmount();

    renderRoutes('/invoices/inv-1', { user: user('Invoices.Create', 'Prices.View') });
    expect(await screen.findByText('Nuk keni akses')).toBeInTheDocument();
  });
});

describe('invoice list', () => {
  it('lists kinds and totals per currency, marks it non-fiscal, and filters and pages on the server', async () => {
    const requests: URL[] = [];
    const direct = { ...summary(directDraft), id: 'inv-2', currency: 'ALL' as const, total: 0 };
    const individual = { ...summary(issued), id: 'inv-3', number: 'INV-2026-00002', orderCount: 1 };
    server.use(
      ...lookups(),
      http.get(api('/api/invoices'), ({ request }) => {
        const url = new URL(request.url);
        requests.push(url);
        return HttpResponse.json({ items: [summary(draft), direct, individual], page: Number(url.searchParams.get('page')), pageSize: 20, totalCount: 45 });
      }),
    );
    renderRoutes('/invoices', { user: administrator() });

    expect(await screen.findByText('Faturat e këtij sistemi janë dokumente jofiskale.')).toBeInTheDocument();
    const draftRow = (await screen.findAllByRole('link', { name: 'Draft (pa numër)' }))[0]!.closest('tr')!;
    expect(within(draftRow).getByText('E përmbledhur (disa porosi)')).toBeInTheDocument();
    expect(within(draftRow).getByText(formatAmount(250.5, 'EUR'))).toBeInTheDocument();
    const directRow = screen.getAllByRole('link', { name: 'Draft (pa numër)' })[1]!.closest('tr')!;
    expect(within(directRow).getByText('Direkte')).toBeInTheDocument();
    // A real 0 is shown as 0 in its own currency.
    expect(within(directRow).getByText('0 ALL')).toBeInTheDocument();
    const individualRow = screen.getByRole('link', { name: 'INV-2026-00002' }).closest('tr')!;
    expect(within(individualRow).getByText('Individuale (një porosi)')).toBeInTheDocument();
    expect(within(individualRow).getByText('18.12.2026')).toBeInTheDocument();
    // Patient references are not listed.
    expect(screen.queryByText('AB-12')).not.toBeInTheDocument();
    expect(requests.at(-1)?.search).toBe('?page=1&pageSize=20');

    await userEvent.click(within(screen.getByRole('listitem', { name: '2' })).getByText('2'));
    await waitFor(() => expect(requests.at(-1)?.searchParams.get('page')).toBe('2'));
    await userEvent.type(screen.getByLabelText('Kërko sipas numrit, klientit ose porosisë'), 'INV{Enter}');
    await waitFor(() => expect(requests.at(-1)?.searchParams.get('search')).toBe('INV'));
    expect(requests.at(-1)?.searchParams.get('page')).toBe('1');
    await choose('Statusi', 'Lëshuar');
    await waitFor(() => expect(requests.at(-1)?.searchParams.get('status')).toBe('Issued'));
    await choose('Lloji', 'Nga porositë');
    await waitFor(() => expect(requests.at(-1)?.searchParams.get('kind')).toBe('Orders'));
    await choose('Monedha', 'EUR (euro)');
    await waitFor(() => expect(requests.at(-1)?.searchParams.get('currency')).toBe('EUR'));
    fireEvent.change(screen.getByLabelText('Lëshuar nga data'), { target: { value: '2026-12-01' } });
    await waitFor(() => expect(requests.at(-1)?.searchParams.get('issueDateFrom')).toBe('2026-12-01'));
  });

  it('omits totals (never 0) without Prices.View', async () => {
    server.use(http.get(api('/api/invoices'), () => HttpResponse.json(paged([summary(withoutPrices(issued))]))));
    renderRoutes('/invoices', { user: user('Invoices.View') });

    const row = (await screen.findByRole('link', { name: 'INV-2026-00001' })).closest('tr')!;
    expect(within(row).getByText('EUR')).toBeInTheDocument();
    expect(screen.queryByText('Totali')).not.toBeInTheDocument();
    expect(within(row).queryByText(/250|0,00/u)).not.toBeInTheDocument();
  });
});

describe('invoice creation from orders', () => {
  it('keeps the selection across pages, locks customer and currency, previews the exact total and creates once', async () => {
    const requests = { eligible: [] as URL[], preview: [] as URL[] };
    const captured: Captured = { bodies: [], keys: [] };
    const state = { current: draft };
    server.use(
      ...lookups(requests),
      capture('/api/invoices/from-orders', captured, async () => {
        await delay(50);
        return HttpResponse.json(draft, { status: 201 });
      }),
      detail(state),
    );
    renderRoutes('/invoices/new', { user: administrator() });

    expect(await screen.findByRole('heading', { name: 'Faturë e re' })).toBeInTheDocument();
    expect(await screen.findByText('ORD-2026-00090')).toBeInTheDocument();
    expect(requests.eligible.at(-1)?.search).toBe('?page=1&pageSize=10');

    await userEvent.click(screen.getByLabelText('Zgjidh porosinë ORD-2026-00001'));
    // The first order fixes customer and currency: the list is filtered on the server.
    await waitFor(() => expect(requests.eligible.at(-1)?.searchParams.get('customerId')).toBe('c-1'));
    expect(requests.eligible.at(-1)?.searchParams.get('currency')).toBe('EUR');
    expect(await screen.findByText('Lista kufizohet te klienti Klinika Dent dhe monedha EUR e porosive të zgjedhura.')).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByText('ORD-2026-00090')).not.toBeInTheDocument());
    expect(screen.queryByLabelText('Klienti')).not.toBeInTheDocument();

    // Page 2: the selection of page 1 stays.
    await userEvent.click(within(screen.getByRole('listitem', { name: '2' })).getByText('2'));
    await waitFor(() => expect(requests.eligible.at(-1)?.searchParams.get('page')).toBe('2'));
    await userEvent.click(await screen.findByLabelText('Zgjidh porosinë ORD-2026-00011'));
    expect(await screen.findByText('Porositë e zgjedhura (2 nga maksimumi 50)')).toBeInTheDocument();
    const selected = screen.getByRole('list', { name: 'Porositë e zgjedhura' });
    expect(within(selected).getByText('ORD-2026-00001')).toBeInTheDocument();
    expect(within(selected).getByText('ORD-2026-00011')).toBeInTheDocument();
    expect(screen.getByText('E përmbledhur (disa porosi)')).toBeInTheDocument();
    // 100.10 + 0.20, exactly (no binary floating-point error).
    expect(screen.getByText(formatAmount(100.3, 'EUR'))).toBeInTheDocument();
    expect(screen.getByText(/vetëm për orientim/u)).toBeInTheDocument();

    const save = screen.getByRole('button', { name: named('Ruaj draftin') });
    await userEvent.click(save);
    // A second click while the request is in flight sends nothing.
    fireEvent.click(save);
    expect(await screen.findByRole('heading', { name: 'Faturë draft' })).toBeInTheDocument();
    expect(captured.bodies).toEqual([{ orderIds: ['o-1', 'o-11'], notes: null }]);
    expect(captured.keys[0]).toBeNull();
  });

  it('preselects an order from its details page and explains when it cannot be invoiced now', async () => {
    let current: Order = baseOrder;
    server.use(...lookups(), http.get(api('/api/orders/o-1'), () => HttpResponse.json(current)));
    const first = renderRoutes('/orders/o-1', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: 'Krijo faturë' }));
    expect(await screen.findByRole('heading', { name: 'Faturë e re' })).toBeInTheDocument();
    const selected = await screen.findByRole('list', { name: 'Porositë e zgjedhura' });
    expect(within(selected).getByText('ORD-2026-00001')).toBeInTheDocument();
    expect(screen.getByText('Individuale (një porosi)')).toBeInTheDocument();
    first.unmount();

    current = { ...baseOrder, invoiced: true };
    renderRoutes('/invoices/new?mode=orders&orderId=o-1', { user: administrator() });
    expect(await screen.findByText(/Porosia ORD-2026-00001 nuk mund të faturohet tani/u)).toBeInTheDocument();
    expect(screen.getByText('Nuk është zgjedhur asnjë porosi.')).toBeInTheDocument();
  });

  it('never retries an uncertain creation automatically and asks before saving again', async () => {
    const captured: Captured = { bodies: [], keys: [] };
    server.use(...lookups(), capture('/api/invoices/from-orders', captured, () => problem(500, 'internal_error')));
    renderRoutes('/invoices/new?mode=orders', { user: administrator() });

    await userEvent.click(await screen.findByLabelText('Zgjidh porosinë ORD-2026-00001'));
    await userEvent.click(screen.getByRole('button', { name: named('Ruaj draftin') }));
    expect(await screen.findByText('Nuk dihet nëse fatura u krijua')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Kontrollo listën e faturave' })).toHaveAttribute('href', '/invoices');
    await sleep(200);
    expect(captured.bodies).toHaveLength(1);

    await userEvent.click(screen.getByRole('button', { name: named('Ruaj draftin') }));
    expect(await screen.findByText('Të ruhet përsëri?')).toBeInTheDocument();
    expect(captured.bodies).toHaveLength(1);
    await userEvent.click(screen.getByRole('button', { name: 'Ruaj përsëri' }));
    await waitFor(() => expect(captured.bodies).toHaveLength(2));
  });

  it('explains an order invoiced meanwhile without an uncertain-outcome warning', async () => {
    server.use(...lookups(), http.post(api('/api/invoices/from-orders'), () => problem(409, 'invoice_order_already_invoiced')));
    renderRoutes('/invoices/new?mode=orders', { user: administrator() });

    await userEvent.click(await screen.findByLabelText('Zgjidh porosinë ORD-2026-00001'));
    await userEvent.click(screen.getByRole('button', { name: named('Ruaj draftin') }));
    expect(await screen.findByText(describeError(new ApiError({ kind: 'http', status: 409, code: 'invoice_order_already_invoiced' }), i18n.t))).toBeInTheDocument();
    expect(screen.queryByText('Nuk dihet nëse fatura u krijua')).not.toBeInTheDocument();
  });

  it('explains which permissions a mode needs', async () => {
    server.use(...lookups());
    renderRoutes('/invoices/new', { user: user('Invoices.View', 'Invoices.Create', 'Prices.View', 'Customers.View', 'Products.View') });
    // Without Orders.View the form opens in direct mode; the order mode explains what is missing.
    expect(await screen.findByText(/^Faturë pa porosi/u)).toBeInTheDocument();
    await userEvent.click(screen.getByText('Nga porositë'));
    expect(await screen.findByText(/nevojiten edhe këto leje/u)).toBeInTheDocument();
  });
});

describe('direct invoice creation', () => {
  it('creates a direct draft priced by the invoice preview, without teeth, arch or shade', async () => {
    const requests = { eligible: [] as URL[], preview: [] as URL[] };
    const captured: Captured = { bodies: [], keys: [] };
    server.use(...lookups(requests), capture('/api/invoices', captured, () => HttpResponse.json(directDraft, { status: 201 })), detail({ current: directDraft }));
    renderRoutes('/invoices/new?mode=direct', { user: user('Invoices.View', 'Invoices.Create', 'Prices.View', 'Customers.View', 'Products.View') });

    expect(await screen.findByText(/^Faturë pa porosi/u)).toBeInTheDocument();
    await choose('Klienti', 'Klinika Dent');
    await choose('Produkti', 'ZR-01 · Kurorë zirkoni');
    expect((await screen.findAllByText(formatAmount(120, 'EUR'))).length).toBeGreaterThanOrEqual(1);
    expect(requests.preview.at(-1)?.searchParams.get('currency')).toBe('EUR');
    expect(requests.preview.at(-1)?.searchParams.getAll('productIds')).toEqual(['p-1']);
    expect(screen.queryByRole('button', { name: 'Dhëmbi 11' })).not.toBeInTheDocument();
    expect(screen.queryByLabelText('Ngjyra')).not.toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: named('Ruaj draftin') }));
    expect(await screen.findByRole('heading', { name: 'Faturë draft' })).toBeInTheDocument();
    expect(captured.bodies).toEqual([
      { customerId: 'c-1', dentistId: null, currency: 'EUR', patientReference: null, notes: null, items: [{ productId: 'p-1', quantity: 1, unitPrice: null }] },
    ]);
  });

  it('shows a missing price without Prices.Override with invoice wording and no manual input', async () => {
    server.use(...lookups());
    renderRoutes('/invoices/new?mode=direct', { user: allBut('Prices.Override') });

    await choose(await screen.findByLabelText('Klienti'), 'Klinika Dent');
    await choose('Produkti', 'MOD-1 · Model studimi');
    expect(await screen.findByText('Pa çmim: fatura nuk mund të ruhet pa një çmim të konfiguruar.')).toBeInTheDocument();
    expect(screen.queryByLabelText('Çmim manual')).not.toBeInTheDocument();
  });
});

describe('invoice details and editing', () => {
  it('shows order links, source orders, stored amounts and the non-fiscal note; order lines are not editable', async () => {
    server.use(...lookups(), detail({ current: draft }));
    renderRoutes('/invoices/inv-1', { user: administrator() });

    expect(await screen.findByRole('heading', { name: 'Faturë draft' })).toBeInTheDocument();
    expect(screen.getByText('Faturat e këtij sistemi janë dokumente jofiskale.')).toBeInTheDocument();
    expect(screen.getAllByRole('link', { name: 'ORD-2026-00001' })[0]).toHaveAttribute('href', '/orders/o-1');
    expect(screen.getAllByText(formatAmount(250.5, 'EUR')).length).toBeGreaterThanOrEqual(1);
    expect(screen.getByText(/Rreshtat janë kopje të porosive/u)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Ndrysho rreshtat/u })).not.toBeInTheDocument();
    // No dentist or patient fields on order invoices (they stay on the orders).
    expect(screen.queryByText('Referenca e pacientit')).not.toBeInTheDocument();
  });

  it('edits direct lines keeping stored snapshots, with the version shown, and offers no editing once issued', async () => {
    const state = { current: directDraft };
    const bodies: unknown[] = [];
    server.use(
      ...lookups(),
      detail(state),
      http.put(api('/api/invoices/inv-2/items'), async ({ request }) => {
        bodies.push(await request.json());
        state.current = { ...directDraft, version: 8 };
        return HttpResponse.json(state.current);
      }),
    );
    const first = renderRoutes('/invoices/inv-2', { user: administrator() });

    expect(await screen.findByText('AB-12')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: /Ndrysho rreshtat/u }));
    expect(screen.getByText('Çmimi i ruajtur:')).toBeInTheDocument();
    const quantity = screen.getByLabelText('Sasia');
    await userEvent.clear(quantity);
    await userEvent.type(quantity, '3');
    await userEvent.click(screen.getByRole('button', { name: named('Ruaj') }));
    await waitFor(() => expect(bodies).toHaveLength(1));
    expect(bodies[0]).toEqual({ items: [{ id: 'ii-1', productId: 'p-1', quantity: 3, unitPrice: null }], version: 7 });
    first.unmount();

    state.current = { ...directDraft, number: 'INV-2026-00003', status: 'Issued', issueDate: '2026-12-18' };
    renderRoutes('/invoices/inv-2', { user: administrator() });
    expect(await screen.findByRole('heading', { name: 'Fatura INV-2026-00003' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Ndrysho të dhënat/u })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Ndrysho rreshtat/u })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Lësho faturën' })).not.toBeInTheDocument();
  });

  it('after a conflict reloads the notes editor only after a warning', async () => {
    const state = { current: draft };
    const bodies: unknown[] = [];
    let conflict = true;
    server.use(
      ...lookups(),
      detail(state),
      http.put(api('/api/invoices/inv-1'), async ({ request }) => {
        const body = (await request.json()) as { notes: string | null };
        bodies.push(body);
        if (conflict) {
          conflict = false;
          state.current = { ...draft, notes: 'Nga dikush tjetër', version: 9 };
          return problem(409, 'concurrency_conflict');
        }

        state.current = { ...state.current, notes: body.notes, version: 10 };
        return HttpResponse.json(state.current);
      }),
    );
    renderRoutes('/invoices/inv-1', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: /Ndrysho të dhënat/u }));
    await userEvent.type(screen.getByLabelText('Shënime (opsionale)'), 'Imi');
    await userEvent.click(screen.getByRole('button', { name: named('Ruaj') }));
    expect(await screen.findByText(/Fatura është ndryshuar ndërkohë/u)).toBeInTheDocument();
    expect(bodies[0]).toEqual({ dentistId: null, patientReference: null, notes: 'Imi', version: 7 });

    await userEvent.click(within(screen.getByRole('alert')).getByRole('button', { name: 'Ringarko' }));
    expect(await screen.findByText('Të ringarkohet fatura?')).toBeInTheDocument();
    const confirm = screen.getAllByRole('button', { name: 'Ringarko' });
    await userEvent.click(confirm[confirm.length - 1]!);
    await waitFor(() => expect(screen.getByLabelText('Shënime (opsionale)')).toHaveValue('Nga dikush tjetër'));
    await userEvent.click(screen.getByRole('button', { name: named('Ruaj') }));
    await waitFor(() => expect(bodies).toHaveLength(2));
    expect(bodies[1]).toMatchObject({ notes: 'Nga dikush tjetër', version: 9 });
  });
});

describe('invoice issuance', () => {
  it('confirms, ignores a double click and retries an uncertain issue only explicitly with the same key and version', async () => {
    const captured: Captured = { bodies: [], keys: [] };
    const state = { current: draft };
    server.use(
      ...lookups(),
      detail(state),
      capture(
        '/api/invoices/inv-1/issue',
        captured,
        async () => {
          await delay(50);
          return problem(500, 'internal_error');
        },
        () => {
          state.current = issued;
          return HttpResponse.json(issued);
        },
      ),
    );
    renderRoutes('/invoices/inv-1', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: 'Lësho faturën' }));
    expect(await screen.findByText(/INV-VVVV-NNNNN/u)).toBeInTheDocument();
    expect(screen.getByText(/porositë lirohen vetëm nëse fatura anulohet/u)).toBeInTheDocument();
    const confirm = screen.getByRole('button', { name: named('Lësho') });
    await userEvent.click(confirm);
    fireEvent.click(confirm);

    expect(await screen.findByText('Nuk dihet nëse fatura u lëshua')).toBeInTheDocument();
    await sleep(200);
    expect(captured.bodies).toHaveLength(1);
    expect(screen.getByRole('button', { name: 'Lësho faturën' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Anulo faturën' })).toBeDisabled();

    await userEvent.click(screen.getByRole('button', { name: 'Provo përsëri të njëjtin lëshim' }));
    expect(await screen.findByRole('heading', { name: 'Fatura INV-2026-00001' })).toBeInTheDocument();
    expect(captured.bodies).toEqual([{ version: 7 }, { version: 7 }]);
    expect(captured.keys[0]).toMatch(/^[0-9a-f-]{36}$/u);
    expect(new Set(captured.keys).size).toBe(1);
    expect(screen.getByText('18.12.2026')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Shkarko PDF/u })).toBeInTheDocument();
    expect(screen.queryByText('Nuk dihet nëse fatura u lëshua')).not.toBeInTheDocument();
  });

  it('recovers from changed billing data only through an explicit refresh of the orders, then a new issue', async () => {
    const captured: Captured = { bodies: [], keys: [] };
    const refreshBodies: unknown[] = [];
    const refreshed: Invoice = { ...draft, items: [draft.items[0]!, { ...draft.items[1]!, prices: prices(60, 1) }], total: 260, version: 9 };
    const state = { current: draft };
    server.use(
      ...lookups(),
      detail(state),
      capture(
        '/api/invoices/inv-1/issue',
        captured,
        () => problem(409, 'invoice_billing_data_changed'),
        () => {
          state.current = { ...issued, total: 260, version: 10 };
          return HttpResponse.json(state.current);
        },
      ),
      http.put(api('/api/invoices/inv-1/orders'), async ({ request }) => {
        refreshBodies.push(await request.json());
        state.current = refreshed;
        return HttpResponse.json(refreshed);
      }),
    );
    renderRoutes('/invoices/inv-1', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: 'Lësho faturën' }));
    await userEvent.click(screen.getByRole('button', { name: named('Lësho') }));
    expect(await screen.findByText(/Fatura nuk u lëshua. Rifreskoni porositë/u)).toBeInTheDocument();
    // A definite refusal: no uncertain outcome, nothing refreshed or reissued automatically.
    expect(screen.queryByText('Nuk dihet nëse fatura u lëshua')).not.toBeInTheDocument();
    await sleep(200);
    expect(refreshBodies).toHaveLength(0);
    expect(captured.bodies).toHaveLength(1);
    expect(screen.getAllByText(formatAmount(250.5, 'EUR')).length).toBeGreaterThanOrEqual(1);

    await userEvent.click(within(screen.getByRole('alert')).getByRole('button', { name: 'Rifresko porositë' }));
    expect(await screen.findByText(/kopjohen përsëri nga gjendja aktuale/u)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: named('Rifresko') }));
    await waitFor(() => expect(refreshBodies).toEqual([{ orderIds: ['o-1', 'o-2'], version: 7 }]));
    expect((await screen.findAllByText(formatAmount(260, 'EUR'))).length).toBeGreaterThanOrEqual(1);
    await sleep(100);
    expect(captured.bodies).toHaveLength(1);

    // The reviewed draft is issued as a new attempt (new key, new version).
    await userEvent.click(screen.getByRole('button', { name: 'Lësho faturën' }));
    await userEvent.click(screen.getByRole('button', { name: named('Lësho') }));
    expect(await screen.findByRole('heading', { name: 'Fatura INV-2026-00001' })).toBeInTheDocument();
    expect(captured.bodies).toEqual([{ version: 7 }, { version: 9 }]);
    expect(new Set(captured.keys).size).toBe(2);
  });

  it('needs Invoices.Create and Prices.View to issue', async () => {
    server.use(...lookups(), detail({ current: withoutPrices(draft) }));
    renderRoutes('/invoices/inv-1', { user: allBut('Prices.View') });
    expect(await screen.findByRole('heading', { name: 'Faturë draft' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Lësho faturën' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Rifresko porositë' })).not.toBeInTheDocument();
    expect(screen.queryByText('Totali')).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Anulo faturën' })).toBeInTheDocument();
  });
});

describe('invoice cancellation', () => {
  it('cancels an issued invoice with a non-blank reason, keeps number and PDF, and releases its orders', async () => {
    const state = { current: issued };
    const bodies: unknown[] = [];
    server.use(
      ...lookups(),
      detail(state),
      http.post(api('/api/invoices/inv-1/cancel'), async ({ request }) => {
        bodies.push(await request.json());
        state.current = { ...issued, status: 'Cancelled', version: 9 };
        return HttpResponse.json(state.current);
      }),
    );
    renderRoutes('/invoices/inv-1', { user: user('Invoices.View', 'Invoices.Cancel', 'Prices.View') });

    await userEvent.click(await screen.findByRole('button', { name: 'Anulo faturën' }));
    expect(screen.getByText('Fatura do të anulohet. Numri dhe PDF-ja origjinale ruhen; porositë lirohen për faturim të ri.')).toBeInTheDocument();
    const dialog = screen.getByRole('dialog');
    await userEvent.click(within(dialog).getByRole('button', { name: named('Anulo faturën') }));
    expect(await screen.findByText('Shkruani arsyen.')).toBeInTheDocument();
    expect(bodies).toHaveLength(0);

    await userEvent.type(screen.getByLabelText('Arsyeja e anulimit'), '  Gabim në porosi  ');
    await userEvent.click(within(dialog).getByRole('button', { name: named('Anulo faturën') }));
    await waitFor(() => expect(bodies).toEqual([{ reason: 'Gabim në porosi', version: 8 }]));
    expect(await screen.findByText('Fatura u anulua. Porositë e saj mund të faturohen përsëri.')).toBeInTheDocument();
    expect(screen.getByText('Anuluar')).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Fatura INV-2026-00001' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Shkarko PDF/u })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Anulo faturën' })).not.toBeInTheDocument();
  });

  it('offers no cancellation without Invoices.Cancel', async () => {
    server.use(...lookups(), detail({ current: issued }));
    renderRoutes('/invoices/inv-1', { user: allBut('Invoices.Cancel') });
    expect(await screen.findByRole('heading', { name: 'Fatura INV-2026-00001' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Anulo faturën' })).not.toBeInTheDocument();
  });
});

describe('invoice PDF', () => {
  it('downloads the PDF as a Blob under a safe name', async () => {
    server.use(
      ...lookups(),
      detail({ current: issued }),
      http.get(api('/api/invoices/inv-1/pdf'), () =>
        new HttpResponse(new Uint8Array([37, 80, 68, 70]), { headers: { 'Content-Type': 'application/pdf', 'Content-Disposition': 'attachment; filename="../../evil.exe"' } }),
      ),
    );
    const clicks: HTMLAnchorElement[] = [];
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) {
      clicks.push(this);
    });
    renderRoutes('/invoices/inv-1', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: /Shkarko PDF/u }));
    await waitFor(() => expect(clicks).toHaveLength(1));
    expect(clicks[0]!.download).toBe('INV-2026-00001.pdf');
    await waitFor(() => expect(revokeObjectURL).toHaveBeenCalledWith('blob:invoice'));
  });

  it('honours Retry-After for a pending PDF without polling, and offers no PDF for drafts or without Prices.View', async () => {
    let calls = 0;
    const state = { current: issued };
    server.use(
      ...lookups(),
      detail(state),
      http.get(api('/api/invoices/inv-1/pdf'), () => {
        calls += 1;
        return calls === 1
          ? HttpResponse.json(
              { status: 503, title: 'Error', code: 'document_pdf_unavailable', correlationId: 'corr-pdf' },
              { status: 503, headers: { 'Content-Type': 'application/problem+json', 'Retry-After': '1' } },
            )
          : new HttpResponse(new Uint8Array([1]), { headers: { 'Content-Type': 'application/pdf' } });
      }),
    );
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
    const first = renderRoutes('/invoices/inv-1', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: /Shkarko PDF/u }));
    expect(await screen.findByText('PDF-ja po përgatitet')).toBeInTheDocument();
    expect(screen.getByText(/Fatura është e rregullt/u)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Shkarko PDF/u })).toBeDisabled();
    await waitFor(() => expect(screen.getByRole('button', { name: /Shkarko PDF/u })).toBeEnabled(), { timeout: 3000 });
    expect(calls).toBe(1);
    await userEvent.click(screen.getByRole('button', { name: /Shkarko PDF/u }));
    await waitFor(() => expect(createObjectURL).toHaveBeenCalledTimes(1));
    expect(calls).toBe(2);
    first.unmount();

    state.current = draft;
    const second = renderRoutes('/invoices/inv-1', { user: administrator() });
    expect(await screen.findByRole('heading', { name: 'Faturë draft' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Shkarko PDF/u })).not.toBeInTheDocument();
    second.unmount();

    state.current = withoutPrices(issued);
    renderRoutes('/invoices/inv-1', { user: user('Invoices.View') });
    expect(await screen.findByRole('heading', { name: 'Fatura INV-2026-00001' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Shkarko PDF/u })).not.toBeInTheDocument();
  });
});

describe('orders on an active invoice', () => {
  const invoicedOrder: Order = { ...baseOrder, invoiced: true, activeInvoice: { id: 'inv-1', number: 'INV-2026-00001' } };

  it('allows only delivery, hides line editing and names the active invoice with Invoices.View', async () => {
    server.use(...lookups(), http.get(api('/api/orders/o-1'), () => HttpResponse.json(invoicedOrder)));
    renderRoutes('/orders/o-1', { user: administrator() });

    expect(await screen.findByText('Porosia është në një faturë aktive')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'INV-2026-00001' })).toHaveAttribute('href', '/invoices/inv-1');
    const actions = screen.getByRole('group', { name: 'Veprimet e statusit' });
    expect(within(actions).getByRole('button', { name: 'Dorëzo' })).toBeInTheDocument();
    expect(within(actions).queryByRole('button', { name: 'Ripunim' })).not.toBeInTheDocument();
    expect(within(actions).queryByRole('button', { name: 'Anulo' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Ndrysho rreshtat/u })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Krijo faturë' })).not.toBeInTheDocument();
    // Details and assignments stay editable.
    expect(screen.getByRole('button', { name: /Ndrysho të dhënat/u })).toBeInTheDocument();
  });

  it('shows only the flag, never the invoice, without Invoices.View', async () => {
    server.use(...lookups(), http.get(api('/api/orders/o-1'), () => HttpResponse.json({ ...invoicedOrder, activeInvoice: null })));
    renderRoutes('/orders/o-1', { user: user('Orders.View', 'Orders.UpdateStatus', 'Orders.Cancel', 'Orders.Reopen') });

    expect(await screen.findByText('Porosia është në një faturë aktive')).toBeInTheDocument();
    expect(screen.queryByText('INV-2026-00001')).not.toBeInTheDocument();
    expect(screen.queryByText('Fatura aktive')).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Dorëzo' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Anulo' })).not.toBeInTheDocument();
  });

  it('reloads the order when the backend refuses a change because it was invoiced meanwhile', async () => {
    let current: Order = baseOrder;
    server.use(
      ...lookups(),
      http.get(api('/api/orders/o-1'), () => HttpResponse.json(current)),
      http.post(api('/api/orders/o-1/status'), () => {
        current = invoicedOrder;
        return problem(409, 'order_invoiced');
      }),
    );
    renderRoutes('/orders/o-1', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: 'Ripunim' }));
    expect(await screen.findByText('Porosia është në një faturë aktive; anulo faturën para këtij ndryshimi.')).toBeInTheDocument();
    expect(await screen.findByText('Porosia është në një faturë aktive')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Ripunim' })).not.toBeInTheDocument();
  });

  it('offers "Krijo faturë" only for Ready or Delivered orders with Invoices.Create and Prices.View', async () => {
    let current: Order = { ...baseOrder, status: 'InProgress' };
    server.use(...lookups(), http.get(api('/api/orders/o-1'), () => HttpResponse.json(current)));
    const first = renderRoutes('/orders/o-1', { user: administrator() });
    expect(await screen.findByRole('heading', { name: 'Porosia ORD-2026-00001' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Krijo faturë' })).not.toBeInTheDocument();
    first.unmount();

    current = { ...baseOrder, status: 'Delivered' };
    const second = renderRoutes('/orders/o-1', { user: allBut('Prices.View') });
    expect(await screen.findByRole('heading', { name: 'Porosia ORD-2026-00001' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Krijo faturë' })).not.toBeInTheDocument();
    second.unmount();

    renderRoutes('/orders/o-1', { user: administrator() });
    expect((await screen.findByRole('button', { name: 'Krijo faturë' })).closest('a')).toHaveAttribute('href', '/invoices/new?mode=orders&orderId=o-1');
  });
});

describe('invoice financial visibility', () => {
  it('drops cached amounts when Prices.View is revoked', async () => {
    let pricesAllowed = true;
    server.use(...lookups(), http.get(api('/api/invoices/inv-1'), () => HttpResponse.json(pricesAllowed ? draft : withoutPrices(draft))));
    const { queryClient } = renderRoutes('/invoices/inv-1', { user: administrator() });

    expect((await screen.findAllByText(formatAmount(250.5, 'EUR'))).length).toBeGreaterThanOrEqual(1);
    pricesAllowed = false;
    server.use(meHandler(allBut('Prices.View')));
    await queryClient.invalidateQueries({ queryKey: currentUserKey });

    await waitFor(() => expect(screen.queryByText(formatAmount(250.5, 'EUR'))).not.toBeInTheDocument());
    expect(screen.queryByText('Totali')).not.toBeInTheDocument();
    await waitFor(() =>
      expect(
        queryClient
          .getQueryCache()
          .findAll({ queryKey: ['invoices'] })
          .filter((query) => JSON.stringify(query.queryKey).includes('"pricesVisible":true')),
      ).toHaveLength(0),
    );
  });
});

describe('invoice translations', () => {
  it('describes every invoice error code in Albanian, never with the server text', () => {
    const codes = [
      'invoice_not_editable',
      'invoice_transition_not_allowed',
      'invoice_kind_mismatch',
      'invoice_order_not_eligible',
      'invoice_order_already_invoiced',
      'invoice_orders_mismatch',
      'invoice_billing_data_changed',
      'invoice_not_issued',
      'order_invoiced',
    ];
    const messages = codes.map((code) => describeError(new ApiError({ kind: 'http', status: 409, code }), i18n.t));
    for (const [index, text] of messages.entries()) {
      expect(text).not.toBe(i18n.t('errors.generic'));
      expect(text).not.toContain(codes[index]!);
    }

    expect(new Set(messages).size).toBe(codes.length);
  });

  it('labels invoice audit actions, entity, kinds and fields in Albanian', () => {
    expect(i18n.t('audit.actions.invoice.issued')).toBe('Fatura u lëshua');
    expect(i18n.t('audit.actions.invoice.orders_updated')).toBe('Porositë e faturës u rifreskuan');
    expect(i18n.t('audit.entityTypes.invoice')).toBe('Faturë');
    expect(
      describeChanges(
        JSON.stringify({ number: 'INV-2026-00001', status: { from: 'Issued', to: 'Cancelled' }, kind: 'Orders', releasedOrderCount: 2, orderNumbers: 'ORD-2026-00001, ORD-2026-00002' }),
        i18n.t,
      ),
    ).toEqual(['Numri: INV-2026-00001', 'Statusi: Lëshuar → Anuluar', 'Lloji: Nga porositë', 'Porosi të liruara: 2', 'Porositë: ORD-2026-00001, ORD-2026-00002']);
  });
});
