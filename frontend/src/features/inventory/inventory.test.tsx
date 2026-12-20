import { screen, waitFor, within } from '@testing-library/react';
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
import { businessToday } from '../orders/orderDates';
import type { OrderSummary } from '../orders/ordersApi';
import type { BatchStock, Material, MaterialStock, Movement, StockLine, Supplier } from './inventoryApi';
import { formatQuantity, isExpired, parseQuantity } from './quantities';

/** The displayed text as Testing Library reads it (Intl groups with a non-breaking space). */
const formatAmount = (...args: Parameters<typeof format>) => format(...args).replace(/\s/gu, ' ');

const allBut = (...excluded: Permission[]) => administrator({ permissions: permissionCatalog.filter((permission) => !excluded.includes(permission)) });
const user = (...permissions: Permission[]) => testUser({ permissions });
const paged = <T,>(items: T[]) => ({ items, page: 1, pageSize: 20, totalCount: items.length });

/** A button's exact name; Ant Design keeps its (animated) loading icon in jsdom once a request ran. */
const named = (label: string) => new RegExp(`^(loading )?${label}$`, 'u');
const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/u;

const gauze: StockLine = {
  material: { id: 'm-1', code: 'GZ-01', name: 'Garzë', unit: 'g' },
  quantityDecimals: 2,
  tracksBatches: false,
  isActive: true,
  quantity: 10,
  minimumQuantity: 2,
  belowMinimum: false,
};

const resin: StockLine = {
  material: { id: 'm-2', code: 'RS-01', name: 'Rezinë', unit: 'copë' },
  quantityDecimals: 0,
  tracksBatches: true,
  isActive: true,
  quantity: 3,
  minimumQuantity: 5,
  belowMinimum: true,
};

const expiredLot: BatchStock = { batchId: 'b-1', lotNumber: 'L-OLD', expiryDate: '2020-01-31', isActive: true, quantity: 2 };
const freshLot: BatchStock = { batchId: 'b-2', lotNumber: 'L-NEW', expiryDate: '2099-12-31', isActive: true, quantity: 1 };

const movement = (overrides: Partial<Movement> = {}): Movement => ({
  id: 'mv-1',
  type: 'StockOut',
  material: gauze.material,
  batch: null,
  quantity: -2.5,
  movementDate: '2026-12-18',
  order: null,
  reason: null,
  createdAt: '2026-12-18T09:00:00Z',
  createdByUserId: 'u-1',
  ...overrides,
});

/** Stock list, per-material stock (from `state`, which tests change as the server would) and movements. */
function stockHandlers(state: { lines: StockLine[]; batches: Record<string, BatchStock[]> }, movements: Movement[] = []) {
  return [
    http.get(api('/api/inventory/stock'), () => HttpResponse.json(paged(state.lines))),
    http.get(api('/api/inventory/stock/:materialId'), ({ params }) => {
      const line = state.lines.find((candidate) => candidate.material.id === params.materialId);
      return line === undefined ? problem(404, 'not_found') : HttpResponse.json({ stock: line, batches: state.batches[line.material.id] ?? [] } satisfies MaterialStock);
    }),
    http.get(api('/api/inventory/movements'), () => HttpResponse.json(paged(movements))),
    http.get(api('/api/orders'), () => HttpResponse.json(paged([]))),
  ];
}

interface Captured {
  bodies: unknown[];
  keys: (string | null)[];
}

/** `POST /api/inventory/movements` answering with each response in turn (the last one repeats). */
function recordHandler(captured: Captured, ...responses: (() => Response | Promise<Response>)[]) {
  return http.post(api('/api/inventory/movements'), async ({ request }) => {
    captured.bodies.push(await request.json());
    captured.keys.push(request.headers.get('Idempotency-Key'));
    return responses[Math.min(captured.bodies.length - 1, responses.length - 1)]!();
  });
}

async function choose(label: string, option: string | RegExp) {
  await userEvent.click(await screen.findByLabelText(label));
  const options = await screen.findAllByTitle(option);
  await userEvent.click(options[options.length - 1]!);
}

/** A button-style radio: its input is hidden, so the label is clicked as a user would. */
async function pickRadio(name: string) {
  await userEvent.click(screen.getByRole('radio', { name }).closest('label') as HTMLElement);
}

const material = (overrides: Partial<Material> = {}): Material => ({
  id: 'm-1',
  code: 'GZ-01',
  name: 'Garzë',
  unit: 'g',
  quantityDecimals: 2,
  minimumQuantity: 2,
  category: null,
  supplier: null,
  tracksBatches: false,
  isActive: true,
  version: 4,
  ...overrides,
});

const supplier: Supplier = { id: 's-1', name: 'Dental Supply', phone: null, email: null, address: null, isActive: true, version: 1 };

function materialHandlers(detail: Material, requests: string[] = []) {
  return [
    http.get(api('/api/materials'), () => HttpResponse.json(paged([detail]))),
    http.get(api('/api/materials/:id'), ({ request }) => {
      requests.push(request.url);
      return HttpResponse.json(detail);
    }),
    http.get(api('/api/materials/:id/batches'), () => HttpResponse.json([])),
    http.get(api('/api/material-categories'), () => HttpResponse.json([])),
    http.get(api('/api/suppliers'), () => HttpResponse.json(paged([supplier]))),
  ];
}

describe('inventory navigation and permissions', () => {
  it('shows "Inventari" with either permission and only the sections the user may open', async () => {
    server.use(...stockHandlers({ lines: [gauze], batches: {} }), ...materialHandlers(material()));
    const first = renderRoutes('/inventory', { user: user('Materials.View') });
    await waitFor(() => expect(first.router.state.location.pathname).toBe('/inventory/materials'));
    expect(screen.getByRole('link', { name: 'Inventari' })).toBeInTheDocument();
    expect(await screen.findByRole('tab', { name: 'Materialet' })).toBeInTheDocument();
    expect(screen.getByRole('tab', { name: 'Furnitorët' })).toBeInTheDocument();
    expect(screen.queryByRole('tab', { name: 'Gjendja' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Material i ri/u })).not.toBeInTheDocument();
    first.unmount();

    const second = renderRoutes('/inventory', { user: user('Inventory.View') });
    await waitFor(() => expect(second.router.state.location.pathname).toBe('/inventory/stock'));
    expect(await screen.findByRole('tab', { name: 'Lëvizjet' })).toBeInTheDocument();
    expect(screen.queryByRole('tab', { name: 'Materialet' })).not.toBeInTheDocument();
    // Recording needs Inventory.Manage.
    expect(await screen.findByText('GZ-01')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Regjistro lëvizje/u })).not.toBeInTheDocument();
    second.unmount();

    const third = renderRoutes('/inventory', { user: user('Orders.View') });
    expect(await screen.findByText('Nuk keni akses')).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Inventari' })).not.toBeInTheDocument();
    third.unmount();

    const fourth = renderRoutes('/inventory/movements/new', { user: user('Inventory.View') });
    expect(await screen.findByText('Nuk keni akses')).toBeInTheDocument();
    fourth.unmount();

    renderRoutes('/inventory/stock', { user: user('Materials.View', 'Materials.Manage') });
    expect(await screen.findByText('Nuk keni akses')).toBeInTheDocument();
  });

  it('asks for Inventory.View before showing the movement form', async () => {
    renderRoutes('/inventory/movements/new', { user: user('Inventory.Manage') });
    expect(await screen.findByText(/Për të regjistruar lëvizje duhet edhe kjo leje/u)).toBeInTheDocument();
    expect(screen.queryByLabelText('Sasia')).not.toBeInTheDocument();
  });
});

describe('stock and movements', () => {
  it('lists the stock with a below-minimum indicator and shows expired lots without blocking them', async () => {
    server.use(...stockHandlers({ lines: [gauze, resin], batches: { 'm-2': [expiredLot, freshLot] } }, [movement({ material: resin.material, quantity: 3, type: 'StockIn' })]));
    const view = renderRoutes('/inventory/stock', { user: user('Inventory.View') });

    const resinRow = (await screen.findByText('RS-01')).closest('tr') as HTMLElement;
    expect(within(resinRow).getByText('3 copë')).toBeInTheDocument();
    expect(within(resinRow).getByText('Nën minimum')).toBeInTheDocument();
    const gauzeRow = screen.getByText('GZ-01').closest('tr') as HTMLElement;
    expect(within(gauzeRow).getByText('10,00 g')).toBeInTheDocument();
    expect(within(gauzeRow).queryByText('Nën minimum')).not.toBeInTheDocument();

    await userEvent.click(within(resinRow).getByRole('link', { name: 'Rezinë' }));
    await waitFor(() => expect(view.router.state.location.pathname).toBe('/inventory/stock/m-2'));
    const oldRow = (await screen.findByText('L-OLD')).closest('tr') as HTMLElement;
    expect(within(oldRow).getByText('Ka skaduar')).toBeInTheDocument();
    const newRow = screen.getByText('L-NEW').closest('tr') as HTMLElement;
    expect(within(newRow).queryByText('Ka skaduar')).not.toBeInTheDocument();
  });

  it('shows the movement history read-only, with signed quantities', async () => {
    server.use(
      ...stockHandlers({ lines: [gauze], batches: {} }, [
        movement(),
        movement({ id: 'mv-2', type: 'Adjustment', quantity: 1.25, reason: 'Numërim' }),
      ]),
    );
    renderRoutes('/inventory/movements', { user: administrator() });

    const adjustment = (await screen.findByText('Numërim')).closest('tr') as HTMLElement;
    expect(within(adjustment).getByText('+1,25 g')).toBeInTheDocument();
    expect(within(adjustment).getByText('Korrigjim')).toBeInTheDocument();
    expect(screen.getByText(/2,5 g$/u)).toBeInTheDocument();
    expect(screen.getByText(/lëvizjet nuk ndryshohen as fshihen/u)).toBeInTheDocument();
    expect(within(screen.getByRole('table')).queryByRole('button')).not.toBeInTheDocument();
  });
});

describe('recording movements', () => {
  it('checks the quantity against the unit decimals and records once with an idempotency key', async () => {
    const captured: Captured = { bodies: [], keys: [] };
    const state = { lines: [gauze], batches: {} };
    server.use(...stockHandlers(state), recordHandler(captured, () => HttpResponse.json(movement(), { status: 201 })));
    const view = renderRoutes('/inventory/movements/new?materialId=m-1', { user: administrator() });

    expect(await screen.findByTestId('movement-current-stock')).toHaveTextContent('Gjendja aktuale e materialit: 10,00 g');
    expect(screen.getByText('Njësia: g. Deri në 2 shifra dhjetore.')).toBeInTheDocument();
    await pickRadio('Dalje');
    const quantity = screen.getByLabelText('Sasia');
    await userEvent.type(quantity, '1,234');
    await userEvent.click(screen.getByRole('button', { name: named('Regjistro lëvizjen') }));
    expect(await screen.findByText('Njësia e këtij materiali lejon deri në 2 shifra dhjetore.')).toBeInTheDocument();
    expect(captured.bodies).toHaveLength(0);

    await userEvent.clear(quantity);
    await userEvent.type(quantity, '2,50');
    await userEvent.dblClick(screen.getByRole('button', { name: named('Regjistro lëvizjen') }));
    await waitFor(() => expect(view.router.state.location.pathname).toBe('/inventory/stock/m-1'));
    expect(captured.bodies).toEqual([{ type: 'StockOut', materialId: 'm-1', batchId: null, quantity: 2.5, movementDate: businessToday(), orderId: null, reason: null }]);
    expect(captured.keys[0]).toMatch(uuid);
  });

  it('requires a lot and a reason for an adjustment, marks an expired lot and sends a decrease as negative', async () => {
    const captured: Captured = { bodies: [], keys: [] };
    server.use(
      ...stockHandlers({ lines: [resin], batches: { 'm-2': [expiredLot, freshLot] } }),
      recordHandler(captured, () => HttpResponse.json(movement({ material: resin.material, quantity: -1, type: 'Adjustment' }), { status: 201 })),
    );
    const view = renderRoutes('/inventory/movements/new?materialId=m-2', { user: administrator() });

    expect(await screen.findByText('Njësia: copë. Vetëm numër i plotë.')).toBeInTheDocument();
    await pickRadio('Korrigjim');
    await pickRadio('Pakësim');
    await userEvent.type(screen.getByLabelText('Sasia'), '1,5');
    await userEvent.click(screen.getByRole('button', { name: named('Regjistro lëvizjen') }));
    expect(await screen.findByText('Njësia e këtij materiali lejon vetëm numra të plotë.')).toBeInTheDocument();
    expect(screen.getByText('Zgjidhni lotin e këtij materiali.')).toBeInTheDocument();
    expect(screen.getByText('Korrigjimi kërkon një arsye.')).toBeInTheDocument();

    await choose('Loti', /^L-OLD · Ka skaduar më 31\.01\.2020/u);
    expect(await screen.findByText(/Ky lot ka skaduar më 31\.01\.2020\. Lëvizja lejohet/u)).toBeInTheDocument();
    expect(screen.getByText('Gjendja aktuale e lotit: 2 copë')).toBeInTheDocument();
    const quantity = screen.getByLabelText('Sasia');
    await userEvent.clear(quantity);
    await userEvent.type(quantity, '1');
    await userEvent.type(screen.getByLabelText('Arsyeja'), 'Dëmtuar');
    await userEvent.click(screen.getByRole('button', { name: named('Regjistro lëvizjen') }));

    await waitFor(() => expect(view.router.state.location.pathname).toBe('/inventory/stock/m-2'));
    expect(captured.bodies).toEqual([{ type: 'Adjustment', materialId: 'm-2', batchId: 'b-1', quantity: -1, movementDate: businessToday(), orderId: null, reason: 'Dëmtuar' }]);
  });

  it('notes that a backdated movement is checked against the current stock', async () => {
    server.use(...stockHandlers({ lines: [gauze], batches: {} }));
    renderRoutes('/inventory/movements/new?materialId=m-1', { user: administrator() });

    const date = await screen.findByLabelText('Data e lëvizjes');
    expect(screen.queryByText(/kontrollohet ndaj gjendjes aktuale/u)).not.toBeInTheDocument();
    await userEvent.clear(date);
    await userEvent.type(date, '2026-01-15');
    expect(await screen.findByText(/kontrollohet ndaj gjendjes aktuale, jo ndaj gjendjes së rindërtuar/u)).toBeInTheDocument();
  });

  it('after an uncertain outcome retries only on request, with the same key and request', async () => {
    const captured: Captured = { bodies: [], keys: [] };
    server.use(
      ...stockHandlers({ lines: [gauze], batches: {} }),
      recordHandler(captured, () => HttpResponse.error(), () => HttpResponse.json(movement({ type: 'StockIn', quantity: 4 }), { status: 201 })),
    );
    const view = renderRoutes('/inventory/movements/new?materialId=m-1', { user: administrator() });

    await screen.findByTestId('movement-current-stock');
    await pickRadio('Hyrje');
    await userEvent.type(screen.getByLabelText('Sasia'), '4');
    await userEvent.click(screen.getByRole('button', { name: named('Regjistro lëvizjen') }));
    expect(await screen.findByText('Nuk dihet nëse lëvizja u regjistrua')).toBeInTheDocument();
    await new Promise((resolve) => setTimeout(resolve, 50));
    expect(captured.bodies).toHaveLength(1);

    await userEvent.click(screen.getByRole('button', { name: named('Provo përsëri') }));
    await waitFor(() => expect(view.router.state.location.pathname).toBe('/inventory/stock/m-1'));
    expect(captured.bodies).toHaveLength(2);
    expect(captured.bodies[1]).toEqual(captured.bodies[0]);
    expect(captured.keys[1]).toBe(captured.keys[0]);
  });

  it('abandons an uncertain attempt only after a warning; the next attempt uses a new key', async () => {
    const captured: Captured = { bodies: [], keys: [] };
    server.use(...stockHandlers({ lines: [gauze], batches: {} }), recordHandler(captured, () => HttpResponse.error()));
    renderRoutes('/inventory/movements/new?materialId=m-1', { user: administrator() });

    await screen.findByTestId('movement-current-stock');
    await pickRadio('Hyrje');
    await userEvent.type(screen.getByLabelText('Sasia'), '4');
    await userEvent.click(screen.getByRole('button', { name: named('Regjistro lëvizjen') }));
    await screen.findByText('Nuk dihet nëse lëvizja u regjistrua');

    await userEvent.click(screen.getByRole('button', { name: 'Hiq dorë' }));
    expect(await screen.findByText(/Lëvizja mund të jetë regjistruar tashmë/u)).toBeInTheDocument();
    const confirms = screen.getAllByRole('button', { name: 'Hiq dorë' });
    await userEvent.click(confirms[confirms.length - 1]!);
    await waitFor(() => expect(screen.queryByText('Nuk dihet nëse lëvizja u regjistrua')).not.toBeInTheDocument());

    await userEvent.click(screen.getByRole('button', { name: named('Regjistro lëvizjen') }));
    await screen.findByText('Nuk dihet nëse lëvizja u regjistrua');
    expect(captured.keys).toHaveLength(2);
    expect(captured.keys[1]).not.toBe(captured.keys[0]);
  });

  it('shows a stock shortage with the refreshed stock and never resends', async () => {
    const captured: Captured = { bodies: [], keys: [] };
    const state = { lines: [gauze], batches: {} };
    server.use(
      ...stockHandlers(state),
      http.post(api('/api/inventory/movements'), async ({ request }) => {
        captured.bodies.push(await request.json());
        // A concurrent stock-out left only 1 g.
        state.lines = [{ ...gauze, quantity: 1 }];
        return problem(409, 'insufficient_stock');
      }),
    );
    renderRoutes('/inventory/movements/new?materialId=m-1', { user: administrator() });

    expect(await screen.findByTestId('movement-current-stock')).toHaveTextContent('10,00 g');
    await pickRadio('Dalje');
    await userEvent.type(screen.getByLabelText('Sasia'), '5');
    await userEvent.click(screen.getByRole('button', { name: named('Regjistro lëvizjen') }));

    expect(await screen.findByText('Gjendja e materialit nuk mjafton për këtë sasi. Gjendja u rifreskua.')).toBeInTheDocument();
    await waitFor(() => expect(screen.getByTestId('movement-current-stock')).toHaveTextContent('Gjendja aktuale e materialit: 1,00 g'));
    expect(captured.bodies).toHaveLength(1);
  });

  it('refreshes the stock shown after a recorded movement', async () => {
    const state = { lines: [gauze], batches: {} };
    server.use(
      ...stockHandlers(state),
      http.post(api('/api/inventory/movements'), () => {
        state.lines = [{ ...gauze, quantity: 14 }];
        return HttpResponse.json(movement({ type: 'StockIn', quantity: 4 }), { status: 201 });
      }),
    );
    renderRoutes('/inventory/movements/new?materialId=m-1', { user: administrator() });

    await screen.findByTestId('movement-current-stock');
    await pickRadio('Hyrje');
    await userEvent.type(screen.getByLabelText('Sasia'), '4');
    await userEvent.click(screen.getByRole('button', { name: named('Regjistro lëvizjen') }));
    await waitFor(() => expect(screen.getByTestId('material-stock')).toHaveTextContent('14,00 g'));
  });
});

describe('materials and suppliers', () => {
  it('creates a material with an exact minimum at its unit decimals', async () => {
    const bodies: unknown[] = [];
    const created = material({ id: 'm-9', code: 'ALG-1', name: 'Alginat', unit: 'kg', quantityDecimals: 3, minimumQuantity: 0.5 });
    server.use(
      ...materialHandlers(created),
      http.post(api('/api/materials'), async ({ request }) => {
        bodies.push(await request.json());
        return HttpResponse.json(created, { status: 201 });
      }),
    );
    const view = renderRoutes('/inventory/materials/new', { user: administrator() });

    await userEvent.type(await screen.findByLabelText('Kodi'), 'ALG-1');
    await userEvent.type(screen.getByLabelText('Emri'), 'Alginat');
    await userEvent.type(screen.getByLabelText('Njësia'), 'kg');
    await userEvent.type(screen.getByLabelText('Sasia minimale (opsionale)'), '0,5');
    await userEvent.click(screen.getByRole('button', { name: named('Ruaj') }));
    // 0 decimals by default: 0,5 kg is refused before sending.
    expect(await screen.findByText(/Minimumi duhet të jetë sasi jo negative/u)).toBeInTheDocument();
    expect(bodies).toHaveLength(0);

    await choose('Shifrat dhjetore të sasisë', '3 shifra dhjetore');
    await userEvent.click(screen.getByRole('button', { name: named('Ruaj') }));
    await waitFor(() => expect(view.router.state.location.pathname).toBe('/inventory/materials/m-9'));
    expect(bodies).toEqual([{ code: 'ALG-1', name: 'Alginat', unit: 'kg', quantityDecimals: 3, minimumQuantity: 0.5, categoryId: null, supplierId: null, tracksBatches: false }]);
  });

  it('never shows the cost without Materials.ViewCost and changes it only with both permissions', async () => {
    server.use(...materialHandlers(material()));
    const hidden = renderRoutes('/inventory/materials/m-1', { user: user('Materials.View', 'Materials.Manage') });
    expect(await screen.findByRole('heading', { name: 'GZ-01 · Garzë' })).toBeInTheDocument();
    expect(screen.queryByText('Kosto informative')).not.toBeInTheDocument();
    expect(screen.queryByTestId('material-cost')).not.toBeInTheDocument();
    hidden.unmount();

    const costBodies: unknown[] = [];
    server.use(
      ...materialHandlers(material({ cost: { amount: 12.5, currency: 'EUR' } })),
      http.put(api('/api/materials/m-1/cost'), async ({ request }) => {
        costBodies.push(await request.json());
        return HttpResponse.json(material({ cost: { amount: null, currency: null }, version: 5 }));
      }),
    );
    const readOnly = renderRoutes('/inventory/materials/m-1', { user: user('Materials.View', 'Materials.ViewCost') });
    expect(await screen.findByTestId('material-cost')).toHaveTextContent(formatAmount(12.5, 'EUR'));
    expect(screen.queryByRole('button', { name: /Ruaj koston/u })).not.toBeInTheDocument();
    readOnly.unmount();

    renderRoutes('/inventory/materials/m-1', { user: allBut() });
    await screen.findByTestId('material-cost');
    await userEvent.click(screen.getByRole('button', { name: named('Hiq koston') }));
    await waitFor(() => expect(costBodies).toEqual([{ amount: null, currency: null, version: 4 }]));
  });

  it('adds a supplier and shows the server rejection of a duplicate name on the field', async () => {
    const bodies: unknown[] = [];
    server.use(
      http.get(api('/api/suppliers'), () => HttpResponse.json(paged([supplier]))),
      http.post(api('/api/suppliers'), async ({ request }) => {
        bodies.push(await request.json());
        return bodies.length === 1
          ? problem(409, 'supplier_name_taken')
          : HttpResponse.json({ ...supplier, id: 's-2', name: 'Lab Materials' }, { status: 201 });
      }),
    );
    renderRoutes('/inventory/suppliers', { user: administrator() });

    expect(await screen.findByText('Dental Supply')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: /Furnitor i ri/u }));
    const dialog = await screen.findByRole('dialog');
    await userEvent.type(within(dialog).getByLabelText('Emri'), 'Dental Supply');
    await userEvent.type(within(dialog).getByLabelText('Email (opsional)'), ' porosi@lab.al ');
    await userEvent.click(within(dialog).getByRole('button', { name: named('Ruaj') }));
    expect(await within(dialog).findByText('Një furnitor tjetër e ka këtë emër.')).toBeInTheDocument();

    const name = within(dialog).getByLabelText('Emri');
    await userEvent.clear(name);
    await userEvent.type(name, 'Lab Materials');
    await userEvent.click(within(dialog).getByRole('button', { name: named('Ruaj') }));
    await waitFor(() => expect(bodies).toHaveLength(2));
    expect(bodies[1]).toEqual({ name: 'Lab Materials', phone: null, email: 'porosi@lab.al', address: null });
  });

  it('hides supplier and material changes from users without Materials.Manage', async () => {
    server.use(http.get(api('/api/suppliers'), () => HttpResponse.json(paged([supplier]))));
    renderRoutes('/inventory/suppliers', { user: user('Materials.View') });
    expect(await screen.findByText('Dental Supply')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Furnitor i ri/u })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Fshi furnitorin/u })).not.toBeInTheDocument();
  });
});

describe('searchable pickers', () => {
  it('asks the server for orders without cancelled ones, so an older delivered order can be linked', async () => {
    const requests: URL[] = [];
    const delivered: OrderSummary = {
      id: 'o-1',
      number: 'ORD-2026-00001',
      customer: { id: 'c-1', name: 'Klinika Alfa' },
      dentist: null,
      patientReference: null,
      receivedDate: '2026-12-01',
      dueDate: null,
      currency: 'ALL',
      status: 'Delivered',
      itemCount: 1,
      createdAt: '2026-12-01T08:00:00Z',
      assignees: [],
    };
    server.use(...stockHandlers({ lines: [gauze], batches: {} }));
    server.use(
      http.get(api('/api/orders'), ({ request }) => {
        requests.push(new URL(request.url));
        return HttpResponse.json(paged([delivered]));
      }),
    );
    renderRoutes('/inventory/movements/new?materialId=m-1', { user: administrator() });

    await screen.findByTestId('movement-current-stock');
    await pickRadio('Dalje');
    await userEvent.click(await screen.findByLabelText('Porosia (opsionale)'));
    expect(await screen.findByTitle('ORD-2026-00001 · Klinika Alfa')).toBeInTheDocument();
    expect(requests.length).toBeGreaterThan(0);
    expect(requests.every((url) => url.searchParams.get('excludeCancelled') === 'true')).toBe(true);
  });

  it('searches suppliers on the server instead of loading a fixed first page', async () => {
    const searches: (string | null)[] = [];
    const many = Array.from({ length: 20 }, (_, index) => ({ ...supplier, id: `s-${String(index + 1)}`, name: `Furnitor ${String(index + 1).padStart(3, '0')}` }));
    const late: Supplier = { ...supplier, id: 's-150', name: 'Zirkon Shpk' };
    server.use(...materialHandlers(material()));
    server.use(
      http.get(api('/api/suppliers'), ({ request }) => {
        const url = new URL(request.url);
        searches.push(url.searchParams.get('search'));
        expect(url.searchParams.get('pageSize')).toBe('20');
        const search = url.searchParams.get('search') ?? '';
        return HttpResponse.json({ ...paged(search === '' ? many : [late]), totalCount: search === '' ? 150 : 1 });
      }),
    );
    renderRoutes('/inventory/materials', { user: administrator() });

    const filter = await screen.findByLabelText('Furnitori');
    await userEvent.click(filter);
    expect(await screen.findByTitle('Furnitor 001')).toBeInTheDocument();
    expect(screen.queryByTitle('Zirkon Shpk')).not.toBeInTheDocument();
    await userEvent.type(filter, 'Zirk');
    expect(await screen.findByTitle('Zirkon Shpk')).toBeInTheDocument();
    expect(searches).toContain('Zirk');
  });
});

describe('inventory quantities', () => {
  it('reads typed quantities exactly against the unit decimals, never rounding', () => {
    expect(parseQuantity('2,50', 1)).toEqual({ ok: true, value: 2.5 });
    expect(parseQuantity('0.125', 3)).toEqual({ ok: true, value: 0.125 });
    expect(parseQuantity('1,5', 0)).toEqual({ ok: false, reason: 'whole' });
    expect(parseQuantity('1,234', 2)).toEqual({ ok: false, reason: 'scale' });
    expect(parseQuantity('0', 2)).toEqual({ ok: false, reason: 'positive' });
    expect(parseQuantity('0', 2, true)).toEqual({ ok: true, value: 0 });
    expect(parseQuantity('-1', 2)).toEqual({ ok: false, reason: 'positive' });
    expect(parseQuantity('1 000', 0)).toEqual({ ok: false, reason: 'format' });
    expect(parseQuantity('', 0)).toEqual({ ok: false, reason: 'required' });
    expect(parseQuantity('1234567890123', 0)).toEqual({ ok: false, reason: 'tooLarge' });
    expect(formatQuantity(2.5, 3)).toBe('2,500');
  });

  it('treats a lot as expired from the day after its expiry date', () => {
    expect(isExpired('2026-12-19', '2026-12-20')).toBe(true);
    expect(isExpired('2026-12-20', '2026-12-20')).toBe(false);
    expect(isExpired(null, '2026-12-20')).toBe(false);
  });
});

describe('inventory and payment audit labels', () => {
  const t = i18n.t.bind(i18n);

  it('labels movements, materials, payments and costs in Albanian', () => {
    expect(
      describeChanges(JSON.stringify({ materialId: 'm-1', materialCode: 'GZ-01', type: 'StockOut', quantity: -2.5, movementDate: '2026-12-18', batchId: null }), t, 'inventory_movement.recorded'),
    ).toEqual(['Materiali (ID): m-1', 'Kodi i materialit: GZ-01', 'Lloji i lëvizjes: Dalje', 'Sasia: -2.5', 'Data e lëvizjes: 2026-12-18', 'Loti (ID): (bosh)']);
    expect(
      describeChanges(JSON.stringify({ amount: 150.6, method: 'BankTransfer', paymentDate: '2026-12-18', invoiceNumbers: ['INV-2026-00001'], allocationCount: 1 }), t, 'payment.recorded'),
    ).toEqual(['Shuma e pagesës: 150.6', 'Mënyra e pagesës: Transfertë bankare', 'Data e pagesës: 2026-12-18', 'Faturat: INV-2026-00001', 'Numri i shpërndarjeve: 1']);
    expect(describeChanges(JSON.stringify({ status: { from: 'Active', to: 'Reversed' }, reason: 'Gabim' }), t, 'payment.reversed')).toEqual([
      'Statusi: Aktive → E kthyer',
      'Arsyeja: Gabim',
    ]);
    expect(describeChanges(JSON.stringify({ amount: { from: null, to: 12.5 }, currency: 'EUR' }), t, 'material.cost_updated')).toEqual(['Kosto: (bosh) → 12.5', 'Monedha: EUR']);
    expect(describeChanges(JSON.stringify({ amountChanged: true }), t, 'material.cost_updated')).toEqual(['Kosto: u ndryshua']);
    expect(describeChanges(JSON.stringify({ lotNumber: 'L-1', expiryDate: '2027-01-31', tracksBatches: true, quantityDecimals: 3, minimumQuantity: 0.5, supplier: 'Dental Supply' }), t)).toEqual([
      'Loti: L-1',
      'Skadenca: 2027-01-31',
      'Gjurmon lote: Po',
      'Shifrat dhjetore të sasisë: 3',
      'Sasia minimale: 0.5',
      'Furnitori: Dental Supply',
    ]);
  });
});
