import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { beforeEach, describe, expect, it } from 'vitest';
import { administrator, api, meHandler, problem, testUser } from '../../test/api';
import { renderRoutes } from '../../test/render';
import { server } from '../../test/server';
import { currentUserKey } from '../auth/authApi';
import { permissionCatalog, type Permission } from '../auth/permissions';
import type { CustomerPrice, Product } from '../catalog/catalogApi';
import { formatAmount as format } from '../catalog/money';

/** The displayed amount as Testing Library reads it (Intl groups with a non-breaking space). */
const formatAmount = (...args: Parameters<typeof format>) => format(...args).replace(/\s/gu, ' ');
import type { CustomerDetails } from './customersApi';

// The customer page also shows the financial card for Payments.View + Prices.View (tested in payments.test.tsx).
beforeEach(() => {
  server.use(http.get(api('/api/payments/balances'), ({ request }) => HttpResponse.json({ customerId: new URL(request.url).searchParams.get('customerId'), balances: [] })));
});

const alfa: CustomerDetails = {
  id: 'c-1',
  name: 'Klinika Alfa',
  businessIdentifier: 'L12345678A',
  phone: null,
  email: null,
  address: null,
  defaultCurrency: 'ALL',
  isActive: true,
  dentists: [],
  version: 7,
};

/** A lower customer price than the standard one. */
const crownAll: CustomerPrice = {
  id: 'cp-1',
  customerId: 'c-1',
  productId: 'p-1',
  productCode: 'ZR-01',
  productName: 'Kurorë zirkoni',
  productIsActive: true,
  currency: 'ALL',
  prices: { amount: 10000, standardAmount: 12000 },
  version: 4,
};

/** An explicit zero, for a product with no standard EUR price. */
const crownEur: CustomerPrice = { ...crownAll, id: 'cp-2', currency: 'EUR', prices: { amount: 0, standardAmount: null }, version: 2 };

/** A product that is no longer active keeps its customer price. */
const modelAll: CustomerPrice = {
  ...crownAll,
  id: 'cp-3',
  productId: 'p-2',
  productCode: 'MOD-1',
  productName: 'Model studimi',
  productIsActive: false,
  prices: { amount: 500, standardAmount: 0 },
  version: 1,
};

const crown: Product = { id: 'p-1', code: 'ZR-01', name: 'Kurorë zirkoni', unit: 'copë', category: null, isActive: true, prices: { all: 12000, eur: null }, version: 5 };
const model: Product = { ...crown, id: 'p-2', code: 'MOD-1', name: 'Model studimi', isActive: false, version: 2 };

const customerUser = (...permissions: Permission[]) => testUser({ permissions: ['Customers.View', ...permissions] });

const allBut = (...excluded: Permission[]) => administrator({ permissions: permissionCatalog.filter((permission) => !excluded.includes(permission)) });

function withoutPrices(price: CustomerPrice): CustomerPrice {
  const copy: { -readonly [K in keyof CustomerPrice]: CustomerPrice[K] } = { ...price };
  delete copy.prices;
  return copy;
}

function customerPage() {
  return [
    http.get(api('/api/customers/c-1'), () => HttpResponse.json(alfa)),
    http.get(api('/api/customers/c-1/dentists'), () => HttpResponse.json([])),
  ];
}

function pricesHandler(requests: URL[] = [], items: CustomerPrice[] = [crownAll, crownEur, modelAll], totalCount = items.length) {
  return http.get(api('/api/customers/c-1/prices'), ({ request }) => {
    const url = new URL(request.url);
    requests.push(url);
    return HttpResponse.json({ items, page: Number(url.searchParams.get('page')), pageSize: Number(url.searchParams.get('pageSize')), totalCount });
  });
}

function productsHandler(requests: URL[] = []) {
  return http.get(api('/api/products'), ({ request }) => {
    const url = new URL(request.url);
    requests.push(url);
    return HttpResponse.json({ items: [crown, model], page: 1, pageSize: 20, totalCount: 2 });
  });
}

const rowFor = async (product: string, currency: string) =>
  (await screen.findByRole('button', { name: `Ndrysho çmimin e ${product} në ${currency}` })).closest('tr')!;

/** Picks an option in an Ant Design Select opened from its labelled input, inside `scope`. */
async function choose(scope: HTMLElement, label: string, option: string) {
  await userEvent.click(within(scope).getByLabelText(label));
  const options = await screen.findAllByTitle(option);
  await userEvent.click(options[options.length - 1]!);
}

async function confirm(button: string) {
  const tooltips = await screen.findAllByRole('tooltip');
  await userEvent.click(within(tooltips.at(-1)!).getByRole('button', { name: button }));
}

describe('customer price list', () => {
  it('distinguishes the customer price, the standard fallback, a missing standard price and an explicit zero', async () => {
    server.use(...customerPage(), pricesHandler());
    renderRoutes('/customers/c-1', { user: administrator() });

    const all = await rowFor('ZR-01', 'ALL');
    expect(within(all).getByText('ZR-01 · Kurorë zirkoni')).toBeInTheDocument();
    expect(within(all).getByText(formatAmount(10000, 'ALL'))).toBeInTheDocument();
    expect(within(all).getByText(formatAmount(12000, 'ALL'))).toBeInTheDocument();

    const eur = await rowFor('ZR-01', 'EUR');
    expect(within(eur).getByText(formatAmount(0, 'EUR'))).toBeInTheDocument();
    expect(within(eur).getByText('Pa çmim standard')).toBeInTheDocument();

    const inactive = await rowFor('MOD-1', 'ALL');
    expect(within(inactive).getByText('Joaktiv')).toBeInTheDocument();
    expect(within(inactive).getByText('0 ALL')).toBeInTheDocument();
    expect(screen.getByText(/Për produktet e tjera përdoret çmimi standard në monedhën e dokumentit/)).toBeInTheDocument();
  });

  it('searches, filters by currency and pages on the server', async () => {
    const requests: URL[] = [];
    server.use(...customerPage(), pricesHandler(requests, [crownAll], 25));
    renderRoutes('/customers/c-1', { user: administrator() });

    await rowFor('ZR-01', 'ALL');
    expect(requests.at(-1)?.search).toBe('?page=1&pageSize=10');

    await userEvent.type(screen.getByLabelText('Kërko produktin sipas kodit ose emrit'), 'zr{Enter}');
    await waitFor(() => expect(requests.at(-1)?.searchParams.get('search')).toBe('zr'));

    await choose(document.body, 'Monedha', 'EUR (euro)');
    await waitFor(() => expect(requests.at(-1)?.searchParams.get('currency')).toBe('EUR'));

    await userEvent.click(within(screen.getByRole('listitem', { name: '2' })).getByText('2'));
    await waitFor(() => expect(requests.at(-1)?.searchParams.get('page')).toBe('2'));
    expect(requests.at(-1)?.searchParams.get('search')).toBe('zr');
    expect(requests.at(-1)?.searchParams.get('currency')).toBe('EUR');
  });

  it('shows "hidden", never zero, when the API returns no amounts', async () => {
    server.use(...customerPage(), pricesHandler([], [withoutPrices(crownEur)]));
    renderRoutes('/customers/c-1', { user: administrator() });

    const row = await rowFor('ZR-01', 'EUR');
    expect(within(row).getAllByText('E fshehur')).toHaveLength(2);
    expect(within(row).queryByText(/0,00|0 EUR/)).not.toBeInTheDocument();
  });

  it('shows the empty state that explains the standard fallback', async () => {
    server.use(...customerPage(), pricesHandler([], []));
    renderRoutes('/customers/c-1', { user: administrator() });

    expect(await screen.findByText('Ky klient nuk ka çmime individuale: përdoren çmimet standarde.')).toBeInTheDocument();
  });
});

describe('customer price permissions', () => {
  it('shows no price section and calls no price API with Customers.View only', async () => {
    const requests: URL[] = [];
    server.use(...customerPage(), pricesHandler(requests));
    renderRoutes('/customers/c-1', { user: customerUser() });

    expect(await screen.findByLabelText('Emri')).toHaveValue('Klinika Alfa');
    expect(screen.queryByText('Çmimet individuale')).not.toBeInTheDocument();
    expect(requests).toHaveLength(0);
  });

  it('with Prices.ManageCustomerPrices but without Prices.View explains the limitation and calls no price API', async () => {
    const requests: URL[] = [];
    server.use(...customerPage(), pricesHandler(requests));
    renderRoutes('/customers/c-1', { user: customerUser('Prices.ManageCustomerPrices', 'Products.View') });

    expect(await screen.findByText('Për të parë ose ndryshuar çmimet individuale nevojitet edhe leja për shikimin e çmimeve.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Shto çmim individual/ })).not.toBeInTheDocument();
    expect(requests).toHaveLength(0);
  });

  it('lists prices read-only with Prices.View but without Prices.ManageCustomerPrices', async () => {
    server.use(...customerPage(), pricesHandler());
    renderRoutes('/customers/c-1', { user: customerUser('Prices.View') });

    expect(await screen.findByText(formatAmount(10000, 'ALL'))).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Shto çmim individual/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Ndrysho çmimin/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Hiq çmimin/ })).not.toBeInTheDocument();
  });

  it('needs Products.View to choose a product and never downloads the catalog otherwise', async () => {
    const productRequests: URL[] = [];
    server.use(...customerPage(), pricesHandler(), productsHandler(productRequests));
    renderRoutes('/customers/c-1', { user: customerUser('Prices.View', 'Prices.ManageCustomerPrices') });

    await userEvent.click(await screen.findByRole('button', { name: /Shto çmim individual/ }));
    const dialog = within(await screen.findByRole('dialog'));
    expect(dialog.getByText('Për të zgjedhur produktin nevojitet leja për shikimin e katalogut.')).toBeInTheDocument();
    expect(dialog.getByRole('button', { name: 'Ruaj' })).toBeDisabled();
    expect(productRequests).toHaveLength(0);
  });

  it('removes the price section and its cached amounts as soon as Prices.View is revoked', async () => {
    server.use(...customerPage(), pricesHandler());
    const { queryClient } = renderRoutes('/customers/c-1', { user: administrator() });

    expect(await screen.findByText(formatAmount(10000, 'ALL'))).toBeInTheDocument();

    server.use(meHandler(allBut('Prices.View')));
    await queryClient.invalidateQueries({ queryKey: currentUserKey });

    // Still allowed to manage customer prices, so only the notice remains: no amounts at all.
    expect(await screen.findByText('Për të parë ose ndryshuar çmimet individuale nevojitet edhe leja për shikimin e çmimeve.')).toBeInTheDocument();
    expect(screen.queryByText(formatAmount(10000, 'ALL'))).not.toBeInTheDocument();
    expect(screen.queryByText(formatAmount(12000, 'ALL'))).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Ndrysho çmimin/ })).not.toBeInTheDocument();
    await waitFor(() => expect(queryClient.getQueryCache().findAll({ queryKey: ['catalog', 'customer-prices'] })).toHaveLength(0));
  });
});

describe('creating customer prices', () => {
  it('looks products up on the server and creates a price in the chosen currency', async () => {
    let body: unknown;
    let path = '';
    const productRequests: URL[] = [];
    server.use(
      ...customerPage(),
      pricesHandler(),
      productsHandler(productRequests),
      http.post(api('/api/customers/c-1/prices'), async ({ request }) => {
        path = new URL(request.url).pathname;
        body = await request.json();
        return HttpResponse.json({ ...crownEur, prices: { amount: 95.5, standardAmount: null } }, { status: 201 });
      }),
    );
    renderRoutes('/customers/c-1', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: /Shto çmim individual/ }));
    const dialog = within(await screen.findByRole('dialog'));
    await userEvent.type(dialog.getByLabelText('Produkti'), 'zr');
    await waitFor(() => expect(productRequests.at(-1)?.searchParams.get('search')).toBe('zr'));
    expect(productRequests.at(-1)?.searchParams.get('pageSize')).toBe('20');
    expect(await screen.findByTitle('MOD-1 · Model studimi (Joaktiv)')).toBeInTheDocument();
    await userEvent.click(await screen.findByTitle('ZR-01 · Kurorë zirkoni'));
    await choose(screen.getByRole('dialog'), 'Monedha', 'EUR (euro)');
    await userEvent.type(dialog.getByLabelText('Çmimi individual'), '95,5');
    await userEvent.click(dialog.getByRole('button', { name: 'Ruaj' }));

    expect(await screen.findByText('Çmimi individual u shtua.')).toBeInTheDocument();
    expect(path).toBe('/api/customers/c-1/prices');
    expect(body).toEqual({ productId: 'p-1', currency: 'EUR', amount: 95.5 });
  });

  it('requires a product and a valid amount, accepting zero, before calling the API', async () => {
    let posted = 0;
    server.use(
      ...customerPage(),
      pricesHandler(),
      productsHandler(),
      http.post(api('/api/customers/c-1/prices'), () => {
        posted += 1;
        return HttpResponse.json(crownAll, { status: 201 });
      }),
    );
    renderRoutes('/customers/c-1', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: /Shto çmim individual/ }));
    const dialog = within(await screen.findByRole('dialog'));
    await userEvent.click(dialog.getByRole('button', { name: 'Ruaj' }));
    expect(await dialog.findByText('Zgjidhni produktin.')).toBeInTheDocument();
    expect(dialog.getByText('Shkruani çmimin (0 është çmim i vlefshëm).')).toBeInTheDocument();

    await userEvent.type(dialog.getByLabelText('Çmimi individual'), '99.5');
    await userEvent.click(dialog.getByRole('button', { name: 'Ruaj' }));
    expect(await dialog.findByText('Çmimi në ALL duhet të jetë numër i plotë, jo negativ.')).toBeInTheDocument();
    expect(posted).toBe(0);
  });

  it('marks an existing price for the same product and currency on the product field', async () => {
    server.use(...customerPage(), pricesHandler(), productsHandler(), http.post(api('/api/customers/c-1/prices'), () => problem(409, 'customer_price_exists')));
    renderRoutes('/customers/c-1', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: /Shto çmim individual/ }));
    const dialog = within(await screen.findByRole('dialog'));
    await userEvent.click(dialog.getByLabelText('Produkti'));
    await userEvent.click(await screen.findByTitle('ZR-01 · Kurorë zirkoni'));
    await userEvent.type(dialog.getByLabelText('Çmimi individual'), '0');
    await userEvent.click(dialog.getByRole('button', { name: 'Ruaj' }));

    const message = await dialog.findByText('Ky klient ka tashmë një çmim për këtë produkt në këtë monedhë. Ndryshoni çmimin ekzistues.');
    expect(message.closest('.ant-form-item')).toContainElement(dialog.getByLabelText('Produkti'));
  });
});

describe('editing customer prices', () => {
  it('changes the amount from the latest version and shows the standard price for comparison', async () => {
    let body: unknown;
    server.use(
      ...customerPage(),
      pricesHandler(),
      http.get(api('/api/customers/c-1/prices/cp-1'), () => HttpResponse.json({ ...crownAll, version: 5 })),
      http.put(api('/api/customers/c-1/prices/cp-1'), async ({ request }) => {
        body = await request.json();
        return HttpResponse.json({ ...crownAll, prices: { amount: 9500, standardAmount: 12000 }, version: 6 });
      }),
    );
    renderRoutes('/customers/c-1', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: 'Ndrysho çmimin e ZR-01 në ALL' }));
    const dialog = within(await screen.findByRole('dialog'));
    await waitFor(() => expect(dialog.getByLabelText('Çmimi individual')).toHaveValue('10000'));
    expect(dialog.getByText(formatAmount(12000, 'ALL'))).toBeInTheDocument();
    await userEvent.clear(dialog.getByLabelText('Çmimi individual'));
    await userEvent.type(dialog.getByLabelText('Çmimi individual'), '9500');
    await userEvent.click(dialog.getByRole('button', { name: 'Ruaj' }));

    expect(await screen.findByText('Çmimi individual u ruajt.')).toBeInTheDocument();
    expect(body).toEqual({ amount: 9500, version: 5 });
  });

  it('offers a reload on a stale version and never replays the change', async () => {
    let loads = 0;
    let puts = 0;
    server.use(
      ...customerPage(),
      pricesHandler(),
      http.get(api('/api/customers/c-1/prices/cp-1'), () => {
        loads += 1;
        return HttpResponse.json(loads === 1 ? crownAll : { ...crownAll, prices: { amount: 11000, standardAmount: 12000 }, version: 7 });
      }),
      http.put(api('/api/customers/c-1/prices/cp-1'), () => {
        puts += 1;
        return problem(409, 'concurrency_conflict');
      }),
    );
    renderRoutes('/customers/c-1', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: 'Ndrysho çmimin e ZR-01 në ALL' }));
    const dialog = within(await screen.findByRole('dialog'));
    await waitFor(() => expect(dialog.getByLabelText('Çmimi individual')).toHaveValue('10000'));
    await userEvent.click(dialog.getByRole('button', { name: 'Ruaj' }));

    const alert = await dialog.findByRole('alert');
    expect(alert).toHaveTextContent('Të dhënat janë ndryshuar ndërkohë.');
    await userEvent.click(within(alert).getByRole('button', { name: 'Ringarko' }));
    await waitFor(() => expect(dialog.getByLabelText('Çmimi individual')).toHaveValue('11000'));
    expect(dialog.queryByRole('alert')).not.toBeInTheDocument();
    expect(puts).toBe(1);
  });
});

describe('removing customer prices', () => {
  it('explains that the standard price applies again, then removes the price', async () => {
    const removed: string[] = [];
    server.use(
      ...customerPage(),
      pricesHandler(),
      http.delete(api('/api/customers/c-1/prices/:priceId'), ({ params }) => {
        removed.push(String(params.priceId));
        return new HttpResponse(null, { status: 204 });
      }),
    );
    renderRoutes('/customers/c-1', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: 'Hiq çmimin e ZR-01 në ALL' }));
    expect(
      await screen.findByText(
        `Të hiqet çmimi individual i ZR-01 · Kurorë zirkoni në ALL? Klienti do të paguajë përsëri çmimin standard (${formatAmount(12000, 'ALL')}). Produkti dhe çmimi standard nuk preken.`,
      ),
    ).toBeInTheDocument();
    expect(removed).toHaveLength(0);
    await confirm('Hiq');

    expect(await screen.findByText('Çmimi individual u hoq: përdoret çmimi standard.')).toBeInTheDocument();
    expect(removed).toEqual(['cp-1']);
  });

  it('warns that the price will be missing when there is no standard price in that currency', async () => {
    server.use(...customerPage(), pricesHandler());
    renderRoutes('/customers/c-1', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: 'Hiq çmimin e ZR-01 në EUR' }));
    expect(
      await screen.findByText(
        'Të hiqet çmimi individual i ZR-01 · Kurorë zirkoni në EUR? Produkti nuk ka çmim standard në EUR, prandaj çmimi do të mungojë derisa të vendoset një. Produkti nuk preket.',
      ),
    ).toBeInTheDocument();
  });
});
