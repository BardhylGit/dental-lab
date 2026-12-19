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
import type { Quotation, QuotationSummary } from './quotationsApi';

/** The displayed amount as Testing Library reads it (Intl groups with a non-breaking space). */
const formatAmount = (...args: Parameters<typeof format>) => format(...args).replace(/\s/gu, ' ');

const allBut = (...excluded: Permission[]) => administrator({ permissions: permissionCatalog.filter((permission) => !excluded.includes(permission)) });
const user = (...permissions: Permission[]) => testUser({ permissions });

const draft: Quotation = {
  id: 'q-1',
  number: null,
  status: 'Draft',
  customer: { id: 'c-1', name: 'Klinika Dent' },
  dentist: { id: 'd-1', name: 'Dr. Elira' },
  patientReference: 'AB-12',
  sourceOrder: null,
  currency: 'EUR',
  issueDate: null,
  validUntil: '2027-01-31',
  notes: null,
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
  total: 200,
  createdAt: '2026-12-10T08:00:00Z',
  updatedAt: '2026-12-10T08:00:00Z',
  issuedAt: null,
  version: 3,
  convertedOrder: null,
};

const issued: Quotation = { ...draft, number: 'QUO-2026-00001', status: 'Issued', issueDate: '2026-12-11', issuedAt: '2026-12-11T09:00:00Z', version: 4 };

const convertedOrder = { id: 'o-9', number: 'ORD-2026-00009' };

/** The quotation as the API returns it without Prices.View: no amounts at all. */
function withoutPrices(value: Quotation): Quotation {
  const copy: { -readonly [K in keyof Quotation]: Quotation[K] } = { ...value };
  delete copy.total;
  copy.items = value.items.map((item) => {
    const line: { -readonly [K in keyof typeof item]: (typeof item)[K] } = { ...item };
    delete line.prices;
    return line;
  });
  return copy;
}

const summary = (value: Quotation): QuotationSummary => ({
  id: value.id,
  number: value.number,
  status: value.status,
  customer: value.customer,
  dentist: value.dentist,
  patientReference: value.patientReference,
  sourceOrder: value.sourceOrder,
  currency: value.currency,
  issueDate: value.issueDate,
  validUntil: value.validUntil,
  itemCount: value.items.length,
  ...(value.total === undefined ? {} : { total: value.total }),
  createdAt: value.createdAt,
  convertedOrder: value.convertedOrder ?? null,
});

const order: Order = {
  id: 'o-1',
  number: 'ORD-2026-00001',
  customer: { id: 'c-1', name: 'Klinika Dent' },
  dentist: null,
  patientReference: null,
  receivedDate: '2026-12-01',
  dueDate: null,
  notes: null,
  currency: 'EUR',
  status: 'Pending',
  items: [],
  assignees: [],
  total: 0,
  createdAt: '2026-12-01T08:00:00Z',
  updatedAt: '2026-12-01T08:00:00Z',
  version: 2,
  sourceQuotation: null,
};

const customers = [
  { id: 'c-1', name: 'Klinika Dent', businessIdentifier: null, phone: null, email: null, defaultCurrency: 'EUR', isActive: true, dentistCount: 1 },
  { id: 'c-2', name: 'Studio Smile', businessIdentifier: null, phone: null, email: null, defaultCurrency: 'ALL', isActive: true, dentistCount: 0 },
];

const products = [
  { id: 'p-1', code: 'ZR-01', name: 'Kurorë zirkoni', unit: 'copë', category: null, isActive: true, version: 1 },
  { id: 'p-2', code: 'MOD-1', name: 'Model studimi', unit: 'copë', category: null, isActive: true, version: 1 },
];

const previews: Record<string, PricePreviewItem> = {
  'p-1': { productId: 'p-1', standardPrice: 120, suggestedPrice: 0, source: 'Customer' },
  'p-2': { productId: 'p-2', standardPrice: null, suggestedPrice: null, source: null },
};

const paged = <T,>(items: T[]) => ({ items, page: 1, pageSize: 20, totalCount: items.length });

/** Lookups for the quotation editors; the price preview is the quotation endpoint (no order endpoint is handled). */
function lookups(previewRequests: URL[] = []) {
  return [
    http.get(api('/api/customers'), () => HttpResponse.json(paged(customers))),
    http.get(api('/api/customers/c-1/dentists'), () =>
      HttpResponse.json([{ id: 'd-1', customerId: 'c-1', fullName: 'Dr. Elira', phone: null, email: null, isActive: true, version: 1 }]),
    ),
    http.get(api('/api/customers/c-2/dentists'), () => HttpResponse.json([])),
    http.get(api('/api/products'), () => HttpResponse.json(paged(products))),
    http.get(api('/api/orders/:orderId/attachments'), () => HttpResponse.json([])),
    http.get(api('/api/quotations/price-preview'), ({ request }) => {
      const url = new URL(request.url);
      previewRequests.push(url);
      return HttpResponse.json(url.searchParams.getAll('productIds').map((id) => previews[id]).filter(Boolean));
    }),
  ];
}

/** `GET /api/quotations/:id` answering with the current value (tests change it as the server would). */
function detail(state: { current: Quotation }) {
  return http.get(api(`/api/quotations/${state.current.id}`), () => HttpResponse.json(state.current));
}

/** A button's exact name; Ant Design keeps its (animated) loading icon in jsdom once a request ran. */
const named = (label: string) => new RegExp(`^(loading )?${label}$`, 'u');

const selectText = (label: string) => screen.getByLabelText(label).closest('.ant-select');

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
const createObjectURL = vi.fn<(blob: Blob) => string>(() => 'blob:quotation');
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

describe('quotation navigation', () => {
  it('shows "Preventivët" only with Quotations.View, and guards every quotation route by permission', async () => {
    server.use(http.get(api('/api/quotations'), () => HttpResponse.json(paged([summary(draft)]))));
    renderRoutes('/quotations', { user: user('Quotations.View') });
    expect(await screen.findByRole('heading', { name: 'Preventivët' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Preventivët' })).toBeInTheDocument();
    // No creation without Quotations.Manage.
    expect(screen.queryByRole('button', { name: /Preventiv i ri/u })).not.toBeInTheDocument();
  });

  it('denies the list without Quotations.View and creation without Quotations.Manage', async () => {
    const first = renderRoutes('/quotations', { user: user('Orders.View') });
    expect(await screen.findByText('Nuk keni akses')).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Preventivët' })).not.toBeInTheDocument();
    first.unmount();

    renderRoutes('/quotations/new', { user: user('Quotations.View', 'Prices.View') });
    expect(await screen.findByText('Nuk keni akses')).toBeInTheDocument();
  });
});

describe('quotation list', () => {
  it('lists drafts, issued and converted quotations with references, and filters and pages on the server', async () => {
    const requests: URL[] = [];
    const converted = { ...summary(issued), id: 'q-2', convertedOrder };
    const fromOrder = { ...summary(issued), id: 'q-3', number: 'QUO-2026-00002', currency: 'ALL' as const, total: 0, sourceOrder: { id: 'o-1', number: 'ORD-2026-00001' } };
    server.use(
      ...lookups(),
      http.get(api('/api/quotations'), ({ request }) => {
        const url = new URL(request.url);
        requests.push(url);
        return HttpResponse.json({ items: [summary(draft), converted, fromOrder], page: Number(url.searchParams.get('page')), pageSize: 20, totalCount: 45 });
      }),
    );
    renderRoutes('/quotations', { user: administrator() });

    const draftRow = (await screen.findByRole('link', { name: 'Draft (pa numër)' })).closest('tr')!;
    expect(within(draftRow).getByText('Draft')).toBeInTheDocument();
    expect(within(draftRow).getByText('31.01.2027')).toBeInTheDocument();
    expect(within(draftRow).getByText(formatAmount(200, 'EUR'))).toBeInTheDocument();
    // Patient references are not listed.
    expect(screen.queryByText('AB-12')).not.toBeInTheDocument();

    const convertedRow = screen.getByRole('link', { name: 'QUO-2026-00001' }).closest('tr')!;
    expect(within(convertedRow).getByText('Lëshuar')).toBeInTheDocument();
    expect(within(convertedRow).getByText('Konvertuar në porosi')).toBeInTheDocument();
    expect(within(convertedRow).getByRole('link', { name: 'ORD-2026-00009' })).toHaveAttribute('href', '/orders/o-9');
    const fromOrderRow = screen.getByRole('link', { name: 'QUO-2026-00002' }).closest('tr')!;
    expect(within(fromOrderRow).getByRole('link', { name: 'ORD-2026-00001' })).toHaveAttribute('href', '/orders/o-1');
    expect(within(fromOrderRow).getByText('0 ALL')).toBeInTheDocument();
    expect(requests.at(-1)?.search).toBe('?page=1&pageSize=20');

    await userEvent.click(within(screen.getByRole('listitem', { name: '2' })).getByText('2'));
    await waitFor(() => expect(requests.at(-1)?.searchParams.get('page')).toBe('2'));
    await userEvent.type(screen.getByLabelText('Kërko sipas numrit, klientit ose referencës'), 'QUO{Enter}');
    await waitFor(() => expect(requests.at(-1)?.searchParams.get('search')).toBe('QUO'));
    expect(requests.at(-1)?.searchParams.get('page')).toBe('1');
    await choose('Statusi', 'Lëshuar');
    await waitFor(() => expect(requests.at(-1)?.searchParams.get('status')).toBe('Issued'));
    await choose('Monedha', 'EUR (euro)');
    await waitFor(() => expect(requests.at(-1)?.searchParams.get('currency')).toBe('EUR'));
    await choose('Klienti', 'Studio Smile');
    await waitFor(() => expect(requests.at(-1)?.searchParams.get('customerId')).toBe('c-2'));
    fireEvent.change(screen.getByLabelText('Lëshuar nga data'), { target: { value: '2026-12-01' } });
    await waitFor(() => expect(requests.at(-1)?.searchParams.get('issueDateFrom')).toBe('2026-12-01'));
    fireEvent.change(screen.getByLabelText('Lëshuar deri në datën'), { target: { value: '2026-12-31' } });
    await waitFor(() => expect(requests.at(-1)?.searchParams.get('issueDateTo')).toBe('2026-12-31'));

    // An inverted range is explained and never sent.
    const sent = requests.length;
    fireEvent.change(screen.getByLabelText('Lëshuar deri në datën'), { target: { value: '2026-11-01' } });
    expect(await screen.findByRole('alert')).toHaveTextContent('Data e fundit nuk mund të jetë para datës së fillimit.');
    await sleep(100);
    expect(requests).toHaveLength(sent);
  });

  it('omits totals (never 0) without Prices.View and shows linked order numbers without links without Orders.View', async () => {
    server.use(http.get(api('/api/quotations'), () => HttpResponse.json(paged([summary(withoutPrices({ ...issued, convertedOrder }))]))));
    renderRoutes('/quotations', { user: user('Quotations.View') });

    const row = (await screen.findByRole('link', { name: 'QUO-2026-00001' })).closest('tr')!;
    expect(within(row).getByText('EUR')).toBeInTheDocument();
    expect(screen.queryByText('Totali')).not.toBeInTheDocument();
    expect(within(row).queryByText(/0,00|200/u)).not.toBeInTheDocument();
    expect(within(row).getByText('ORD-2026-00009')).toBeInTheDocument();
    expect(within(row).queryByRole('link', { name: 'ORD-2026-00009' })).not.toBeInTheDocument();
  });
});

describe('quotation creation', () => {
  it('creates a direct draft with the quotation price preview (no order permission), an explicit 0 and the default currency', async () => {
    const captured: Captured = { bodies: [], keys: [] };
    const previewRequests: URL[] = [];
    const state = { current: draft };
    server.use(...lookups(previewRequests), capture('/api/quotations', captured, () => HttpResponse.json(draft, { status: 201 })), detail(state));
    renderRoutes('/quotations/new', {
      user: user('Quotations.View', 'Quotations.Manage', 'Prices.View', 'Prices.Override', 'Customers.View', 'Products.View'),
    });

    await screen.findByRole('heading', { name: 'Preventiv i ri' });
    await choose('Klienti', 'Klinika Dent');
    expect(selectText('Monedha')).toHaveTextContent('EUR (euro)');
    await choose('Produkti', 'ZR-01 · Kurorë zirkoni');
    await userEvent.click(screen.getByRole('button', { name: 'Dhëmbi 11' }));
    // A customer price of 0 is a real price (not missing), shown as a preview only.
    expect(await screen.findByText('Çmim individual')).toBeInTheDocument();
    expect(screen.getAllByText(formatAmount(0, 'EUR')).length).toBeGreaterThanOrEqual(1);
    expect(screen.getByText(/Shumat para ruajtjes janë paraprake/u)).toBeInTheDocument();
    expect(previewRequests.at(-1)?.searchParams.get('currency')).toBe('EUR');

    await userEvent.click(screen.getByRole('button', { name: /Shto rresht/u }));
    const second = screen.getByRole('group', { name: 'Rreshti 2' });
    await choose(within(second).getByLabelText('Produkti'), 'MOD-1 · Model studimi');
    // Missing differs from 0: a manual price is allowed with Prices.Override, also 0.
    expect(await within(second).findByText('Pa çmim')).toBeInTheDocument();
    await userEvent.type(within(second).getByLabelText('Çmim manual'), '0');
    fireEvent.change(screen.getByLabelText('Vlefshmëria (opsionale)'), { target: { value: '2027-01-31' } });
    await userEvent.click(screen.getByRole('button', { name: named('Ruaj preventivin') }));

    expect(await screen.findByRole('heading', { name: 'Preventiv draft' })).toBeInTheDocument();
    expect(captured.keys[0]).toBeNull();
    expect(captured.bodies[0]).toEqual({
      customerId: 'c-1',
      dentistId: null,
      currency: 'EUR',
      patientReference: null,
      validUntil: '2027-01-31',
      notes: null,
      items: [
        { productId: 'p-1', quantity: 1, teeth: [11], arch: null, shade: null, unitPrice: null },
        { productId: 'p-2', quantity: 1, teeth: [], arch: null, shade: null, unitPrice: 0 },
      ],
    });
  });

  it('shows a missing price without Prices.Override with quotation wording and no manual input', async () => {
    server.use(...lookups());
    renderRoutes('/quotations/new', { user: allBut('Prices.Override') });

    await screen.findByRole('heading', { name: 'Preventiv i ri' });
    await choose('Klienti', 'Studio Smile');
    expect(selectText('Monedha')).toHaveTextContent('ALL (lek)');
    await choose('Produkti', 'MOD-1 · Model studimi');
    expect(await screen.findByText('Pa çmim: preventivi nuk mund të ruhet pa një çmim të konfiguruar.')).toBeInTheDocument();
    expect(screen.queryByLabelText('Çmim manual')).not.toBeInTheDocument();
  });

  it('never retries an uncertain creation automatically, points to the list and asks before saving again', async () => {
    const captured: Captured = { bodies: [], keys: [] };
    server.use(
      ...lookups(),
      capture('/api/quotations', captured, async () => {
        await delay(50);
        return problem(500, 'internal_error');
      }),
    );
    renderRoutes('/quotations/new', { user: administrator() });

    await screen.findByRole('heading', { name: 'Preventiv i ri' });
    await choose('Klienti', 'Klinika Dent');
    await choose('Produkti', 'ZR-01 · Kurorë zirkoni');
    const save = screen.getByRole('button', { name: named('Ruaj preventivin') });
    await userEvent.click(save);
    // A second click while the request is in flight sends nothing.
    fireEvent.click(save);
    expect(await screen.findByText('Nuk dihet nëse preventivi u krijua')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Kontrollo listën e preventivave' })).toHaveAttribute('href', '/quotations');
    await sleep(200);
    expect(captured.bodies).toHaveLength(1);

    await userEvent.click(screen.getByRole('button', { name: named('Ruaj preventivin') }));
    expect(await screen.findByText('Të ruhet përsëri?')).toBeInTheDocument();
    expect(captured.bodies).toHaveLength(1);
    await userEvent.click(screen.getByRole('button', { name: 'Ruaj përsëri' }));
    await waitFor(() => expect(captured.bodies).toHaveLength(2));
  });

  it('creates a draft from an order through the order details action, and opens it with the source order link', async () => {
    const captured: Captured = { bodies: [], keys: [] };
    const fromOrder: Quotation = { ...draft, sourceOrder: { id: 'o-1', number: 'ORD-2026-00001' } };
    const state = { current: fromOrder };
    server.use(
      ...lookups(),
      http.get(api('/api/orders/o-1'), () => HttpResponse.json(order)),
      capture('/api/quotations/from-order', captured, () => HttpResponse.json(fromOrder, { status: 201 })),
      detail(state),
    );
    renderRoutes('/orders/o-1', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: 'Krijo preventiv' }));
    expect(await screen.findByRole('heading', { name: 'Preventiv nga porosia' })).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText('Vlefshmëria (opsionale)'), { target: { value: '2027-01-31' } });
    await userEvent.click(screen.getByRole('button', { name: named('Krijo preventivin') }));

    expect(await screen.findByRole('heading', { name: 'Preventiv draft' })).toBeInTheDocument();
    expect(captured.bodies).toEqual([{ orderId: 'o-1', validUntil: '2027-01-31', notes: null }]);
    expect(screen.getByRole('link', { name: 'ORD-2026-00001' })).toHaveAttribute('href', '/orders/o-1');
    // A quotation created from an order is never converted.
    expect(screen.queryByRole('button', { name: 'Krijo porosi' })).not.toBeInTheDocument();
  });

  it('offers no quotation for a cancelled order and explains the backend refusal', async () => {
    server.use(...lookups(), http.get(api('/api/orders/o-1'), () => HttpResponse.json({ ...order, status: 'Cancelled' })));
    const first = renderRoutes('/orders/o-1', { user: administrator() });
    expect(await screen.findByRole('heading', { name: 'Porosia ORD-2026-00001' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Krijo preventiv' })).not.toBeInTheDocument();
    first.unmount();

    // The order was cancelled meanwhile: the backend refuses with its stable code.
    server.use(
      http.get(api('/api/orders/o-1'), () => HttpResponse.json(order)),
      http.post(api('/api/quotations/from-order'), () => problem(409, 'quotation_source_order_cancelled')),
    );
    renderRoutes('/quotations/from-order/o-1', { user: administrator() });
    await userEvent.click(await screen.findByRole('button', { name: named('Krijo preventivin') }));
    expect(await screen.findByText('Nuk mund të krijohet preventiv nga një porosi e anuluar.')).toBeInTheDocument();
    expect(screen.queryByText('Nuk dihet nëse preventivi u krijua')).not.toBeInTheDocument();
  });

  it('shows the source quotation on order details as a link, only with Quotations.View, also after an edit', async () => {
    const converted: Order = { ...order, sourceQuotation: { id: 'q-2', number: 'QUO-2026-00001' } };
    server.use(
      ...lookups(),
      http.get(api('/api/orders/o-1'), () => HttpResponse.json(converted)),
      http.put(api('/api/orders/o-1'), () => HttpResponse.json({ ...converted, notes: 'Shënim', version: 3, sourceQuotation: null })),
      http.get(api('/api/orders/assignable-users'), () => HttpResponse.json(paged([]))),
    );
    const first = renderRoutes('/orders/o-1', { user: administrator() });
    expect(await screen.findByRole('link', { name: 'QUO-2026-00001' })).toHaveAttribute('href', '/quotations/q-2');
    expect(screen.getByText(/Preventivi burimor/u)).toBeInTheDocument();

    // A mutation response has no reference; the (immutable) link stays.
    await userEvent.click(screen.getByRole('button', { name: /Ndrysho të dhënat/u }));
    await userEvent.type(screen.getByLabelText('Shënime (opsionale)'), 'Shënim');
    await userEvent.click(screen.getByRole('button', { name: named('Ruaj') }));
    // A controlled textarea also exposes its value as text, so `findByText` could return the editor's
    // textarea before the save completes (and it is detached once the editor closes). Wait for the
    // editor to close, then check the saved value in the read-only details.
    await waitFor(() => expect(screen.queryByLabelText('Shënime (opsionale)')).not.toBeInTheDocument());
    expect(screen.getByText('Shënim').tagName).not.toBe('TEXTAREA');
    expect(screen.getByRole('link', { name: 'QUO-2026-00001' })).toBeInTheDocument();
    first.unmount();

    renderRoutes('/orders/o-1', { user: user('Orders.View') });
    expect(await screen.findByRole('heading', { name: 'Porosia ORD-2026-00001' })).toBeInTheDocument();
    expect(screen.queryByText('QUO-2026-00001')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Krijo preventiv' })).not.toBeInTheDocument();
  });
});

describe('quotation draft editing', () => {
  it('saves details with the version shown and, after a conflict, reloads only after a warning and rebuilds the editor', async () => {
    const state = { current: draft };
    const bodies: unknown[] = [];
    let conflict = true;
    server.use(
      ...lookups(),
      detail(state),
      http.put(api('/api/quotations/q-1'), async ({ request }) => {
        const body = (await request.json()) as { notes: string | null };
        bodies.push(body);
        if (conflict) {
          conflict = false;
          state.current = { ...draft, notes: 'Nga dikush tjetër', version: 5 };
          return problem(409, 'concurrency_conflict');
        }

        state.current = { ...state.current, notes: body.notes, version: 6 };
        return HttpResponse.json(state.current);
      }),
    );
    renderRoutes('/quotations/q-1', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: /Ndrysho të dhënat/u }));
    await userEvent.type(screen.getByLabelText('Shënime (opsionale)'), 'Imi');
    await userEvent.click(screen.getByRole('button', { name: named('Ruaj') }));
    expect(await screen.findByText(/Preventivi është ndryshuar ndërkohë/u)).toBeInTheDocument();
    expect(bodies[0]).toMatchObject({ notes: 'Imi', version: 3 });

    await userEvent.click(within(screen.getByRole('alert')).getByRole('button', { name: 'Ringarko' }));
    expect(await screen.findByText('Të ringarkohet preventivi?')).toBeInTheDocument();
    expect(screen.getByText(/Ndryshimet që nuk janë ruajtur do të hidhen/u)).toBeInTheDocument();
    const confirm = screen.getAllByRole('button', { name: 'Ringarko' });
    await userEvent.click(confirm[confirm.length - 1]!);

    // The editor is rebuilt from the reloaded quotation: the stale input is gone, the new version is used.
    await waitFor(() => expect(screen.getByLabelText('Shënime (opsionale)')).toHaveValue('Nga dikush tjetër'));
    await userEvent.click(screen.getByRole('button', { name: named('Ruaj') }));
    await waitFor(() => expect(bodies).toHaveLength(2));
    expect(bodies[1]).toMatchObject({ notes: 'Nga dikush tjetër', version: 5 });
  });

  it('edits draft lines with existing snapshots kept, and offers no editing for issued or cancelled quotations', async () => {
    const state = { current: draft };
    const bodies: unknown[] = [];
    server.use(
      ...lookups(),
      detail(state),
      http.put(api('/api/quotations/q-1/items'), async ({ request }) => {
        bodies.push(await request.json());
        state.current = { ...draft, version: 4 };
        return HttpResponse.json(state.current);
      }),
    );
    const first = renderRoutes('/quotations/q-1', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: /Ndrysho rreshtat/u }));
    expect(screen.getByText('Çmimi i ruajtur:')).toBeInTheDocument();
    const quantity = screen.getByLabelText('Sasia');
    await userEvent.clear(quantity);
    await userEvent.type(quantity, '3');
    await userEvent.click(screen.getByRole('button', { name: named('Ruaj') }));
    await waitFor(() => expect(bodies).toHaveLength(1));
    expect(bodies[0]).toEqual({ items: [{ id: 'i-1', productId: 'p-1', quantity: 3, teeth: [11, 21], arch: null, shade: 'A2', unitPrice: null }], version: 3 });
    first.unmount();

    for (const readOnly of [issued, { ...issued, status: 'Cancelled' as const }]) {
      state.current = readOnly;
      const view = renderRoutes('/quotations/q-1', { user: administrator() });
      expect(await screen.findByRole('heading', { name: 'Preventivi QUO-2026-00001' })).toBeInTheDocument();
      expect(screen.queryByRole('button', { name: /Ndrysho të dhënat/u })).not.toBeInTheDocument();
      expect(screen.queryByRole('button', { name: /Ndrysho rreshtat/u })).not.toBeInTheDocument();
      expect(screen.queryByRole('button', { name: 'Lësho preventivin' })).not.toBeInTheDocument();
      view.unmount();
    }
  });
});

describe('quotation issuance', () => {
  it('confirms, then retries an uncertain issue only explicitly with the same key and version', async () => {
    const captured: Captured = { bodies: [], keys: [] };
    const state = { current: draft };
    server.use(
      ...lookups(),
      detail(state),
      capture(
        '/api/quotations/q-1/issue',
        captured,
        () => problem(500, 'internal_error'),
        () => HttpResponse.error(),
        () => {
          state.current = issued;
          return HttpResponse.json(issued);
        },
      ),
    );
    renderRoutes('/quotations/q-1', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: 'Lësho preventivin' }));
    expect(await screen.findByText(/merr numrin e radhës/u)).toBeInTheDocument();
    expect(screen.getByText(/nuk mund të ndryshohen më/u)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: named('Lësho') }));

    expect(await screen.findByText('Nuk dihet nëse preventivi u lëshua')).toBeInTheDocument();
    await sleep(200);
    expect(captured.bodies).toHaveLength(1);
    // No new attempt (new key) while this one is unresolved.
    expect(screen.getByRole('button', { name: 'Lësho preventivin' })).toBeDisabled();

    await userEvent.click(screen.getByRole('button', { name: 'Provo përsëri të njëjtin lëshim' }));
    await waitFor(() => expect(captured.bodies).toHaveLength(2));
    expect(await screen.findByText('Nuk dihet nëse preventivi u lëshua')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: named('Provo përsëri të njëjtin lëshim') }));

    expect(await screen.findByRole('heading', { name: 'Preventivi QUO-2026-00001' })).toBeInTheDocument();
    expect(captured.bodies).toEqual([{ version: 3 }, { version: 3 }, { version: 3 }]);
    expect(captured.keys[0]).toMatch(/^[0-9a-f-]{36}$/u);
    expect(new Set(captured.keys).size).toBe(1);
    // Issued: number and date shown, editing gone, the PDF offered.
    expect(screen.getByText('11.12.2026')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Ndrysho të dhënat/u })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Shkarko PDF/u })).toBeInTheDocument();
  });

  it('keeps the issue unresolved when a retry is refused for authorization, which proves nothing', async () => {
    const captured: Captured = { bodies: [], keys: [] };
    server.use(...lookups(), detail({ current: draft }), capture('/api/quotations/q-1/issue', captured, () => HttpResponse.error(), () => problem(403, 'forbidden')));
    renderRoutes('/quotations/q-1', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: 'Lësho preventivin' }));
    await userEvent.click(screen.getByRole('button', { name: named('Lësho') }));
    await userEvent.click(await screen.findByRole('button', { name: 'Provo përsëri të njëjtin lëshim' }));
    await waitFor(() => expect(captured.bodies).toHaveLength(2));
    expect(await screen.findByText('Nuk keni leje për këtë veprim.')).toBeInTheDocument();
    expect(screen.getByText('Nuk dihet nëse preventivi u lëshua')).toBeInTheDocument();
    expect(new Set(captured.keys).size).toBe(1);
  });

  it('needs Quotations.Issue and Prices.View, and explains incomplete laboratory settings', async () => {
    server.use(...lookups(), detail({ current: draft }), http.post(api('/api/quotations/q-1/issue'), () => problem(409, 'laboratory_settings_incomplete')));
    const first = renderRoutes('/quotations/q-1', { user: allBut('Quotations.Issue') });
    expect(await screen.findByRole('heading', { name: 'Preventiv draft' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Lësho preventivin' })).not.toBeInTheDocument();
    first.unmount();

    renderRoutes('/quotations/q-1', { user: administrator() });
    await userEvent.click(await screen.findByRole('button', { name: 'Lësho preventivin' }));
    await userEvent.click(screen.getByRole('button', { name: named('Lësho') }));
    expect(await screen.findByText('Plotësoni emrin e laboratorit te Konfigurimet përpara lëshimit.')).toBeInTheDocument();
    expect(screen.queryByText('Nuk dihet nëse preventivi u lëshua')).not.toBeInTheDocument();
  });
});

describe('quotation cancellation', () => {
  it('cancels an issued quotation with a non-blank reason and keeps its number and PDF', async () => {
    const state = { current: issued };
    const bodies: unknown[] = [];
    server.use(
      ...lookups(),
      detail(state),
      http.post(api('/api/quotations/q-1/cancel'), async ({ request }) => {
        bodies.push(await request.json());
        state.current = { ...issued, status: 'Cancelled', version: 5 };
        return HttpResponse.json(state.current);
      }),
    );
    renderRoutes('/quotations/q-1', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: 'Anulo preventivin' }));
    expect(screen.getByText(/ruan numrin, vlerat dhe PDF-në origjinale/u)).toBeInTheDocument();
    const dialog = screen.getByRole('dialog');
    await userEvent.click(within(dialog).getByRole('button', { name: named('Anulo preventivin') }));
    expect(await screen.findByText('Shkruani arsyen.')).toBeInTheDocument();
    expect(bodies).toHaveLength(0);

    await userEvent.type(screen.getByLabelText('Arsyeja'), '  Klienti refuzoi  ');
    await userEvent.click(within(dialog).getByRole('button', { name: named('Anulo preventivin') }));
    await waitFor(() => expect(bodies).toEqual([{ reason: 'Klienti refuzoi', version: 4 }]));
    expect(await screen.findByText('Anuluar')).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Preventivi QUO-2026-00001' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Shkarko PDF/u })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Anulo preventivin' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Fshi/u })).not.toBeInTheDocument();
  });
});

describe('quotation conversion', () => {
  it('converts once with an explicit retry of the same key, then shows the order and hides convert and cancel', async () => {
    const captured: Captured = { bodies: [], keys: [] };
    const state = { current: issued };
    server.use(
      ...lookups(),
      detail(state),
      capture(
        '/api/quotations/q-1/convert-to-order',
        captured,
        () => problem(502, 'internal_error'),
        () => {
          state.current = { ...issued, convertedOrder };
          return HttpResponse.json({ ...order, id: 'o-9', number: 'ORD-2026-00009' }, { status: 201 });
        },
      ),
    );
    renderRoutes('/quotations/q-1', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: 'Krijo porosi' }));
    expect(screen.getByText(/Konvertimi bëhet vetëm një herë/u)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: named('Krijo porosinë') }));
    expect(await screen.findByText('Nuk dihet nëse porosia u krijua')).toBeInTheDocument();
    await sleep(200);
    expect(captured.bodies).toHaveLength(1);
    expect(screen.getByRole('button', { name: 'Krijo porosi' })).toBeDisabled();
    // An unresolved conversion blocks cancellation too.
    expect(screen.getByRole('button', { name: 'Anulo preventivin' })).toBeDisabled();

    await userEvent.click(screen.getByRole('button', { name: 'Provo përsëri të njëjtin konvertim' }));
    expect(await screen.findByRole('link', { name: 'ORD-2026-00009' })).toHaveAttribute('href', '/orders/o-9');
    expect(captured.bodies).toEqual([{ version: 4 }, { version: 4 }]);
    expect(new Set(captured.keys).size).toBe(1);
    expect(screen.getByText('Lëshuar')).toBeInTheDocument();
    expect(screen.getByText('Konvertuar në porosi')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Krijo porosi' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Anulo preventivin' })).not.toBeInTheDocument();
    expect(screen.queryByText('Nuk dihet nëse porosia u krijua')).not.toBeInTheDocument();
  });

  it('converts without Orders.View (no link to the order) and needs Orders.Create', async () => {
    const state = { current: issued };
    server.use(
      ...lookups(),
      detail(state),
      http.post(api('/api/quotations/q-1/convert-to-order'), () => {
        state.current = { ...issued, convertedOrder };
        return HttpResponse.json({ ...order, id: 'o-9', number: 'ORD-2026-00009' }, { status: 201 });
      }),
    );
    const first = renderRoutes('/quotations/q-1', { user: user('Quotations.View', 'Orders.Create', 'Prices.View') });
    await userEvent.click(await screen.findByRole('button', { name: 'Krijo porosi' }));
    await userEvent.click(screen.getByRole('button', { name: named('Krijo porosinë') }));
    expect(await screen.findByText('ORD-2026-00009')).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'ORD-2026-00009' })).not.toBeInTheDocument();
    first.unmount();

    state.current = issued;
    renderRoutes('/quotations/q-1', { user: user('Quotations.View', 'Orders.View', 'Prices.View') });
    expect(await screen.findByRole('heading', { name: 'Preventivi QUO-2026-00001' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Krijo porosi' })).not.toBeInTheDocument();
  });

  it('explains an earlier conversion by someone else and reloads the quotation', async () => {
    const state = { current: issued };
    server.use(
      ...lookups(),
      detail(state),
      http.post(api('/api/quotations/q-1/convert-to-order'), () => {
        state.current = { ...issued, convertedOrder };
        return problem(409, 'quotation_already_converted');
      }),
    );
    renderRoutes('/quotations/q-1', { user: administrator() });
    await userEvent.click(await screen.findByRole('button', { name: 'Krijo porosi' }));
    await userEvent.click(screen.getByRole('button', { name: named('Krijo porosinë') }));
    expect(await screen.findByText(/është konvertuar tashmë në porosi/u)).toBeInTheDocument();
    expect(await screen.findByRole('link', { name: 'ORD-2026-00009' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Krijo porosi' })).not.toBeInTheDocument();
  });
});

describe('quotation PDF', () => {
  it('downloads the PDF as a Blob under a safe name from the number and revokes the object URL', async () => {
    const accepts: (string | null)[] = [];
    server.use(
      ...lookups(),
      detail({ current: issued }),
      http.get(api('/api/quotations/q-1/pdf'), ({ request }) => {
        accepts.push(request.headers.get('Accept'));
        return new HttpResponse(new Uint8Array([37, 80, 68, 70]), {
          headers: { 'Content-Type': 'application/pdf', 'Content-Disposition': 'attachment; filename="../../evil.exe"' },
        });
      }),
    );
    const clicks: HTMLAnchorElement[] = [];
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) {
      clicks.push(this);
    });
    renderRoutes('/quotations/q-1', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: /Shkarko PDF/u }));
    await waitFor(() => expect(clicks).toHaveLength(1));
    expect(clicks[0]!.download).toBe('QUO-2026-00001.pdf');
    const blob = createObjectURL.mock.calls[0]![0];
    expect(new Uint8Array(await blob.arrayBuffer())).toEqual(new Uint8Array([37, 80, 68, 70]));
    await waitFor(() => expect(revokeObjectURL).toHaveBeenCalledWith('blob:quotation'));
    expect(accepts[0]).toContain('application/pdf');
  });

  it('shows a pending PDF as "being prepared" and allows a retry only after Retry-After, without polling', async () => {
    let calls = 0;
    server.use(
      ...lookups(),
      detail({ current: { ...issued, status: 'Cancelled' } }),
      http.get(api('/api/quotations/q-1/pdf'), () => {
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
    renderRoutes('/quotations/q-1', { user: administrator() });

    // A cancelled quotation that was issued keeps its original PDF.
    await userEvent.click(await screen.findByRole('button', { name: /Shkarko PDF/u }));
    expect(await screen.findByText('PDF-ja po përgatitet')).toBeInTheDocument();
    expect(screen.getByText(/Preventivi është i rregullt/u)).toBeInTheDocument();
    expect(screen.queryByText('PDF-ja nuk u shkarkua.')).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Shkarko PDF/u })).toBeDisabled();

    await waitFor(() => expect(screen.getByRole('button', { name: /Shkarko PDF/u })).toBeEnabled(), { timeout: 3000 });
    expect(calls).toBe(1);
    await userEvent.click(screen.getByRole('button', { name: /Shkarko PDF/u }));
    await waitFor(() => expect(createObjectURL).toHaveBeenCalledTimes(1));
    expect(calls).toBe(2);
  });

  it('offers no PDF for drafts (also cancelled ones) or without Prices.View, and explains download failures', async () => {
    const state = { current: draft };
    server.use(...lookups(), detail(state), http.get(api('/api/quotations/q-1/pdf'), () => problem(409, 'quotation_not_issued')));
    for (const current of [draft, { ...draft, status: 'Cancelled' as const }]) {
      state.current = current;
      const view = renderRoutes('/quotations/q-1', { user: administrator() });
      expect(await screen.findByRole('heading', { name: 'Preventiv draft' })).toBeInTheDocument();
      expect(screen.queryByRole('button', { name: /Shkarko PDF/u })).not.toBeInTheDocument();
      view.unmount();
    }

    state.current = withoutPrices(issued);
    const noPrices = renderRoutes('/quotations/q-1', { user: user('Quotations.View') });
    expect(await screen.findByRole('heading', { name: 'Preventivi QUO-2026-00001' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Shkarko PDF/u })).not.toBeInTheDocument();
    noPrices.unmount();

    state.current = issued;
    renderRoutes('/quotations/q-1', { user: administrator() });
    await userEvent.click(await screen.findByRole('button', { name: /Shkarko PDF/u }));
    expect(await screen.findByText('PDF-ja nuk u shkarkua.')).toBeInTheDocument();
    expect(screen.getByText('Preventivi nuk është lëshuar, prandaj nuk ka PDF.')).toBeInTheDocument();
  });
});

describe('quotation financial visibility', () => {
  it('shows no amounts without Prices.View and drops cached amounts when Prices.View is revoked', async () => {
    let pricesAllowed = true;
    server.use(...lookups(), http.get(api('/api/quotations/q-1'), () => HttpResponse.json(pricesAllowed ? draft : withoutPrices(draft))));
    const { queryClient } = renderRoutes('/quotations/q-1', { user: administrator() });

    expect((await screen.findAllByText(formatAmount(200, 'EUR'))).length).toBeGreaterThanOrEqual(1);
    pricesAllowed = false;
    server.use(meHandler(allBut('Prices.View')));
    await queryClient.invalidateQueries({ queryKey: currentUserKey });

    await waitFor(() => expect(screen.queryByText(formatAmount(200, 'EUR'))).not.toBeInTheDocument());
    expect(screen.queryByText('Totali')).not.toBeInTheDocument();
    expect(screen.queryByText(/0,00 EUR/u)).not.toBeInTheDocument();
    await waitFor(() =>
      expect(
        queryClient
          .getQueryCache()
          .findAll({ queryKey: ['quotations'] })
          .filter((query) => JSON.stringify(query.queryKey).includes('"pricesVisible":true')),
      ).toHaveLength(0),
    );
  });
});

describe('quotation translations', () => {
  it('describes every quotation error code in Albanian, never with the server text', () => {
    const codes = [
      'quotation_source_order_cancelled',
      'quotation_not_editable',
      'quotation_transition_not_allowed',
      'quotation_created_from_order',
      'quotation_already_converted',
      'quotation_not_issued',
      'laboratory_settings_incomplete',
      'document_pdf_unavailable',
    ];
    const messages = codes.map((code) => describeError(new ApiError({ kind: 'http', status: 409, code }), i18n.t));
    for (const [index, text] of messages.entries()) {
      expect(text).not.toBe(i18n.t('errors.generic'));
      expect(text).not.toContain(codes[index]!);
    }

    expect(new Set(messages).size).toBe(codes.length);
  });

  it('labels quotation audit actions, entity and fields in Albanian, keeping redacted values redacted', () => {
    expect(i18n.t('audit.actions.quotation.issued')).toBe('Preventivi u lëshua');
    expect(i18n.t('audit.actions.quotation.converted')).toBe('Preventivi u konvertua në porosi');
    expect(i18n.t('audit.entityTypes.quotation')).toBe('Preventiv');
    const issuedLines = describeChanges(
      JSON.stringify({ number: 'QUO-2026-00001', status: { from: 'Draft', to: 'Issued' }, issueDate: '2026-12-11', totalChanged: true }),
      i18n.t,
    );
    expect(issuedLines).toEqual(['Numri: QUO-2026-00001', 'Statusi: Draft → Lëshuar', 'Data e lëshimit: 2026-12-11', 'Totali: u ndryshua']);
    expect(describeChanges(JSON.stringify({ orderNumber: 'ORD-2026-00009', sourceQuotationNumber: 'QUO-2026-00001', patientReferenceChanged: true }), i18n.t)).toEqual([
      'Porosia: ORD-2026-00009',
      'Preventivi burimor: QUO-2026-00001',
      'Referenca e pacientit: u ndryshua',
    ]);
  });
});
