import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import i18n from 'i18next';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { administrator, api, problem, testUser } from '../../test/api';
import { renderRoutes } from '../../test/render';
import { server } from '../../test/server';
import { describeChanges } from '../audit/AuditPage';
import { permissionCatalog, type Permission } from '../auth/permissions';
import { formatAmount as format } from '../catalog/money';
import type { Order, OrderSummary, PricePreviewItem } from './ordersApi';

/** The displayed amount as Testing Library reads it (Intl groups with a non-breaking space). */
const formatAmount = (...args: Parameters<typeof format>) => format(...args).replace(/\s/gu, ' ');

const allBut = (...excluded: Permission[]) => administrator({ permissions: permissionCatalog.filter((permission) => !excluded.includes(permission)) });
const user = (...permissions: Permission[]) => testUser({ permissions });

const order: Order = {
  id: 'o-1',
  number: 'ORD-2026-00001',
  customer: { id: 'c-1', name: 'Klinika Dent' },
  dentist: { id: 'd-1', name: 'Dr. Elira' },
  patientReference: 'AB-12',
  receivedDate: '2019-12-01',
  dueDate: '2020-01-01',
  notes: null,
  currency: 'EUR',
  status: 'Pending',
  items: [
    {
      id: 'i-1',
      lineNumber: 1,
      productId: 'p-1',
      productCode: 'ZR-01',
      productName: 'Kurorë zirkoni',
      productUnit: 'copë',
      quantity: 2,
      teeth: [11, 21],
      arch: null,
      shade: 'A2',
      prices: { standardPrice: 120, suggestedPrice: 100, unitPrice: 100, priceSource: 'Customer', lineTotal: 200 },
    },
  ],
  assignees: [{ id: 'u-1', name: 'Besa Teknike' }],
  total: 200,
  createdAt: '2026-12-10T08:00:00Z',
  updatedAt: '2026-12-10T08:00:00Z',
  version: 7,
};

/** The order as the API returns it without Prices.View: no amounts at all. */
function withoutPrices(value: Order): Order {
  const copy: { -readonly [K in keyof Order]: Order[K] } = { ...value };
  delete copy.total;
  copy.items = value.items.map((item) => {
    const line: { -readonly [K in keyof typeof item]: (typeof item)[K] } = { ...item };
    delete line.prices;
    return line;
  });
  return copy;
}

const summary = (value: Order): OrderSummary => ({
  id: value.id,
  number: value.number,
  customer: value.customer,
  dentist: value.dentist,
  patientReference: value.patientReference,
  receivedDate: value.receivedDate,
  dueDate: value.dueDate,
  currency: value.currency,
  status: value.status,
  itemCount: value.items.length,
  total: value.total,
  createdAt: value.createdAt,
  assignees: value.assignees,
});

const customers = [
  { id: 'c-1', name: 'Klinika Dent', businessIdentifier: null, phone: null, email: null, defaultCurrency: 'EUR', isActive: true, dentistCount: 1 },
  { id: 'c-2', name: 'Studio Smile', businessIdentifier: null, phone: null, email: null, defaultCurrency: 'ALL', isActive: true, dentistCount: 0 },
];

const products = [
  { id: 'p-1', code: 'ZR-01', name: 'Kurorë zirkoni', unit: 'copë', category: null, isActive: true, version: 1 },
  { id: 'p-2', code: 'MOD-1', name: 'Model studimi', unit: 'copë', category: null, isActive: true, version: 1 },
];

const previews: Record<string, PricePreviewItem> = {
  'p-1': { productId: 'p-1', standardPrice: 120, suggestedPrice: 100, source: 'Customer' },
  'p-2': { productId: 'p-2', standardPrice: null, suggestedPrice: null, source: null },
};

const paged = <T,>(items: T[]) => ({ items, page: 1, pageSize: 20, totalCount: items.length });

/** Lookups used by the order pages (customers, dentists, products, employees, price preview). */
function lookups(previewRequests: URL[] = []) {
  return [
    http.get(api('/api/customers'), () => HttpResponse.json(paged(customers))),
    http.get(api('/api/customers/c-1/dentists'), () =>
      HttpResponse.json([
        { id: 'd-1', customerId: 'c-1', fullName: 'Dr. Elira', phone: null, email: null, isActive: true, version: 1 },
        { id: 'd-9', customerId: 'c-1', fullName: 'Dr. Joaktiv', phone: null, email: null, isActive: false, version: 1 },
      ]),
    ),
    http.get(api('/api/customers/c-2/dentists'), () => HttpResponse.json([])),
    http.get(api('/api/products'), () => HttpResponse.json(paged(products))),
    http.get(api('/api/orders/:orderId/attachments'), () => HttpResponse.json([])),
    http.get(api('/api/orders/assignable-users'), () => HttpResponse.json(paged([{ id: 'u-1', fullName: 'Besa Teknike' }, { id: 'u-2', fullName: 'Dritan Pa Akses' }]))),
    http.get(api('/api/orders/price-preview'), ({ request }) => {
      const url = new URL(request.url);
      previewRequests.push(url);
      return HttpResponse.json(url.searchParams.getAll('productIds').map((id) => previews[id]).filter(Boolean));
    }),
  ];
}

/** A button's exact name; Ant Design keeps its (animated) loading icon in jsdom once a request ran. */
const named = (label: string) => new RegExp(`^(loading )?${label}$`, 'u');

/** The order editor buttons (not the header's "Ndrysho fjalëkalimin"). */
const editorButton = /Ndrysho (të dhënat|rreshtat|punonjësit)/u;

/** The text shown in an Ant Design Select (its selected value), found from its labelled input. */
const selectText = (label: string) => screen.getByLabelText(label).closest('.ant-select');

/** Picks an option in an Ant Design Select opened from its labelled input. */
async function choose(label: string | HTMLElement, option: string) {
  await userEvent.click(typeof label === 'string' ? screen.getByLabelText(label) : label);
  const options = await screen.findAllByTitle(option);
  await userEvent.click(options[options.length - 1]!);
}

describe('order list', () => {
  it('lists orders with per-currency totals and an overdue marker, and filters and pages on the server', async () => {
    const requests: URL[] = [];
    const delivered = { ...summary(order), id: 'o-2', number: 'ORD-2026-00002', status: 'Delivered' as const, currency: 'ALL' as const, total: 0 };
    server.use(
      ...lookups(),
      http.get(api('/api/orders'), ({ request }) => {
        const url = new URL(request.url);
        requests.push(url);
        return HttpResponse.json({ items: [summary(order), delivered], page: Number(url.searchParams.get('page')), pageSize: 20, totalCount: 45 });
      }),
    );
    renderRoutes('/orders', { user: administrator() });

    const first = (await screen.findByRole('link', { name: 'ORD-2026-00001' })).closest('tr')!;
    expect(within(first).getByText('Klinika Dent')).toBeInTheDocument();
    expect(within(first).getByText('Në pritje')).toBeInTheDocument();
    expect(within(first).getByText('Me vonesë')).toBeInTheDocument();
    expect(within(first).getByText('Besa Teknike')).toBeInTheDocument();
    expect(within(first).getByText(formatAmount(200, 'EUR'))).toBeInTheDocument();
    expect(within(first).queryByText('AB-12')).not.toBeInTheDocument();
    const second = screen.getByRole('link', { name: 'ORD-2026-00002' }).closest('tr')!;
    expect(within(second).getByText('Dorëzuar')).toBeInTheDocument();
    expect(within(second).queryByText('Me vonesë')).not.toBeInTheDocument();
    expect(within(second).getByText('0 ALL')).toBeInTheDocument();
    // Never a sum across currencies.
    expect(screen.queryByText(/200,00 EUR.*ALL|Totali i përgjithshëm/u)).not.toBeInTheDocument();
    expect(requests.at(-1)?.search).toBe('?page=1&pageSize=20');

    await userEvent.type(screen.getByLabelText('Kërko sipas numrit, klientit ose referencës'), 'ORD{Enter}');
    await waitFor(() => expect(requests.at(-1)?.searchParams.get('search')).toBe('ORD'));
    await choose('Statusi', 'Gati');
    await waitFor(() => expect(requests.at(-1)?.searchParams.get('status')).toBe('Ready'));
    await choose('Klienti', 'Studio Smile');
    await waitFor(() => expect(requests.at(-1)?.searchParams.get('customerId')).toBe('c-2'));
    await choose('Punonjësi', 'Dritan Pa Akses');
    await waitFor(() => expect(requests.at(-1)?.searchParams.get('assigneeId')).toBe('u-2'));
    await userEvent.click(within(screen.getByRole('listitem', { name: '2' })).getByText('2'));
    await waitFor(() => expect(requests.at(-1)?.searchParams.get('page')).toBe('2'));
    expect(requests.at(-1)?.searchParams.get('status')).toBe('Ready');
    expect(screen.getByRole('link', { name: 'Porositë' })).toBeInTheDocument();
  });

  it('shows the currency but no amount (never 0) without Prices.View, and no create button without Orders.Create', async () => {
    server.use(...lookups(), http.get(api('/api/orders'), () => HttpResponse.json(paged([summary(withoutPrices(order))]))));
    renderRoutes('/orders', { user: user('Orders.View') });

    const row = (await screen.findByRole('link', { name: 'ORD-2026-00001' })).closest('tr')!;
    expect(within(row).getByText('EUR')).toBeInTheDocument();
    expect(screen.queryByText('Totali')).not.toBeInTheDocument();
    expect(within(row).queryByText(/0,00|E fshehur/u)).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Porosi e re/u })).not.toBeInTheDocument();
    // No customer filter without Customers.View.
    expect(screen.queryByLabelText('Klienti')).not.toBeInTheDocument();
  });

  it('filters by an inclusive due-date range on the server, back on page 1, and rejects an inverted range', async () => {
    const requests: URL[] = [];
    server.use(
      ...lookups(),
      http.get(api('/api/orders'), ({ request }) => {
        const url = new URL(request.url);
        requests.push(url);
        return HttpResponse.json({ items: [summary(order)], page: Number(url.searchParams.get('page')), pageSize: 20, totalCount: 45 });
      }),
    );
    renderRoutes('/orders', { user: administrator() });

    await screen.findByRole('link', { name: 'ORD-2026-00001' });
    await userEvent.click(within(screen.getByRole('listitem', { name: '2' })).getByText('2'));
    await waitFor(() => expect(requests.at(-1)?.searchParams.get('page')).toBe('2'));

    fireEvent.change(screen.getByLabelText('Afati nga data'), { target: { value: '2026-02-01' } });
    await waitFor(() => expect(requests.at(-1)?.searchParams.get('dueDateFrom')).toBe('2026-02-01'));
    expect(requests.at(-1)?.searchParams.get('page')).toBe('1');
    expect(requests.at(-1)?.searchParams.has('dueDateTo')).toBe(false);

    fireEvent.change(screen.getByLabelText('Afati deri në datën'), { target: { value: '2026-02-10' } });
    await waitFor(() => expect(requests.at(-1)?.searchParams.get('dueDateTo')).toBe('2026-02-10'));
    expect(requests.at(-1)?.searchParams.get('dueDateFrom')).toBe('2026-02-01');

    // An inverted range is explained and never sent.
    const sent = requests.length;
    fireEvent.change(screen.getByLabelText('Afati deri në datën'), { target: { value: '2026-01-15' } });
    expect(await screen.findByRole('alert')).toHaveTextContent('Data e fundit e afatit nuk mund të jetë para datës së fillimit.');
    await new Promise((resolve) => setTimeout(resolve, 100));
    expect(requests).toHaveLength(sent);

    await userEvent.click(screen.getByRole('button', { name: 'Pastro afatin' }));
    await waitFor(() => expect(requests.at(-1)?.searchParams.has('dueDateFrom')).toBe(false));
    expect(requests.at(-1)?.searchParams.has('dueDateTo')).toBe(false);
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    expect(screen.getByLabelText('Afati nga data')).toHaveValue('');
  });

  it('lists orders only with Orders.View (menu and route)', async () => {
    server.use(...lookups());
    renderRoutes('/orders', { user: user('Customers.View') });
    expect(await screen.findByText('Nuk keni akses')).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Porositë' })).not.toBeInTheDocument();
  });
});

interface Captured {
  bodies: unknown[];
  keys: (string | null)[];
}

/** POST /api/orders answering with each response in turn (the last one repeats). */
function createHandler(captured: Captured, ...responses: (() => Response)[]) {
  return http.post(api('/api/orders'), async ({ request }) => {
    captured.bodies.push(await request.json());
    captured.keys.push(request.headers.get('Idempotency-Key'));
    const respond = responses[Math.min(captured.bodies.length - 1, responses.length - 1)]!;
    return respond();
  });
}

const created = () => HttpResponse.json(order, { status: 201 });

/** Fills a valid order: customer Klinika Dent (EUR), product ZR-01 on teeth 11 and 21. */
async function fillOrder() {
  await choose('Klienti', 'Klinika Dent');
  await choose('Produkti', 'ZR-01 · Kurorë zirkoni');
  await userEvent.click(screen.getByRole('button', { name: 'Dhëmbi 11' }));
  await userEvent.click(screen.getByRole('button', { name: 'Dhëmbi 21' }));
}

describe('order creation', () => {
  it('creates an order in a few steps with a preview, the default currency and an Idempotency-Key, then opens it', async () => {
    const captured: Captured = { bodies: [], keys: [] };
    const previewRequests: URL[] = [];
    server.use(...lookups(previewRequests), createHandler(captured, created), http.get(api('/api/orders/o-1'), () => HttpResponse.json(order)));
    renderRoutes('/orders/new', { user: administrator() });

    await screen.findByRole('heading', { name: 'Porosi e re' });
    await fillOrder();
    // The customer's default currency is suggested; the tooth count suggests the quantity.
    expect(selectText('Monedha')).toHaveTextContent('EUR (euro)');
    expect(screen.getByLabelText('Sasia')).toHaveValue('2');
    expect(screen.getByRole('button', { name: 'Dhëmbi 11' })).toHaveAttribute('aria-pressed', 'true');
    expect(await screen.findByText('Çmim individual')).toBeInTheDocument();
    expect(screen.getByText(formatAmount(100, 'EUR'))).toBeInTheDocument();
    expect(screen.getByText(formatAmount(120, 'EUR'))).toBeInTheDocument();
    expect(screen.getAllByText(formatAmount(200, 'EUR')).length).toBeGreaterThanOrEqual(2);
    expect(screen.getByText(/Shumat para ruajtjes janë paraprake/u)).toBeInTheDocument();
    expect(previewRequests.at(-1)?.searchParams.get('customerId')).toBe('c-1');
    expect(previewRequests.at(-1)?.searchParams.get('currency')).toBe('EUR');

    await choose('Dentisti (opsional)', 'Dr. Elira');
    expect(screen.queryByTitle('Dr. Joaktiv')).not.toBeInTheDocument();
    await choose('Punonjësit (opsional)', 'Dritan Pa Akses');
    await userEvent.type(screen.getByLabelText('Referenca e pacientit (opsionale)'), 'AB-12');
    await userEvent.click(screen.getByRole('button', { name: named('Ruaj porosinë') }));

    expect(await screen.findByRole('heading', { name: 'Porosia ORD-2026-00001' })).toBeInTheDocument();
    expect(captured.keys[0]).toMatch(/^[0-9a-f-]{36}$/u);
    const { receivedDate, ...body } = captured.bodies[0] as Record<string, unknown>;
    expect(receivedDate).toMatch(/^\d{4}-\d{2}-\d{2}$/u);
    expect(body).toEqual({
      customerId: 'c-1',
      dentistId: 'd-1',
      currency: 'EUR',
      patientReference: 'AB-12',
      dueDate: null,
      notes: null,
      items: [{ productId: 'p-1', quantity: 2, teeth: [11, 21], arch: null, shade: null, unitPrice: null }],
      assigneeIds: ['u-2'],
    });
  });

  it('keeps a quantity the operator typed when teeth change, and lets the same product appear on two lines', async () => {
    const captured: Captured = { bodies: [], keys: [] };
    server.use(...lookups(), createHandler(captured, () => problem(400, 'validation_failed', { errors: { 'items[1].quantity': ['x'] } })));
    renderRoutes('/orders/new', { user: administrator() });

    await screen.findByRole('heading', { name: 'Porosi e re' });
    await choose('Klienti', 'Klinika Dent');
    await choose('Produkti', 'ZR-01 · Kurorë zirkoni');
    const quantity = screen.getByLabelText('Sasia');
    await userEvent.clear(quantity);
    await userEvent.type(quantity, '5');
    await userEvent.click(screen.getByRole('button', { name: 'Dhëmbi 11' }));
    expect(quantity).toHaveValue('5');

    await userEvent.click(screen.getByRole('button', { name: /Shto rresht/u }));
    const second = screen.getByRole('group', { name: 'Rreshti 2' });
    await choose(within(second).getByLabelText('Produkti'), 'ZR-01 · Kurorë zirkoni');
    await userEvent.click(screen.getByRole('button', { name: named('Ruaj porosinë') }));

    await waitFor(() => expect(captured.bodies).toHaveLength(1));
    const body = captured.bodies[0] as { items: { productId: string; quantity: number }[] };
    expect(body.items.map((item) => [item.productId, item.quantity])).toEqual([
      ['p-1', 5],
      ['p-1', 1],
    ]);
    // The indexed server error lands on the second line's quantity, with the form's own message.
    expect(await within(second).findByText('Sasia duhet të jetë numër i plotë pozitiv.')).toBeInTheDocument();
    expect(within(screen.getByRole('group', { name: 'Rreshti 1' })).queryByText('Sasia duhet të jetë numër i plotë pozitiv.')).not.toBeInTheDocument();
  });

  it('marks manual prices, accepts an explicit 0, rejects out-of-scale values and clears them when the customer or currency changes', async () => {
    const captured: Captured = { bodies: [], keys: [] };
    server.use(...lookups(), createHandler(captured, created), http.get(api('/api/orders/o-1'), () => HttpResponse.json(order)));
    renderRoutes('/orders/new', { user: administrator() });

    await screen.findByRole('heading', { name: 'Porosi e re' });
    await fillOrder();
    await choose('Dentisti (opsional)', 'Dr. Elira');
    const manual = screen.getByLabelText('Çmim manual');
    await userEvent.type(manual, '12,345');
    await userEvent.click(screen.getByRole('button', { name: named('Ruaj porosinë') }));
    expect(await screen.findByText(i18n.t('catalog.validation.amountScaleEUR'))).toBeInTheDocument();

    await userEvent.clear(manual);
    await userEvent.type(manual, '90');
    expect(screen.getAllByText('Çmim manual').length).toBeGreaterThanOrEqual(2);
    expect(screen.getAllByText(formatAmount(180, 'EUR')).length).toBeGreaterThanOrEqual(1);
    await userEvent.click(screen.getByRole('button', { name: 'Kthe çmimin e propozuar' }));
    expect(manual).toHaveValue('');

    await userEvent.type(manual, '90');
    await choose('Monedha', 'ALL (lek)');
    expect(manual).toHaveValue('');
    await userEvent.type(manual, '90');
    await choose('Klienti', 'Studio Smile');
    expect(screen.getByLabelText('Çmim manual')).toHaveValue('');
    // The dentist belongs to the previous customer.
    expect(selectText('Dentisti (opsional)')).toHaveTextContent('Pa dentist');
    expect(selectText('Monedha')).toHaveTextContent('ALL (lek)');

    await userEvent.type(screen.getByLabelText('Çmim manual'), '0');
    await userEvent.click(screen.getByRole('button', { name: named('Ruaj porosinë') }));
    await waitFor(() => expect(captured.bodies).toHaveLength(1));
    expect(captured.bodies[0]).toMatchObject({ customerId: 'c-2', dentistId: null, currency: 'ALL', items: [{ productId: 'p-1', unitPrice: 0 }] });
  });

  it('shows a missing price: a manual price with Prices.Override, otherwise no input and the backend error', async () => {
    const captured: Captured = { bodies: [], keys: [] };
    server.use(...lookups(), createHandler(captured, () => problem(409, 'price_missing')));
    renderRoutes('/orders/new', { user: allBut('Prices.Override') });

    await screen.findByRole('heading', { name: 'Porosi e re' });
    await choose('Klienti', 'Klinika Dent');
    await choose('Produkti', 'MOD-1 · Model studimi');
    expect(await screen.findByText('Pa çmim')).toBeInTheDocument();
    expect(screen.getByText('Pa çmim: porosia nuk mund të ruhet pa një çmim të konfiguruar.')).toBeInTheDocument();
    expect(screen.queryByLabelText('Çmim manual')).not.toBeInTheDocument();
    expect(screen.getByText('i paplotë')).toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: named('Ruaj porosinë') }));
    expect(await screen.findByText(i18n.t('errors.priceMissing'))).toBeInTheDocument();
    // A confirmed rejection: no "unknown outcome" retry.
    expect(screen.queryByText('Nuk dihet nëse porosia u ruajt')).not.toBeInTheDocument();
  });

  it('after an uncertain outcome retries the same request with the same key and opens the order', async () => {
    const captured: Captured = { bodies: [], keys: [] };
    server.use(...lookups(), createHandler(captured, () => problem(500, 'internal_error'), () => HttpResponse.error(), created), http.get(api('/api/orders/o-1'), () => HttpResponse.json(order)));
    renderRoutes('/orders/new', { user: administrator() });

    await screen.findByRole('heading', { name: 'Porosi e re' });
    await fillOrder();
    await userEvent.click(screen.getByRole('button', { name: named('Ruaj porosinë') }));
    expect(await screen.findByText('Nuk dihet nëse porosia u ruajt')).toBeInTheDocument();
    expect(captured.bodies).toHaveLength(1);

    await userEvent.click(screen.getByRole('button', { name: 'Provo përsëri të njëjtën ruajtje' }));
    await waitFor(() => expect(captured.bodies).toHaveLength(2));
    expect(await screen.findByText('Nuk dihet nëse porosia u ruajt')).toBeInTheDocument();
    // Saving again with unchanged data is the same attempt too.
    await userEvent.click(screen.getByRole('button', { name: named('Ruaj porosinë') }));

    expect(await screen.findByRole('heading', { name: 'Porosia ORD-2026-00001' })).toBeInTheDocument();
    expect(captured.bodies).toHaveLength(3);
    expect(new Set(captured.keys).size).toBe(1);
    expect(captured.bodies[1]).toEqual(captured.bodies[0]);
    expect(captured.bodies[2]).toEqual(captured.bodies[0]);
  });

  it('never sends changed data under a new key while the first outcome is unknown, and retries the original', async () => {
    const captured: Captured = { bodies: [], keys: [] };
    server.use(...lookups(), createHandler(captured, () => problem(503, 'service_unavailable'), created), http.get(api('/api/orders/o-1'), () => HttpResponse.json(order)));
    renderRoutes('/orders/new', { user: administrator() });

    await screen.findByRole('heading', { name: 'Porosi e re' });
    await fillOrder();
    await userEvent.click(screen.getByRole('button', { name: named('Ruaj porosinë') }));
    expect(await screen.findByText('Nuk dihet nëse porosia u ruajt')).toBeInTheDocument();
    // Never retried automatically.
    await new Promise((resolve) => setTimeout(resolve, 200));
    expect(captured.bodies).toHaveLength(1);

    await userEvent.type(screen.getByLabelText('Shënime (opsionale)'), 'Urgjent');
    await userEvent.click(screen.getByRole('button', { name: named('Ruaj porosinë') }));
    expect(await screen.findByText(/Të dhënat e formularit ndryshuan pas përpjekjes së parë/u)).toBeInTheDocument();
    await new Promise((resolve) => setTimeout(resolve, 100));
    expect(captured.bodies).toHaveLength(1);

    // The explicit retry sends the original request with the original key, and opens the order.
    await userEvent.click(screen.getByRole('button', { name: 'Provo përsëri të njëjtën ruajtje' }));
    expect(await screen.findByRole('heading', { name: 'Porosia ORD-2026-00001' })).toBeInTheDocument();
    expect(captured.bodies).toHaveLength(2);
    expect(captured.bodies[1]).toEqual(captured.bodies[0]);
    expect(captured.keys[1]).toBe(captured.keys[0]);
    expect(captured.bodies[1]).toMatchObject({ notes: null });
  });

  it('keeps the attempt unresolved when a retry is refused for authorization, which proves nothing', async () => {
    const captured: Captured = { bodies: [], keys: [] };
    server.use(
      ...lookups(),
      createHandler(captured, () => HttpResponse.error(), () => problem(403, 'forbidden'), created),
      http.get(api('/api/orders/o-1'), () => HttpResponse.json(order)),
    );
    renderRoutes('/orders/new', { user: administrator() });

    await screen.findByRole('heading', { name: 'Porosi e re' });
    await fillOrder();
    await userEvent.click(screen.getByRole('button', { name: named('Ruaj porosinë') }));
    await userEvent.click(await screen.findByRole('button', { name: 'Provo përsëri të njëjtën ruajtje' }));
    await waitFor(() => expect(captured.bodies).toHaveLength(2));
    expect(await screen.findByText('Nuk dihet nëse porosia u ruajt')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: named('Provo përsëri të njëjtën ruajtje') }));
    expect(await screen.findByRole('heading', { name: 'Porosia ORD-2026-00001' })).toBeInTheDocument();
    expect(new Set(captured.keys).size).toBe(1);
  });

  it('abandons the first attempt only after a warning that the order may exist, then uses a new key', async () => {
    const captured: Captured = { bodies: [], keys: [] };
    server.use(...lookups(), createHandler(captured, () => problem(500, 'internal_error'), created), http.get(api('/api/orders/o-1'), () => HttpResponse.json(order)));
    renderRoutes('/orders/new', { user: administrator() });

    await screen.findByRole('heading', { name: 'Porosi e re' });
    await fillOrder();
    await userEvent.click(screen.getByRole('button', { name: named('Ruaj porosinë') }));
    await userEvent.click(await screen.findByRole('button', { name: 'Hiq dorë nga kjo përpjekje' }));
    const warning = await screen.findByRole('tooltip');
    expect(within(warning).getByText(/mund të jetë krijuar tashmë/u)).toBeInTheDocument();
    await userEvent.click(within(warning).getByRole('button', { name: 'Hiq dorë' }));
    await waitFor(() => expect(screen.queryByText('Nuk dihet nëse porosia u ruajt')).not.toBeInTheDocument());

    await userEvent.type(screen.getByLabelText('Shënime (opsionale)'), 'Urgjent');
    await userEvent.click(screen.getByRole('button', { name: named('Ruaj porosinë') }));
    expect(await screen.findByRole('heading', { name: 'Porosia ORD-2026-00001' })).toBeInTheDocument();
    expect(captured.keys[1]).not.toBe(captured.keys[0]);
    expect(captured.bodies[1]).toMatchObject({ notes: 'Urgjent' });
  });

  it('warns before leaving the page while the outcome is unknown', async () => {
    const captured: Captured = { bodies: [], keys: [] };
    server.use(...lookups(), createHandler(captured, () => problem(503, 'service_unavailable')), http.get(api('/api/orders'), () => HttpResponse.json(paged([summary(order)]))));
    renderRoutes('/orders/new', { user: administrator() });

    await screen.findByRole('heading', { name: 'Porosi e re' });
    await fillOrder();
    await userEvent.click(screen.getByRole('button', { name: named('Ruaj porosinë') }));
    await screen.findByText('Nuk dihet nëse porosia u ruajt');

    await userEvent.click(screen.getByRole('link', { name: 'Porositë' }));
    let dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText(/mund të jetë krijuar tashmë/u)).toBeInTheDocument();
    await userEvent.click(within(dialog).getByRole('button', { name: 'Qëndro' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(screen.getByRole('heading', { name: 'Porosi e re' })).toBeInTheDocument();

    await userEvent.click(screen.getByRole('link', { name: 'Porositë' }));
    dialog = await screen.findByRole('dialog');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Largohu' }));
    expect(await screen.findByRole('link', { name: 'ORD-2026-00001' })).toBeInTheDocument();
    expect(captured.bodies).toHaveLength(1);
  });

  it('maps validation and inactive-entity errors without showing server text', async () => {
    const captured: Captured = { bodies: [], keys: [] };
    server.use(
      ...lookups(),
      createHandler(
        captured,
        () => problem(400, 'validation_failed', { errors: { customerId: ['Server text'], 'items[0].shade': ['Server text'] } }),
        () => problem(409, 'assignee_inactive', { detail: 'Server detail AB-12' }),
      ),
    );
    renderRoutes('/orders/new', { user: administrator() });

    await screen.findByRole('heading', { name: 'Porosi e re' });
    await fillOrder();
    await userEvent.type(screen.getByLabelText('Referenca e pacientit (opsionale)'), 'AB-12');
    await userEvent.click(screen.getByRole('button', { name: named('Ruaj porosinë') }));
    expect(await screen.findByText('Zgjidhni një klient aktiv.')).toBeInTheDocument();
    expect(screen.getByText('Ngjyra mund të ketë deri në 20 karaktere.')).toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: named('Ruaj porosinë') }));
    expect(await screen.findByText(i18n.t('errors.assigneeInactive'))).toBeInTheDocument();
    expect(screen.queryByText(/Server/u)).not.toBeInTheDocument();
  });

  it('requires Prices.View, Customers.View and Products.View and hides manual prices and assignees without their permissions', async () => {
    server.use(...lookups());
    const view = renderRoutes('/orders/new', { user: user('Orders.View', 'Orders.Create', 'Customers.View', 'Products.View') });
    expect(await screen.findByText(/Shiko çmimet/u)).toBeInTheDocument();
    expect(screen.queryByLabelText('Klienti')).not.toBeInTheDocument();
    view.unmount();

    renderRoutes('/orders/new', { user: user('Orders.View', 'Orders.Create', 'Customers.View', 'Products.View', 'Prices.View') });
    await screen.findByLabelText('Klienti');
    await choose('Klienti', 'Klinika Dent');
    await choose('Produkti', 'ZR-01 · Kurorë zirkoni');
    expect(await screen.findByText('Çmim individual')).toBeInTheDocument();
    expect(screen.queryByLabelText('Çmim manual')).not.toBeInTheDocument();
    expect(screen.queryByLabelText('Punonjësit (opsional)')).not.toBeInTheDocument();
  });

  it('is denied without Orders.Create', async () => {
    renderRoutes('/orders/new', { user: user('Orders.View', 'Prices.View') });
    expect(await screen.findByText('Nuk keni akses')).toBeInTheDocument();
  });
});

describe('FDI selector', () => {
  it('shows both jaws in FDI order with the patient sides, toggles with the keyboard and clears', async () => {
    server.use(...lookups());
    renderRoutes('/orders/new', { user: administrator() });
    const selector = await screen.findByRole('group', { name: 'Dhëmbët e rreshtit 1' });

    const upper = within(selector).getByRole('group', { name: 'Lart' });
    const lower = within(selector).getByRole('group', { name: 'Poshtë' });
    expect(within(upper).getAllByRole('button').map((button) => button.textContent)).toEqual(['18', '17', '16', '15', '14', '13', '12', '11', '21', '22', '23', '24', '25', '26', '27', '28']);
    expect(within(lower).getAllByRole('button').map((button) => button.textContent)).toEqual(['48', '47', '46', '45', '44', '43', '42', '41', '31', '32', '33', '34', '35', '36', '37', '38']);
    expect(within(selector).getByText('Djathtas e pacientit')).toBeInTheDocument();
    expect(within(selector).getByText('Majtas e pacientit')).toBeInTheDocument();
    expect(within(selector).queryByRole('button', { name: 'Dhëmbi 51' })).not.toBeInTheDocument();

    within(selector).getByRole('button', { name: 'Dhëmbi 36' }).focus();
    await userEvent.keyboard('{Enter}');
    await userEvent.click(within(selector).getByRole('button', { name: 'Dhëmbi 14' }));
    expect(within(selector).getByText('Të zgjedhur: 14, 36')).toBeInTheDocument();
    expect(screen.getByLabelText('Sasia')).toHaveValue('2');

    await userEvent.click(within(selector).getByRole('button', { name: 'Pastro dhëmbët' }));
    expect(within(selector).getByText('Asnjë dhëmb i zgjedhur')).toBeInTheDocument();
    expect(within(selector).getByRole('button', { name: 'Dhëmbi 36' })).toHaveAttribute('aria-pressed', 'false');
  });
});

/** GET /api/orders/o-1 answering with each order in turn (the last one repeats). */
function detailHandler(...orders: Order[]) {
  let calls = 0;
  return http.get(api('/api/orders/o-1'), () => {
    const current = orders[Math.min(calls, orders.length - 1)]!;
    calls += 1;
    return HttpResponse.json(current);
  });
}

describe('order details', () => {
  it('shows the stored snapshots and total, and only the actions the status and permissions allow', async () => {
    server.use(...lookups(), detailHandler(order));
    renderRoutes('/orders/o-1', { user: administrator() });

    expect(await screen.findByRole('heading', { name: 'Porosia ORD-2026-00001' })).toBeInTheDocument();
    expect(screen.getByText('Në pritje')).toBeInTheDocument();
    expect(screen.getByText('Me vonesë')).toBeInTheDocument();
    expect(screen.getByText('Dr. Elira')).toBeInTheDocument();
    expect(screen.getByText('AB-12')).toBeInTheDocument();
    const row = screen.getByText('ZR-01 · Kurorë zirkoni').closest('tr')!;
    expect(within(row).getByText(formatAmount(100, 'EUR'))).toBeInTheDocument();
    expect(within(row).getByText('Çmim individual')).toBeInTheDocument();
    expect(within(row).getByText(formatAmount(200, 'EUR'))).toBeInTheDocument();
    expect(within(row).getByText('11, 21')).toBeInTheDocument();
    const actions = screen.getByRole('group', { name: 'Veprimet e statusit' });
    expect(within(actions).getAllByRole('button').map((button) => button.textContent)).toEqual(['Fillo punën', 'Anulo']);
    expect(screen.getByRole('button', { name: /Ndrysho të dhënat/u })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Ndrysho rreshtat/u })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Ndrysho punonjësit/u })).toBeInTheDocument();
  });

  it('shows no amounts (never 0) and no editors or actions without the permissions', async () => {
    server.use(...lookups(), detailHandler(withoutPrices(order)));
    renderRoutes('/orders/o-1', { user: user('Orders.View') });

    expect(await screen.findByRole('heading', { name: 'Porosia ORD-2026-00001' })).toBeInTheDocument();
    expect(screen.queryByText('Çmimi njësi')).not.toBeInTheDocument();
    expect(screen.queryByText('Totali')).not.toBeInTheDocument();
    expect(screen.queryByText(/0,00 EUR|E fshehur/u)).not.toBeInTheDocument();
    expect(screen.queryByRole('group', { name: 'Veprimet e statusit' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: editorButton })).not.toBeInTheDocument();
  });

  it('allows non-financial operations without Prices.View, but not line editing', async () => {
    const posted: unknown[] = [];
    server.use(
      ...lookups(),
      detailHandler(withoutPrices(order)),
      http.post(api('/api/orders/o-1/status'), async ({ request }) => {
        posted.push(await request.json());
        return HttpResponse.json({ ...withoutPrices(order), status: 'InProgress', version: 8 });
      }),
    );
    renderRoutes('/orders/o-1', { user: allBut('Prices.View') });

    await userEvent.click(await screen.findByRole('button', { name: 'Fillo punën' }));
    expect(await screen.findByText('Në punim')).toBeInTheDocument();
    expect(posted).toEqual([{ status: 'InProgress', version: 7 }]);
    expect(screen.getByRole('button', { name: /Ndrysho të dhënat/u })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Ndrysho rreshtat/u })).not.toBeInTheDocument();
    expect(screen.getByRole('group', { name: 'Veprimet e statusit' }).textContent).toContain('Gati');
  });

  it('cancels only with a reason, in a confirmation dialog with the privacy instruction', async () => {
    const posted: unknown[] = [];
    server.use(
      ...lookups(),
      detailHandler(order),
      http.post(api('/api/orders/o-1/cancel'), async ({ request }) => {
        posted.push(await request.json());
        return HttpResponse.json({ ...order, status: 'Cancelled', version: 8 });
      }),
    );
    renderRoutes('/orders/o-1', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: 'Anulo' }));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText('Mos përfshini emrin ose të dhëna personale të pacientit në këtë fushë.')).toBeInTheDocument();
    expect(within(dialog).getByText(/Porosia nuk fshihet/u)).toBeInTheDocument();
    expect(within(dialog).getByLabelText('Arsyeja')).toHaveAttribute('maxlength', '500');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Anulo porosinë' }));
    expect(await within(dialog).findByText('Shkruani arsyen.')).toBeInTheDocument();
    expect(posted).toHaveLength(0);

    await userEvent.type(within(dialog).getByLabelText('Arsyeja'), '  Klienti e tërhoqi  ');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Anulo porosinë' }));
    expect(await screen.findByText('Anuluar')).toBeInTheDocument();
    expect(posted).toEqual([{ reason: 'Klienti e tërhoqi', version: 7 }]);
    // A cancelled order offers nothing more.
    expect(screen.queryByRole('group', { name: 'Veprimet e statusit' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: editorButton })).not.toBeInTheDocument();
  });

  it('reopens a delivered order with a reason; details and assignments stay editable, lines do not', async () => {
    const delivered: Order = { ...order, status: 'Delivered' };
    const posted: unknown[] = [];
    server.use(
      ...lookups(),
      detailHandler(delivered),
      http.post(api('/api/orders/o-1/reopen'), async ({ request }) => {
        posted.push(await request.json());
        return HttpResponse.json({ ...order, status: 'Ready', version: 8 });
      }),
    );
    renderRoutes('/orders/o-1', { user: administrator() });

    expect(await screen.findByRole('button', { name: /Ndrysho të dhënat/u })).toBeInTheDocument();
    expect(screen.queryByText('Me vonesë')).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Ndrysho punonjësit/u })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Ndrysho rreshtat/u })).not.toBeInTheDocument();
    expect(within(screen.getByRole('group', { name: 'Veprimet e statusit' })).getAllByRole('button').map((button) => button.textContent)).toEqual(['Rihap']);

    await userEvent.click(screen.getByRole('button', { name: 'Rihap' }));
    const dialog = await screen.findByRole('dialog');
    await userEvent.type(within(dialog).getByLabelText('Arsyeja'), 'Korrigjim ngjyre');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Rihap porosinë' }));
    expect(await screen.findByRole('button', { name: /Ndrysho rreshtat/u })).toBeInTheDocument();
    expect(posted).toEqual([{ reason: 'Korrigjim ngjyre', version: 7 }]);
  });

  it('explains a conflict and reloads only after warning that unsaved input is discarded, never replaying it', async () => {
    const puts: unknown[] = [];
    server.use(
      ...lookups(),
      detailHandler(order, { ...order, notes: 'Nga një tjetër', version: 9 }),
      http.put(api('/api/orders/o-1'), async ({ request }) => {
        puts.push(await request.json());
        return puts.length === 1 ? problem(409, 'concurrency_conflict') : HttpResponse.json({ ...order, notes: 'Nga një tjetër. A3', version: 10 });
      }),
    );
    renderRoutes('/orders/o-1', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: /Ndrysho të dhënat/u }));
    await userEvent.type(screen.getByLabelText('Shënime (opsionale)'), 'Ngjyra A3');
    await userEvent.click(screen.getByRole('button', { name: named('Ruaj') }));
    expect(await screen.findByText(i18n.t('orders.errors.conflict'))).toBeInTheDocument();
    expect(puts).toEqual([expect.objectContaining({ notes: 'Ngjyra A3', version: 7 })]);

    // The reload asks first; cancelling keeps the input.
    const reloadButton = within(screen.getByRole('alert')).getByRole('button', { name: 'Ringarko' });
    await userEvent.click(reloadButton);
    let warning = await screen.findByRole('tooltip');
    expect(within(warning).getByText(/Ndryshimet që nuk janë ruajtur do të hidhen/u)).toBeInTheDocument();
    await userEvent.click(within(warning).getByRole('button', { name: 'Anulo' }));
    expect(screen.getByLabelText('Shënime (opsionale)')).toHaveValue('Ngjyra A3');

    await userEvent.click(reloadButton);
    warning = await screen.findByRole('tooltip');
    await userEvent.click(within(warning).getByRole('button', { name: 'Ringarko' }));
    // The editor now shows the current order; the stale input is gone and nothing was sent.
    expect(await screen.findByText('Porosia u ringarkua. Ndryshimet e paruajtura u hodhën.')).toBeInTheDocument();
    expect(screen.getByLabelText('Shënime (opsionale)')).toHaveValue('Nga një tjetër');
    expect(screen.queryByText(i18n.t('orders.errors.conflict'))).not.toBeInTheDocument();
    expect(puts).toHaveLength(1);

    await userEvent.type(screen.getByLabelText('Shënime (opsionale)'), '. A3');
    await userEvent.click(screen.getByRole('button', { name: named('Ruaj') }));
    // The textarea also exposes its value as text: wait for the editor to close, then check the saved value.
    await waitFor(() => expect(screen.queryByLabelText('Shënime (opsionale)')).not.toBeInTheDocument());
    expect(screen.getByText('Nga një tjetër. A3').tagName).not.toBe('TEXTAREA');
    expect(puts[1]).toMatchObject({ dentistId: 'd-1', patientReference: 'AB-12', notes: 'Nga një tjetër. A3', version: 9 });
  });

  it('after a line conflict rebuilds the full line list from the current order, never sending stale lines with the new version', async () => {
    const puts: { items: { id: string | null; quantity: number }[]; version: number }[] = [];
    const current: Order = {
      ...order,
      items: [
        { ...order.items[0]!, quantity: 5 },
        { ...order.items[0]!, id: 'i-2', lineNumber: 2, productId: 'p-2', productCode: 'MOD-1', productName: 'Model studimi', quantity: 1, teeth: [], shade: null },
      ],
      version: 9,
    };
    server.use(
      ...lookups(),
      detailHandler(order, current),
      http.put(api('/api/orders/o-1/items'), async ({ request }) => {
        puts.push((await request.json()) as (typeof puts)[number]);
        return puts.length === 1 ? problem(409, 'concurrency_conflict') : HttpResponse.json({ ...current, version: 10 });
      }),
    );
    renderRoutes('/orders/o-1', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: /Ndrysho rreshtat/u }));
    const quantity = within(screen.getByRole('group', { name: 'Rreshti 1' })).getByLabelText('Sasia');
    await userEvent.clear(quantity);
    await userEvent.type(quantity, '3');
    await userEvent.click(screen.getByRole('button', { name: named('Ruaj') }));
    expect(await screen.findByText(i18n.t('orders.errors.conflict'))).toBeInTheDocument();
    expect(puts[0]).toMatchObject({ items: [{ id: 'i-1', quantity: 3 }], version: 7 });

    await userEvent.click(screen.getByRole('button', { name: 'Ringarko' }));
    const warning = await screen.findByRole('tooltip');
    await userEvent.click(within(warning).getByRole('button', { name: 'Ringarko' }));
    expect(await screen.findByText('Porosia u ringarkua. Ndryshimet e paruajtura u hodhën.')).toBeInTheDocument();
    expect(screen.getByRole('group', { name: 'Rreshti 2' })).toBeInTheDocument();
    expect(screen.queryByText(i18n.t('orders.errors.conflict'))).not.toBeInTheDocument();
    expect(within(screen.getByRole('group', { name: 'Rreshti 1' })).getByLabelText('Sasia')).toHaveValue('5');
    expect(puts).toHaveLength(1);

    await userEvent.click(screen.getByRole('button', { name: named('Ruaj') }));
    await waitFor(() => expect(puts).toHaveLength(2));
    expect(puts[1]!.version).toBe(9);
    expect(puts[1]!.items.map((item) => [item.id, item.quantity])).toEqual([
      ['i-1', 5],
      ['i-2', 1],
    ]);
  });

  it('edits lines by id without repricing existing ones, and refreshes when the status no longer allows it', async () => {
    const puts: unknown[] = [];
    const previewRequests: URL[] = [];
    server.use(
      ...lookups(previewRequests),
      detailHandler(order, { ...order, status: 'Delivered', version: 8 }),
      http.put(api('/api/orders/o-1/items'), async ({ request }) => {
        puts.push(await request.json());
        return problem(409, 'order_not_editable');
      }),
    );
    renderRoutes('/orders/o-1', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: /Ndrysho rreshtat/u }));
    const line = screen.getByRole('group', { name: 'Rreshti 1' });
    expect(within(line).getByText('Çmimi i ruajtur:')).toBeInTheDocument();
    expect(within(line).getByText('ZR-01 · Kurorë zirkoni')).toBeInTheDocument();
    const quantity = within(line).getByLabelText('Sasia');
    await userEvent.clear(quantity);
    await userEvent.type(quantity, '3');
    // Removing a tooth never changes a quantity the line already had.
    await userEvent.click(within(line).getByRole('button', { name: 'Dhëmbi 21' }));
    expect(quantity).toHaveValue('3');
    await userEvent.click(screen.getByRole('button', { name: named('Ruaj') }));

    expect((await screen.findAllByText(i18n.t('errors.orderNotEditable'))).length).toBeGreaterThanOrEqual(1);
    expect(puts).toEqual([{ items: [{ id: 'i-1', productId: 'p-1', quantity: 3, teeth: [11], arch: null, shade: 'A2', unitPrice: null }], version: 7 }]);
    expect(previewRequests).toHaveLength(0);
    expect(await screen.findByText('Dorëzuar')).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByRole('group', { name: 'Rreshti 1' })).not.toBeInTheDocument());
    expect(screen.queryByRole('button', { name: /Ndrysho rreshtat/u })).not.toBeInTheDocument();
  });

  it('replaces the assigned employees with the version shown', async () => {
    const puts: unknown[] = [];
    server.use(
      ...lookups(),
      detailHandler(order),
      http.put(api('/api/orders/o-1/assignments'), async ({ request }) => {
        puts.push(await request.json());
        return HttpResponse.json({ ...order, assignees: [{ id: 'u-1', name: 'Besa Teknike' }, { id: 'u-2', name: 'Dritan Pa Akses' }], version: 8 });
      }),
    );
    renderRoutes('/orders/o-1', { user: allBut('Orders.Edit', 'Prices.View') });

    await userEvent.click(await screen.findByRole('button', { name: /Ndrysho punonjësit/u }));
    await choose('Punonjësit', 'Dritan Pa Akses');
    await userEvent.click(screen.getByRole('button', { name: named('Ruaj') }));
    expect(await screen.findByText('Dritan Pa Akses', { selector: '.ant-tag' })).toBeInTheDocument();
    expect(puts).toEqual([{ assigneeIds: ['u-1', 'u-2'], version: 7 }]);
  });
});

describe('order audit entries', () => {
  it('labels order actions, statuses and fields, and keeps redacted amounts hidden', () => {
    const t = i18n.t.bind(i18n);
    expect(t('audit.actions.order.status_changed')).toBe('Ndryshim statusi të porosisë');
    expect(t('audit.actions.order.cancelled')).toBe('Anulim porosie');
    expect(t('audit.entityTypes.order')).toBe('Porosi');
    expect(describeChanges('{"number":"ORD-2026-00001","status":{"from":"Delivered","to":"Ready"},"reason":"Korrigjim"}', t)).toEqual([
      'Numri: ORD-2026-00001',
      'Statusi: Dorëzuar → Gati',
      'Arsyeja: Korrigjim',
    ]);
    // As GET /api/audit returns order.items_updated without Prices.View.
    expect(describeChanges('{"number":"ORD-2026-00001","itemCountChanged":true,"addedCount":1,"totalChanged":true}', t)).toEqual([
      'Numri: ORD-2026-00001',
      'Numri i rreshtave: u ndryshua',
      'Rreshta të shtuar: 1',
      'Totali: u ndryshua',
    ]);
  });
});
