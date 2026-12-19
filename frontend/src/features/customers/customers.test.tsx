import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import i18n from 'i18next';
import { http, HttpResponse } from 'msw';
import { beforeEach, describe, expect, it } from 'vitest';
import { administrator, api, problem, testUser } from '../../test/api';
import { renderRoutes } from '../../test/render';
import { server } from '../../test/server';
import { describeChanges } from '../audit/AuditPage';
import type { CustomerDetails, CustomerSummary, Dentist } from './customersApi';

const alfa: CustomerDetails = {
  id: 'c-1',
  name: 'Klinika Alfa',
  businessIdentifier: 'L12345678A',
  phone: '042 111 222',
  email: null,
  address: 'Rruga e Kavajës, Tiranë',
  defaultCurrency: 'ALL',
  isActive: true,
  dentists: [],
  version: 7,
};

const summary = (customer: CustomerDetails, dentistCount = 0): CustomerSummary => ({
  id: customer.id,
  name: customer.name,
  businessIdentifier: customer.businessIdentifier,
  phone: customer.phone,
  email: customer.email,
  defaultCurrency: customer.defaultCurrency,
  isActive: customer.isActive,
  dentistCount,
});

const beta: CustomerDetails = { ...alfa, id: 'c-2', name: 'Dr. Besa Lala', businessIdentifier: null, defaultCurrency: 'EUR', isActive: false };

const arben: Dentist = { id: 'd-1', customerId: 'c-1', fullName: 'Dr. Arben Hoxha', phone: null, email: 'arben@alfa.al', isActive: true, version: 3 };
const teuta: Dentist = { ...arben, id: 'd-2', fullName: 'Dr. Teuta Krasniqi', email: null, isActive: false, version: 4 };

const viewer = () => testUser({ permissions: ['Customers.View'] });

function listHandler(requests: URL[] = [], items: CustomerSummary[] = [summary(alfa, 2), summary(beta)], totalCount = items.length) {
  return http.get(api('/api/customers'), ({ request }) => {
    const url = new URL(request.url);
    requests.push(url);
    return HttpResponse.json({ items, page: Number(url.searchParams.get('page')), pageSize: Number(url.searchParams.get('pageSize')), totalCount });
  });
}

const detailHandler = (customer: CustomerDetails = alfa) => http.get(api(`/api/customers/${customer.id}`), () => HttpResponse.json(customer));

const dentistsHandler = (customerId = 'c-1', dentists: Dentist[] = [arben, teuta]) =>
  http.get(api(`/api/customers/${customerId}/dentists`), () => HttpResponse.json(dentists));

// The customer page also lists customer prices for users with Prices.View (tested in customerPrices.test.tsx)
// and the financial card for users with Payments.View and Prices.View (tested in payments.test.tsx).
beforeEach(() => {
  server.use(
    http.get(api('/api/customers/:customerId/prices'), () => HttpResponse.json({ items: [], page: 1, pageSize: 10, totalCount: 0 })),
    http.get(api('/api/payments/balances'), ({ request }) => HttpResponse.json({ customerId: new URL(request.url).searchParams.get('customerId'), balances: [] })),
  );
});

/** Picks an option in an Ant Design Select opened from its labelled input. */
async function choose(label: string, option: string) {
  await userEvent.click(screen.getByLabelText(label));
  const options = await screen.findAllByTitle(option);
  await userEvent.click(options[options.length - 1]!);
}

/** Confirms the open Popconfirm. */
async function confirm() {
  const tooltip = await screen.findByRole('tooltip');
  await userEvent.click(within(tooltip).getByRole('button', { name: 'Fshi' }));
}

describe('customer list', () => {
  it('lists customers with status and currency, and searches, filters and pages on the server', async () => {
    const requests: URL[] = [];
    server.use(listHandler(requests, [summary(alfa, 2), summary(beta)], 45));
    renderRoutes('/customers', { user: administrator() });

    const row = (await screen.findByRole('link', { name: 'Dr. Besa Lala' })).closest('tr')!;
    expect(within(row).getByText('Joaktiv')).toBeInTheDocument();
    expect(within(row).getByText('EUR')).toBeInTheDocument();
    const first = screen.getByRole('link', { name: 'Klinika Alfa' }).closest('tr')!;
    expect(within(first).getByText('Aktiv')).toBeInTheDocument();
    expect(within(first).getByText('L12345678A')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Klinika Alfa' })).toHaveAttribute('href', '/customers/c-1');
    expect(screen.getByRole('link', { name: 'Klientët' })).toBeInTheDocument();
    expect(requests.at(-1)?.search).toBe('?page=1&pageSize=20');

    await userEvent.type(screen.getByLabelText('Kërko sipas emrit, NIPT-it, kontaktit ose dentistit'), 'hoxha{Enter}');
    await waitFor(() => expect(requests.at(-1)?.searchParams.get('search')).toBe('hoxha'));

    await choose('Statusi', 'Joaktivë');
    await waitFor(() => expect(requests.at(-1)?.searchParams.get('isActive')).toBe('false'));

    await choose('Monedha', 'EUR (euro)');
    await waitFor(() => expect(requests.at(-1)?.searchParams.get('currency')).toBe('EUR'));
    expect(requests.at(-1)?.searchParams.get('page')).toBe('1');

    await userEvent.click(within(screen.getByRole('listitem', { name: '2' })).getByText('2'));
    await waitFor(() => expect(requests.at(-1)?.searchParams.get('page')).toBe('2'));
    expect(requests.at(-1)?.searchParams.get('search')).toBe('hoxha');
    expect(requests.at(-1)?.searchParams.get('currency')).toBe('EUR');
  });

  it('shows an error with retry when the list fails', async () => {
    let calls = 0;
    server.use(
      http.get(api('/api/customers'), () => {
        calls += 1;
        return calls === 1 ? problem(500, 'internal_error') : HttpResponse.json({ items: [summary(alfa)], page: 1, pageSize: 20, totalCount: 1 });
      }),
    );
    renderRoutes('/customers', { user: administrator() });

    expect(await screen.findByText('Ndodhi një gabim në server. Provoni përsëri pas pak.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Provo përsëri' }));
    expect(await screen.findByRole('link', { name: 'Klinika Alfa' })).toBeInTheDocument();
  });
});

describe('customer permissions', () => {
  it('without Customers.View shows the access-denied page, hides the menu entry and calls no customer API', async () => {
    const requests: URL[] = [];
    server.use(listHandler(requests));
    renderRoutes('/customers', { user: testUser({ permissions: ['Settings.Manage'] }) });

    expect(await screen.findByText('Nuk keni akses')).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Klientët' })).not.toBeInTheDocument();
    expect(requests).toHaveLength(0);
  });

  it('blocks the create page by direct URL without Customers.Manage', async () => {
    renderRoutes('/customers/new', { user: viewer() });

    expect(await screen.findByText('Nuk keni akses')).toBeInTheDocument();
  });

  it('lets Customers.View read customers and contacts without any change action', async () => {
    server.use(listHandler(), detailHandler(), dentistsHandler());
    renderRoutes('/customers', { user: viewer() });

    await userEvent.click(await screen.findByRole('link', { name: 'Klinika Alfa' }));

    expect(await screen.findByText('Keni vetëm të drejtë leximi për klientët.')).toBeInTheDocument();
    expect(screen.getByLabelText('Emri')).toBeDisabled();
    expect(screen.getByLabelText('NIPT (opsional)')).toHaveValue('L12345678A');
    expect(screen.getByLabelText('Aktiv')).toBeDisabled();
    expect(await screen.findByText('Dr. Arben Hoxha')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Ruaj' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Fshi klientin' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Shto dentist/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Ndrysho dentistin/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Fshi dentistin/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('link', { name: /Shto klient/ })).not.toBeInTheDocument();
    // Financial sections are only a placeholder until their modules exist: no amounts or balances.
    expect(screen.getByText(/do të shfaqen këtu kur këto module të vihen në përdorim/)).toBeInTheDocument();
  });

  it('hides the create action on the list without Customers.Manage', async () => {
    server.use(listHandler());
    renderRoutes('/customers', { user: viewer() });

    expect(await screen.findByRole('link', { name: 'Klinika Alfa' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Shto klient/ })).not.toBeInTheDocument();
  });
});

describe('creating customers', () => {
  it('creates a customer with the chosen currency and opens it', async () => {
    let body: unknown;
    const created: CustomerDetails = { ...alfa, id: 'c-9', name: 'Klinika Gama', businessIdentifier: 'K11111111A', phone: null, address: null, defaultCurrency: 'EUR', version: 1 };
    server.use(
      listHandler(),
      http.post(api('/api/customers'), async ({ request }) => {
        body = await request.json();
        return HttpResponse.json(created, { status: 201 });
      }),
      detailHandler(created),
      dentistsHandler('c-9', []),
    );
    const { router } = renderRoutes('/customers', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: /Shto klient/ }));
    await userEvent.type(await screen.findByLabelText('Emri'), ' Klinika Gama ');
    await userEvent.type(screen.getByLabelText('NIPT (opsional)'), 'K11111111A');
    await userEvent.type(screen.getByLabelText('Email'), 'info@gama.al');
    expect(screen.queryByLabelText('Aktiv')).not.toBeInTheDocument();
    await choose('Monedha e parazgjedhur', 'EUR (euro)');
    await userEvent.click(screen.getByRole('button', { name: 'Ruaj' }));

    expect(await screen.findByText('Klienti u krijua.')).toBeInTheDocument();
    expect(body).toEqual({ name: 'Klinika Gama', businessIdentifier: 'K11111111A', phone: null, email: 'info@gama.al', address: null, defaultCurrency: 'EUR' });
    await waitFor(() => expect(router.state.location.pathname).toBe('/customers/c-9'));
    expect(await screen.findByText('Ky klient nuk ka dentistë kontaktues.')).toBeInTheDocument();
  });

  it('checks required and NIPT format before calling the API', async () => {
    let posted = false;
    server.use(
      http.post(api('/api/customers'), () => {
        posted = true;
        return HttpResponse.json({}, { status: 201 });
      }),
    );
    renderRoutes('/customers/new', { user: administrator() });

    await userEvent.type(await screen.findByLabelText('NIPT (opsional)'), 'L-12');
    await userEvent.click(screen.getByRole('button', { name: 'Ruaj' }));

    expect(await screen.findByText('Kjo fushë është e detyrueshme.')).toBeInTheDocument();
    expect(screen.getByText('NIPT-i mund të ketë vetëm shkronja dhe shifra (deri në 20).')).toBeInTheDocument();
    expect(posted).toBe(false);
  });

  it('marks a NIPT that belongs to another customer on its field', async () => {
    server.use(http.post(api('/api/customers'), () => problem(409, 'customer_business_identifier_taken')));
    renderRoutes('/customers/new', { user: administrator() });

    await userEvent.type(await screen.findByLabelText('Emri'), 'Klinika Delta');
    await userEvent.type(screen.getByLabelText('NIPT (opsional)'), 'L12345678A');
    await userEvent.click(screen.getByRole('button', { name: 'Ruaj' }));

    const message = await screen.findByText('Ky NIPT i përket një klienti tjetër.');
    expect(message.closest('.ant-form-item')).toContainElement(screen.getByLabelText('NIPT (opsional)'));
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('shows server validation on the fields in Albanian, never the server text', async () => {
    server.use(
      http.post(api('/api/customers'), () =>
        problem(400, 'validation_failed', { errors: { DefaultCurrency: ['The currency must be ALL or EUR.'], email: ["'Email' is not a valid email address."] } }),
      ),
    );
    renderRoutes('/customers/new', { user: administrator() });

    await userEvent.type(await screen.findByLabelText('Emri'), 'Klinika');
    await userEvent.type(screen.getByLabelText('Email'), 'x@y');
    await userEvent.click(screen.getByRole('button', { name: 'Ruaj' }));

    expect(await screen.findByText('Zgjidhni ALL ose EUR.')).toBeInTheDocument();
    expect(screen.getByText('Adresa e email-it nuk është e vlefshme.')).toBeInTheDocument();
    expect(screen.queryByText(/must be ALL or EUR/)).not.toBeInTheDocument();
  });
});

describe('editing customers', () => {
  it('saves changes and deactivation with the loaded version, explaining that history is kept', async () => {
    let body: unknown;
    server.use(
      detailHandler(),
      dentistsHandler(),
      listHandler(),
      http.put(api('/api/customers/c-1'), async ({ request }) => {
        body = await request.json();
        return HttpResponse.json({ ...alfa, name: 'Klinika Alfa Dent', isActive: false, version: 8 });
      }),
    );
    renderRoutes('/customers/c-1', { user: administrator() });

    const name = await screen.findByLabelText('Emri');
    expect(screen.getByText('Një klient joaktiv nuk përdoret në dokumente të reja. Historiku i tij ruhet i plotë.')).toBeInTheDocument();
    await userEvent.clear(name);
    await userEvent.type(name, 'Klinika Alfa Dent');
    await userEvent.click(screen.getByLabelText('Aktiv'));
    await userEvent.click(screen.getByRole('button', { name: 'Ruaj' }));

    expect(await screen.findByText('Ndryshimet u ruajtën.')).toBeInTheDocument();
    expect(body).toEqual({
      name: 'Klinika Alfa Dent',
      businessIdentifier: 'L12345678A',
      phone: '042 111 222',
      email: null,
      address: 'Rruga e Kavajës, Tiranë',
      defaultCurrency: 'ALL',
      isActive: false,
      version: 7,
    });
    expect(await screen.findByText('Ky klient është joaktiv: nuk përdoret në dokumente të reja, por historiku i tij ruhet.')).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Klinika Alfa Dent' })).toBeInTheDocument();
  });

  it('reports a stale version and reloads the latest data without replaying the change', async () => {
    let loads = 0;
    let puts = 0;
    server.use(
      http.get(api('/api/customers/c-1'), () => {
        loads += 1;
        return HttpResponse.json(loads === 1 ? alfa : { ...alfa, name: 'Ndryshuar nga dikush tjetër', version: 9 });
      }),
      dentistsHandler(),
      http.put(api('/api/customers/c-1'), () => {
        puts += 1;
        return problem(409, 'concurrency_conflict');
      }),
    );
    renderRoutes('/customers/c-1', { user: administrator() });

    await userEvent.type(await screen.findByLabelText('Telefoni'), '3');
    await userEvent.click(screen.getByRole('button', { name: 'Ruaj' }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Të dhënat janë ndryshuar ndërkohë.');
    await userEvent.click(within(alert).getByRole('button', { name: 'Ringarko' }));

    await waitFor(() => expect(screen.getByLabelText('Emri')).toHaveValue('Ndryshuar nga dikush tjetër'));
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    expect(puts).toBe(1);
  });

  it('shows not found for an unknown customer', async () => {
    server.use(http.get(api('/api/customers/c-x'), () => problem(404, 'not_found')));
    renderRoutes('/customers/c-x', { user: administrator() });

    expect(await screen.findByText('Ajo që kërkuat nuk u gjet.')).toBeInTheDocument();
  });
});

describe('deleting customers', () => {
  it('asks for confirmation, deletes and returns to the list', async () => {
    let deleted = false;
    server.use(
      detailHandler(),
      dentistsHandler(),
      listHandler(),
      http.delete(api('/api/customers/c-1'), () => {
        deleted = true;
        return new HttpResponse(null, { status: 204 });
      }),
    );
    const { router } = renderRoutes('/customers/c-1', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: 'Fshi klientin' }));
    expect(await screen.findByText('Të fshihet klienti Klinika Alfa? Fshirja lejohet vetëm për klientë pa histori.')).toBeInTheDocument();
    expect(deleted).toBe(false);
    await confirm();

    expect(await screen.findByText('Klienti u fshi.')).toBeInTheDocument();
    expect(deleted).toBe(true);
    await waitFor(() => expect(router.state.location.pathname).toBe('/customers'));
  });

  it('explains that a customer with history must be deactivated instead', async () => {
    server.use(detailHandler(), dentistsHandler(), http.delete(api('/api/customers/c-1'), () => problem(409, 'customer_has_history')));
    const { router } = renderRoutes('/customers/c-1', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: 'Fshi klientin' }));
    await confirm();

    expect(await screen.findByRole('alert')).toHaveTextContent('Klienti ka histori dhe nuk mund të fshihet. Çaktivizojeni në vend të kësaj');
    expect(router.state.location.pathname).toBe('/customers/c-1');
  });
});

describe('dentist contacts', () => {
  it('lists the customer’s contacts with their status', async () => {
    server.use(detailHandler(), dentistsHandler());
    renderRoutes('/customers/c-1', { user: administrator() });

    const row = (await screen.findByText('Dr. Teuta Krasniqi')).closest('tr')!;
    expect(within(row).getByText('Joaktiv')).toBeInTheDocument();
    expect(within(screen.getByText('Dr. Arben Hoxha').closest('tr')!).getByText('arben@alfa.al')).toBeInTheDocument();
  });

  it('adds a contact to this customer', async () => {
    let body: unknown;
    let path = '';
    server.use(
      detailHandler(),
      dentistsHandler(),
      listHandler(),
      http.post(api('/api/customers/c-1/dentists'), async ({ request }) => {
        path = new URL(request.url).pathname;
        body = await request.json();
        return HttpResponse.json({ ...arben, id: 'd-3', fullName: 'Dr. Ilir', version: 1 }, { status: 201 });
      }),
    );
    renderRoutes('/customers/c-1', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: /Shto dentist/ }));
    const dialog = within(await screen.findByRole('dialog'));
    await userEvent.type(dialog.getByLabelText('Emri i plotë'), ' Dr. Ilir ');
    await userEvent.type(dialog.getByLabelText('Telefoni'), '068 000');
    expect(dialog.queryByLabelText('Aktiv')).not.toBeInTheDocument();
    await userEvent.click(dialog.getByRole('button', { name: 'Ruaj' }));

    expect(await screen.findByText('Dentisti u shtua.')).toBeInTheDocument();
    expect(path).toBe('/api/customers/c-1/dentists');
    expect(body).toEqual({ fullName: 'Dr. Ilir', phone: '068 000', email: null });
  });

  it('deactivates a contact through its own customer with the latest version', async () => {
    let body: unknown;
    server.use(
      detailHandler(),
      dentistsHandler(),
      listHandler(),
      http.get(api('/api/customers/c-1/dentists/d-1'), () => HttpResponse.json({ ...arben, version: 5 })),
      http.put(api('/api/customers/c-1/dentists/d-1'), async ({ request }) => {
        body = await request.json();
        return HttpResponse.json({ ...arben, isActive: false, version: 6 });
      }),
    );
    renderRoutes('/customers/c-1', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: 'Ndrysho dentistin Dr. Arben Hoxha' }));
    const dialog = within(await screen.findByRole('dialog'));
    await waitFor(() => expect(dialog.getByLabelText('Emri i plotë')).toHaveValue('Dr. Arben Hoxha'));
    expect(dialog.getByText('Një dentist joaktiv nuk zgjidhet në dokumente të reja. Historiku i tij ruhet.')).toBeInTheDocument();
    await userEvent.click(dialog.getByLabelText('Aktiv'));
    await userEvent.click(dialog.getByRole('button', { name: 'Ruaj' }));

    expect(await screen.findByText('Dentisti u ruajt.')).toBeInTheDocument();
    expect(body).toEqual({ fullName: 'Dr. Arben Hoxha', phone: null, email: 'arben@alfa.al', isActive: false, version: 5 });
  });

  it('keeps the dialog open with a reload option on a stale contact version', async () => {
    server.use(
      detailHandler(),
      dentistsHandler(),
      http.get(api('/api/customers/c-1/dentists/d-1'), () => HttpResponse.json(arben)),
      http.put(api('/api/customers/c-1/dentists/d-1'), () => problem(409, 'concurrency_conflict')),
    );
    renderRoutes('/customers/c-1', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: 'Ndrysho dentistin Dr. Arben Hoxha' }));
    const dialog = within(await screen.findByRole('dialog'));
    await waitFor(() => expect(dialog.getByLabelText('Emri i plotë')).toHaveValue('Dr. Arben Hoxha'));
    await userEvent.click(dialog.getByRole('button', { name: 'Ruaj' }));

    const alert = await dialog.findByRole('alert');
    expect(alert).toHaveTextContent('Të dhënat janë ndryshuar ndërkohë.');
    expect(within(alert).getByRole('button', { name: 'Ringarko' })).toBeInTheDocument();
  });

  it('deletes a contact after confirmation, or explains that one with history must be deactivated', async () => {
    let attempts = 0;
    server.use(
      detailHandler(),
      dentistsHandler(),
      listHandler(),
      http.delete(api('/api/customers/c-1/dentists/:dentistId'), ({ params }) => {
        attempts += 1;
        return params.dentistId === 'd-2' ? new HttpResponse(null, { status: 204 }) : problem(409, 'dentist_has_history');
      }),
    );
    renderRoutes('/customers/c-1', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: 'Fshi dentistin Dr. Arben Hoxha' }));
    expect(await screen.findByText('Të fshihet dentisti Dr. Arben Hoxha? Fshirja lejohet vetëm pa histori.')).toBeInTheDocument();
    expect(attempts).toBe(0);
    await confirm();
    expect(await screen.findByRole('alert')).toHaveTextContent('Dentisti ka histori dhe nuk mund të fshihet. Çaktivizojeni në vend të kësaj');

    await userEvent.click(screen.getByRole('button', { name: 'Fshi dentistin Dr. Teuta Krasniqi' }));
    const tooltips = await screen.findAllByRole('tooltip');
    await userEvent.click(within(tooltips.at(-1)!).getByRole('button', { name: 'Fshi' }));
    expect(await screen.findByText('Dentisti u fshi.')).toBeInTheDocument();
    expect(attempts).toBe(2);
  });
});

describe('customer audit labels', () => {
  it('names the customer and dentist actions and entity types in Albanian', () => {
    const t = i18n.t.bind(i18n);
    expect(t('audit.actions.customer.created')).toBe('Krijim klienti');
    expect(t('audit.actions.customer.updated')).toBe('Ndryshim klienti');
    expect(t('audit.actions.customer.deleted')).toBe('Fshirje klienti');
    expect(t('audit.actions.dentist.created')).toBe('Shtim dentisti');
    expect(t('audit.actions.dentist.updated')).toBe('Ndryshim dentisti');
    expect(t('audit.actions.dentist.deleted')).toBe('Fshirje dentisti');
    expect(t('audit.entityTypes.customer')).toBe('Klient');
    expect(t('audit.entityTypes.dentist')).toBe('Dentist');
  });

  it('describes the minimal customer changes', () => {
    const t = i18n.t.bind(i18n);
    expect(
      describeChanges(
        JSON.stringify({ nameChanged: true, businessIdentifierChanged: true, defaultCurrency: { from: 'ALL', to: 'EUR' }, isActive: { from: true, to: false } }),
        t,
      ),
    ).toEqual(['Emri: u ndryshua', 'NIPT: u ndryshua', 'Monedha e parazgjedhur: ALL → EUR', 'Aktiv: Po → Jo']);
    expect(describeChanges(JSON.stringify({ customerId: 'c-1', dentistCount: 2 }), t)).toEqual(['Klienti (ID): c-1', 'Numri i dentistëve: 2']);
  });

  it('shows customer entries on the audit page with their labels', async () => {
    server.use(
      http.get(api('/api/audit'), () =>
        HttpResponse.json({
          items: [
            {
              id: 1,
              occurredAt: '2026-12-08T10:00:00Z',
              actorUserId: 'admin-1',
              actorUserName: 'admin',
              action: 'dentist.updated',
              entityType: 'dentist',
              entityId: 'd-1',
              correlationId: null,
              changes: JSON.stringify({ fullNameChanged: true, customerId: 'c-1' }),
            },
          ],
          page: 1,
          pageSize: 20,
          totalCount: 1,
        }),
      ),
    );
    renderRoutes('/audit', { user: administrator() });

    const row = (await screen.findByText('Ndryshim dentisti')).closest('tr')!;
    expect(within(row).getByText('Dentist')).toBeInTheDocument();
    expect(within(row).getByText('Emri i plotë: u ndryshua')).toBeInTheDocument();
  });
});
