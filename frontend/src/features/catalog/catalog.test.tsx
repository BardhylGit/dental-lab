import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import i18n from 'i18next';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { administrator, api, meHandler, problem, testUser } from '../../test/api';
import { renderRoutes } from '../../test/render';
import { server } from '../../test/server';
import { describeChanges } from '../audit/AuditPage';
import { currentUserKey } from '../auth/authApi';
import { permissionCatalog, type Permission } from '../auth/permissions';
import type { Product, ProductCategory } from './catalogApi';
import { formatAmount as format } from './money';

/** The displayed amount as Testing Library reads it (Intl groups with a non-breaking space). */
const formatAmount = (...args: Parameters<typeof format>) => format(...args).replace(/\s/gu, ' ');

const crown: Product = {
  id: 'p-1',
  code: 'ZR-01',
  name: 'Kurorë zirkoni',
  unit: 'copë',
  category: { id: 'cat-1', name: 'Kurora' },
  isActive: true,
  prices: { all: 12000, eur: null },
  version: 5,
};

const model: Product = { id: 'p-2', code: 'MOD-1', name: 'Model studimi', unit: 'copë', category: null, isActive: false, prices: { all: 0, eur: 2.5 }, version: 2 };

const crowns: ProductCategory = { id: 'cat-1', name: 'Kurora', productCount: 1, version: 3 };
const bridges: ProductCategory = { id: 'cat-2', name: 'Ura', productCount: 0, version: 1 };

/** A product as the API returns it without Prices.View: no `prices` property at all. */
function withoutPrices(product: Product): Product {
  const copy: { -readonly [K in keyof Product]: Product[K] } = { ...product };
  delete copy.prices;
  return copy;
}

const user = (...permissions: Permission[]) => testUser({ permissions });

/** Every permission except the given ones. */
const allBut = (...excluded: Permission[]) => administrator({ permissions: permissionCatalog.filter((permission) => !excluded.includes(permission)) });

function listHandler(requests: URL[] = [], items: Product[] = [crown, model], totalCount = items.length) {
  return http.get(api('/api/products'), ({ request }) => {
    const url = new URL(request.url);
    requests.push(url);
    return HttpResponse.json({ items, page: Number(url.searchParams.get('page')), pageSize: Number(url.searchParams.get('pageSize')), totalCount });
  });
}

const categoriesHandler = (categories: ProductCategory[] = [crowns, bridges]) => http.get(api('/api/product-categories'), () => HttpResponse.json(categories));

const detailHandler = (product: Product = crown) => http.get(api(`/api/products/${product.id}`), () => HttpResponse.json(product));

/** Picks an option in an Ant Design Select opened from its labelled input. */
async function choose(label: string, option: string) {
  await userEvent.click(screen.getByLabelText(label));
  const options = await screen.findAllByTitle(option);
  await userEvent.click(options[options.length - 1]!);
}

/** Confirms the last open Popconfirm. */
async function confirm(button = 'Fshi') {
  const tooltips = await screen.findAllByRole('tooltip');
  await userEvent.click(within(tooltips.at(-1)!).getByRole('button', { name: button }));
}

const rowOf = async (text: string) => (await screen.findByText(text)).closest('tr')!;

describe('product list', () => {
  it('lists products with standard prices, a missing price and an explicit zero, and searches, filters and pages on the server', async () => {
    const requests: URL[] = [];
    server.use(listHandler(requests, [crown, model], 45), categoriesHandler());
    renderRoutes('/products', { user: administrator() });

    const first = await rowOf('ZR-01');
    expect(within(first).getByRole('link', { name: 'Kurorë zirkoni' })).toHaveAttribute('href', '/products/p-1');
    expect(within(first).getByText(formatAmount(12000, 'ALL'))).toBeInTheDocument();
    expect(within(first).getByText('Pa çmim')).toBeInTheDocument();
    expect(within(first).getByText('Kurora')).toBeInTheDocument();
    expect(within(first).getByText('Aktiv')).toBeInTheDocument();
    const second = await rowOf('MOD-1');
    expect(within(second).getByText('0 ALL')).toBeInTheDocument();
    expect(within(second).getByText(formatAmount(2.5, 'EUR'))).toBeInTheDocument();
    expect(within(second).getByText('Joaktiv')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Katalogu' })).toBeInTheDocument();
    expect(requests.at(-1)?.search).toBe('?page=1&pageSize=20');

    await userEvent.type(screen.getByLabelText('Kërko sipas kodit ose emrit'), 'zr{Enter}');
    await waitFor(() => expect(requests.at(-1)?.searchParams.get('search')).toBe('zr'));

    await choose('Kategoria', 'Kurora');
    await waitFor(() => expect(requests.at(-1)?.searchParams.get('categoryId')).toBe('cat-1'));

    await choose('Statusi', 'Joaktive');
    await waitFor(() => expect(requests.at(-1)?.searchParams.get('isActive')).toBe('false'));
    expect(requests.at(-1)?.searchParams.get('page')).toBe('1');

    await userEvent.click(within(screen.getByRole('listitem', { name: '2' })).getByText('2'));
    await waitFor(() => expect(requests.at(-1)?.searchParams.get('page')).toBe('2'));
    expect(requests.at(-1)?.searchParams.get('search')).toBe('zr');
    expect(requests.at(-1)?.searchParams.get('categoryId')).toBe('cat-1');
    expect(requests.at(-1)?.searchParams.get('isActive')).toBe('false');
  });

  it('shows an error with retry when the list fails', async () => {
    let calls = 0;
    server.use(
      categoriesHandler(),
      http.get(api('/api/products'), () => {
        calls += 1;
        return calls === 1 ? problem(500, 'internal_error') : HttpResponse.json({ items: [crown], page: 1, pageSize: 20, totalCount: 1 });
      }),
    );
    renderRoutes('/products', { user: administrator() });

    expect(await screen.findByText('Ndodhi një gabim në server. Provoni përsëri pas pak.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Provo përsëri' }));
    expect(await screen.findByRole('link', { name: 'Kurorë zirkoni' })).toBeInTheDocument();
  });
});

describe('catalog permissions', () => {
  it('without Products.View shows the access-denied page, hides the menu entry and calls no catalog API', async () => {
    const requests: URL[] = [];
    server.use(listHandler(requests));
    renderRoutes('/products', { user: user('Customers.View') });

    expect(await screen.findByText('Nuk keni akses')).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Katalogu' })).not.toBeInTheDocument();
    expect(requests).toHaveLength(0);
  });

  it('blocks the create page by direct URL without Products.Manage', async () => {
    renderRoutes('/products/new', { user: user('Products.View', 'Prices.View') });

    expect(await screen.findByText('Nuk keni akses')).toBeInTheDocument();
  });

  it('shows no price columns and never zero without Prices.View, and offers no change actions with Products.View only', async () => {
    server.use(listHandler([], [withoutPrices(crown), withoutPrices(model)]), categoriesHandler());
    renderRoutes('/products', { user: user('Products.View') });

    const row = await rowOf('MOD-1');
    expect(screen.queryByText('Çmimi ALL')).not.toBeInTheDocument();
    expect(screen.queryByText('Çmimi EUR')).not.toBeInTheDocument();
    expect(within(row).queryByText(/ALL|EUR/)).not.toBeInTheDocument();
    expect(screen.queryByText('Pa çmim')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Shto produkt/ })).not.toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: /Kategoritë/ }));
    const dialog = within(await screen.findByRole('dialog'));
    expect(await dialog.findByText('Ura')).toBeInTheDocument();
    expect(dialog.queryByLabelText('Kategori e re')).not.toBeInTheDocument();
    expect(dialog.queryByRole('button', { name: /Riemërto/ })).not.toBeInTheDocument();
    expect(dialog.queryByRole('button', { name: /Fshi kategorinë/ })).not.toBeInTheDocument();
  });

  it('shows a product read-only with Products.View and read-only prices with Prices.View', async () => {
    server.use(detailHandler(), categoriesHandler());
    renderRoutes('/products/p-1', { user: user('Products.View', 'Prices.View') });

    expect(await screen.findByText('Keni vetëm të drejtë leximi për produktet.')).toBeInTheDocument();
    expect(screen.getByLabelText('Kodi')).toBeDisabled();
    expect(screen.getByLabelText('Aktiv')).toBeDisabled();
    expect(screen.queryByRole('button', { name: 'Ruaj' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Fshi produktin' })).not.toBeInTheDocument();
    expect(screen.getByText(formatAmount(12000, 'ALL'))).toBeInTheDocument();
    expect(screen.getByText('Pa çmim')).toBeInTheDocument();
    expect(screen.queryByLabelText('Çmimi në ALL')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Ruaj çmimet' })).not.toBeInTheDocument();
  });

  it('with Prices.Manage but without Prices.View explains the limitation and offers no price fields', async () => {
    let pricePuts = 0;
    server.use(
      detailHandler(withoutPrices(crown)),
      categoriesHandler(),
      http.put(api('/api/products/p-1/prices'), () => {
        pricePuts += 1;
        return HttpResponse.json(crown);
      }),
    );
    renderRoutes('/products/p-1', { user: allBut('Prices.View') });

    expect(await screen.findByText('Për të parë ose ndryshuar çmimet standarde nevojitet edhe leja për shikimin e çmimeve.')).toBeInTheDocument();
    expect(screen.queryByLabelText('Çmimi në ALL')).not.toBeInTheDocument();
    expect(screen.queryByLabelText('Çmimi në EUR')).not.toBeInTheDocument();
    expect(screen.queryByText(/0 ALL/)).not.toBeInTheDocument();
    expect(pricePuts).toBe(0);
  });

  it('shows no prices card at all without Prices.View and Prices.Manage', async () => {
    server.use(detailHandler(withoutPrices(crown)), categoriesHandler());
    renderRoutes('/products/p-1', { user: user('Products.View', 'Products.Manage') });

    expect(await screen.findByLabelText('Kodi')).toHaveValue('ZR-01');
    expect(screen.queryByText('Çmimet standarde')).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Ruaj' })).toBeInTheDocument();
  });

  it('stops showing standard prices as soon as Prices.View is revoked, without reusing cached prices', async () => {
    let pricesAllowed = true;
    const requests: URL[] = [];
    server.use(
      categoriesHandler(),
      http.get(api('/api/products'), ({ request }) => {
        requests.push(new URL(request.url));
        const items = pricesAllowed ? [crown] : [withoutPrices(crown)];
        return HttpResponse.json({ items, page: 1, pageSize: 20, totalCount: 1 });
      }),
    );
    const { queryClient } = renderRoutes('/products', { user: administrator() });

    expect(await screen.findByText(formatAmount(12000, 'ALL'))).toBeInTheDocument();
    const before = requests.length;

    // The role loses Prices.View; the next `me` refresh (403, focus or staleness) brings the change.
    pricesAllowed = false;
    server.use(meHandler(allBut('Prices.View')));
    await queryClient.invalidateQueries({ queryKey: currentUserKey });

    await waitFor(() => expect(screen.queryByText('Çmimi ALL')).not.toBeInTheDocument());
    expect(screen.queryByText(formatAmount(12000, 'ALL'))).not.toBeInTheDocument();
    await waitFor(() => expect(requests.length).toBeGreaterThan(before));
    await waitFor(() =>
      expect(
        queryClient
          .getQueryCache()
          .findAll({ queryKey: ['catalog', 'products'] })
          .filter((query) => JSON.stringify(query.queryKey).includes('"pricesVisible":true')),
      ).toHaveLength(0),
    );
  });
});

describe('creating products', () => {
  it('creates a product without prices and opens it', async () => {
    let body: unknown;
    const created: Product = { ...crown, id: 'p-9', code: 'ZR-02', name: 'Urë zirkoni', prices: { all: null, eur: null }, version: 1 };
    server.use(
      categoriesHandler(),
      http.post(api('/api/products'), async ({ request }) => {
        body = await request.json();
        return HttpResponse.json(created, { status: 201 });
      }),
      detailHandler(created),
    );
    const { router } = renderRoutes('/products/new', { user: administrator() });

    expect(await screen.findByText('Produkti krijohet pa çmime. Çmimet standarde vendosen më pas në faqen e produktit.')).toBeInTheDocument();
    expect(screen.queryByLabelText('Çmimi në ALL')).not.toBeInTheDocument();
    expect(screen.queryByLabelText('Aktiv')).not.toBeInTheDocument();
    await userEvent.type(screen.getByLabelText('Kodi'), ' ZR-02 ');
    await userEvent.type(screen.getByLabelText('Emri'), ' Urë zirkoni ');
    await userEvent.type(screen.getByLabelText('Njësia'), 'copë');
    await choose('Kategoria (opsionale)', 'Kurora');
    await userEvent.click(screen.getByRole('button', { name: 'Ruaj' }));

    expect(await screen.findByText('Produkti u krijua.')).toBeInTheDocument();
    expect(body).toEqual({ code: 'ZR-02', name: 'Urë zirkoni', unit: 'copë', categoryId: 'cat-1' });
    await waitFor(() => expect(router.state.location.pathname).toBe('/products/p-9'));
    // The new product has no prices yet: both fields are empty, never zero.
    expect(await screen.findByLabelText('Çmimi në ALL')).toHaveValue('');
    expect(screen.getByLabelText('Çmimi në EUR')).toHaveValue('');
  });

  it('checks required fields and the code format before calling the API', async () => {
    let posted = false;
    server.use(
      categoriesHandler(),
      http.post(api('/api/products'), () => {
        posted = true;
        return HttpResponse.json(crown, { status: 201 });
      }),
    );
    renderRoutes('/products/new', { user: administrator() });

    await userEvent.type(await screen.findByLabelText('Kodi'), 'ZR 01');
    await userEvent.click(screen.getByRole('button', { name: 'Ruaj' }));

    expect(await screen.findByText('Kodi mund të ketë vetëm shkronja, shifra dhe . _ - (deri në 30), duke filluar me shkronjë ose shifër.')).toBeInTheDocument();
    expect(screen.getAllByText('Kjo fushë është e detyrueshme.')).toHaveLength(2);
    expect(posted).toBe(false);
  });

  it('marks a code that belongs to another product on its field', async () => {
    server.use(categoriesHandler(), http.post(api('/api/products'), () => problem(409, 'product_code_taken')));
    renderRoutes('/products/new', { user: administrator() });

    await userEvent.type(await screen.findByLabelText('Kodi'), 'ZR-01');
    await userEvent.type(screen.getByLabelText('Emri'), 'Kurorë');
    await userEvent.type(screen.getByLabelText('Njësia'), 'copë');
    await userEvent.click(screen.getByRole('button', { name: 'Ruaj' }));

    const message = await screen.findByText('Ky kod i përket një produkti tjetër.');
    expect(message.closest('.ant-form-item')).toContainElement(screen.getByLabelText('Kodi'));
    // Only the field shows the error: no error banner (the create notice is informational).
    expect(document.querySelector('.ant-alert-error')).toBeNull();
  });

  it('shows server validation on the fields in Albanian, never the server text', async () => {
    server.use(
      categoriesHandler(),
      http.post(api('/api/products'), () => problem(400, 'validation_failed', { errors: { unit: ["'Unit' must be 20 characters or fewer."], categoryId: ['Unknown category.'] } })),
    );
    renderRoutes('/products/new', { user: administrator() });

    await userEvent.type(await screen.findByLabelText('Kodi'), 'ZR-03');
    await userEvent.type(screen.getByLabelText('Emri'), 'Kurorë');
    await userEvent.type(screen.getByLabelText('Njësia'), 'copë');
    await userEvent.click(screen.getByRole('button', { name: 'Ruaj' }));

    expect(await screen.findByText('Shkruani njësinë (deri në 20 karaktere).')).toBeInTheDocument();
    expect(screen.getByText('Kategoria e zgjedhur nuk ekziston më. Zgjidhni një tjetër.')).toBeInTheDocument();
    expect(screen.queryByText(/Unknown category/)).not.toBeInTheDocument();
  });
});

describe('editing products', () => {
  it('saves product data and deactivation with the loaded version, separately from prices', async () => {
    let body: unknown;
    server.use(
      detailHandler(),
      categoriesHandler(),
      listHandler(),
      http.put(api('/api/products/p-1'), async ({ request }) => {
        body = await request.json();
        return HttpResponse.json({ ...crown, name: 'Kurorë zirkoni monolitike', category: null, isActive: false, version: 6 });
      }),
    );
    renderRoutes('/products/p-1', { user: administrator() });

    const name = await screen.findByLabelText('Emri');
    expect(screen.getByText('Një produkt joaktiv nuk përdoret në dokumente të reja. Historiku i tij ruhet i plotë.')).toBeInTheDocument();
    await userEvent.clear(name);
    await userEvent.type(name, 'Kurorë zirkoni monolitike');
    await choose('Kategoria (opsionale)', 'Pa kategori');
    await userEvent.click(screen.getByLabelText('Aktiv'));
    await userEvent.click(screen.getByRole('button', { name: 'Ruaj' }));

    expect(await screen.findByText('Ndryshimet u ruajtën.')).toBeInTheDocument();
    expect(body).toEqual({ code: 'ZR-01', name: 'Kurorë zirkoni monolitike', unit: 'copë', categoryId: null, isActive: false, version: 5 });
    expect(await screen.findByText('Ky produkt është joaktiv: nuk përdoret në dokumente të reja, por historiku i tij ruhet.')).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'ZR-01 · Kurorë zirkoni monolitike' })).toBeInTheDocument();
  });

  it('reports a stale version and reloads the latest data without replaying the change', async () => {
    let loads = 0;
    let puts = 0;
    server.use(
      categoriesHandler(),
      http.get(api('/api/products/p-1'), () => {
        loads += 1;
        return HttpResponse.json(loads === 1 ? crown : { ...crown, name: 'Ndryshuar nga dikush tjetër', version: 9 });
      }),
      http.put(api('/api/products/p-1'), () => {
        puts += 1;
        return problem(409, 'concurrency_conflict');
      }),
    );
    renderRoutes('/products/p-1', { user: administrator() });

    await userEvent.type(await screen.findByLabelText('Njësia'), 'x');
    await userEvent.click(screen.getByRole('button', { name: 'Ruaj' }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Të dhënat janë ndryshuar ndërkohë.');
    await userEvent.click(within(alert).getByRole('button', { name: 'Ringarko' }));

    await waitFor(() => expect(screen.getByLabelText('Emri')).toHaveValue('Ndryshuar nga dikush tjetër'));
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    expect(puts).toBe(1);
  });

  it('shows not found for an unknown product', async () => {
    server.use(http.get(api('/api/products/p-x'), () => problem(404, 'not_found')));
    renderRoutes('/products/p-x', { user: administrator() });

    expect(await screen.findByText('Ajo që kërkuat nuk u gjet.')).toBeInTheDocument();
  });
});

describe('deleting products', () => {
  it('asks for confirmation, deletes and returns to the list', async () => {
    let deleted = false;
    server.use(
      detailHandler(),
      categoriesHandler(),
      listHandler(),
      http.delete(api('/api/products/p-1'), () => {
        deleted = true;
        return new HttpResponse(null, { status: 204 });
      }),
    );
    const { router } = renderRoutes('/products/p-1', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: 'Fshi produktin' }));
    expect(await screen.findByText('Të fshihet produkti Kurorë zirkoni? Fshirja lejohet vetëm për produkte pa histori.')).toBeInTheDocument();
    expect(deleted).toBe(false);
    await confirm();

    expect(await screen.findByText('Produkti u fshi.')).toBeInTheDocument();
    expect(deleted).toBe(true);
    await waitFor(() => expect(router.state.location.pathname).toBe('/products'));
  });

  it('explains that a product with history must be deactivated instead', async () => {
    server.use(detailHandler(), categoriesHandler(), http.delete(api('/api/products/p-1'), () => problem(409, 'product_has_history')));
    const { router } = renderRoutes('/products/p-1', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: 'Fshi produktin' }));
    await confirm();

    expect(await screen.findByRole('alert')).toHaveTextContent('Produkti ka histori dhe nuk mund të fshihet. Çaktivizojeni në vend të kësaj: historiku ruhet i plotë.');
    expect(router.state.location.pathname).toBe('/products/p-1');
  });
});

describe('product categories', () => {
  it('lists categories with their product counts and creates one', async () => {
    let body: unknown;
    server.use(
      listHandler(),
      categoriesHandler(),
      http.post(api('/api/product-categories'), async ({ request }) => {
        body = await request.json();
        return HttpResponse.json({ id: 'cat-3', name: 'Proteza', productCount: 0, version: 1 }, { status: 201 });
      }),
    );
    renderRoutes('/products', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: /Kategoritë/ }));
    const dialog = within(await screen.findByRole('dialog'));
    const row = (await dialog.findByText('Kurora')).closest('tr')!;
    expect(within(row).getByText('1')).toBeInTheDocument();
    await userEvent.type(dialog.getByLabelText('Kategori e re'), ' Proteza ');
    await userEvent.click(dialog.getByRole('button', { name: 'Shto kategori' }));

    expect(await screen.findByText('Kategoria u shtua.')).toBeInTheDocument();
    expect(body).toEqual({ name: 'Proteza' });
    await waitFor(() => expect(dialog.getByLabelText('Kategori e re')).toHaveValue(''));
  });

  it('marks a duplicate category name on its field', async () => {
    server.use(listHandler(), categoriesHandler(), http.post(api('/api/product-categories'), () => problem(409, 'category_name_taken')));
    renderRoutes('/products', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: /Kategoritë/ }));
    const dialog = within(await screen.findByRole('dialog'));
    await userEvent.type(dialog.getByLabelText('Kategori e re'), 'kurora');
    await userEvent.click(dialog.getByRole('button', { name: 'Shto kategori' }));

    const message = await dialog.findByText('Ekziston tashmë një kategori me këtë emër.');
    expect(message.closest('.ant-form-item')).toContainElement(dialog.getByLabelText('Kategori e re'));
  });

  it('renames a category with the version the list showed', async () => {
    let body: unknown;
    server.use(
      listHandler(),
      categoriesHandler(),
      http.put(api('/api/product-categories/cat-2'), async ({ request }) => {
        body = await request.json();
        return HttpResponse.json({ ...bridges, name: 'Ura fikse', version: 2 });
      }),
    );
    renderRoutes('/products', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: /Kategoritë/ }));
    const dialog = within(await screen.findByRole('dialog'));
    await userEvent.click(await dialog.findByRole('button', { name: 'Riemërto kategorinë Ura' }));
    const input = dialog.getByLabelText('Emri i ri për Ura');
    expect(input).toHaveValue('Ura');
    await userEvent.clear(input);
    await userEvent.type(input, 'Ura fikse');
    await userEvent.click(dialog.getByRole('button', { name: 'Ruaj' }));

    expect(await screen.findByText('Kategoria u riemërtua.')).toBeInTheDocument();
    expect(body).toEqual({ name: 'Ura fikse', version: 1 });
  });

  it('offers a reload when a category was changed meanwhile', async () => {
    server.use(listHandler(), categoriesHandler(), http.put(api('/api/product-categories/cat-2'), () => problem(409, 'concurrency_conflict')));
    renderRoutes('/products', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: /Kategoritë/ }));
    const dialog = within(await screen.findByRole('dialog'));
    await userEvent.click(await dialog.findByRole('button', { name: 'Riemërto kategorinë Ura' }));
    await userEvent.type(dialog.getByLabelText('Emri i ri për Ura'), ' 2');
    await userEvent.click(dialog.getByRole('button', { name: 'Ruaj' }));

    const alert = await dialog.findByRole('alert');
    expect(alert).toHaveTextContent('Të dhënat janë ndryshuar ndërkohë.');
    await userEvent.click(within(alert).getByRole('button', { name: 'Ringarko' }));
    await waitFor(() => expect(dialog.queryByLabelText('Emri i ri për Ura')).not.toBeInTheDocument());
  });

  it('deletes an unused category and explains why one with products cannot be deleted', async () => {
    const deleted: string[] = [];
    server.use(
      listHandler(),
      categoriesHandler(),
      http.delete(api('/api/product-categories/:categoryId'), ({ params }) => {
        deleted.push(String(params.categoryId));
        return params.categoryId === 'cat-1' ? problem(409, 'category_in_use') : new HttpResponse(null, { status: 204 });
      }),
    );
    renderRoutes('/products', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: /Kategoritë/ }));
    const dialog = within(await screen.findByRole('dialog'));
    await userEvent.click(await dialog.findByRole('button', { name: 'Fshi kategorinë Kurora' }));
    expect(await screen.findByText('Të fshihet kategoria Kurora? Lejohet vetëm kur nuk ka produkte.')).toBeInTheDocument();
    await confirm();
    expect(await dialog.findByRole('alert')).toHaveTextContent('Kategoria ka produkte dhe nuk mund të fshihet.');

    await userEvent.click(dialog.getByRole('button', { name: 'Fshi kategorinë Ura' }));
    await confirm();
    expect(await screen.findByText('Kategoria u fshi.')).toBeInTheDocument();
    expect(deleted).toEqual(['cat-1', 'cat-2']);
  });
});

describe('standard prices', () => {
  function pricesPut(bodies: unknown[], respond: (body: { all: number | null; eur: number | null }) => Product) {
    return http.put(api('/api/products/p-1/prices'), async ({ request }) => {
      const body = (await request.json()) as { all: number | null; eur: number | null };
      bodies.push(body);
      return HttpResponse.json(respond(body));
    });
  }

  it('edits ALL and EUR independently: an empty field removes the price, zero is a price', async () => {
    const bodies: unknown[] = [];
    server.use(
      detailHandler(),
      categoriesHandler(),
      listHandler(),
      pricesPut(bodies, (body) => ({ ...crown, prices: { all: body.all, eur: body.eur }, version: 6 })),
    );
    renderRoutes('/products/p-1', { user: administrator() });

    const all = await screen.findByLabelText('Çmimi në ALL');
    const eur = screen.getByLabelText('Çmimi në EUR');
    expect(all).toHaveValue('12000');
    expect(eur).toHaveValue('');

    await userEvent.type(eur, '12,5');
    await userEvent.click(screen.getByRole('button', { name: 'Ruaj çmimet' }));
    expect(await screen.findByText('Çmimet standarde u ruajtën.')).toBeInTheDocument();
    expect(bodies.at(-1)).toEqual({ all: 12000, eur: 12.5, version: 5 });
    await waitFor(() => expect(screen.getByLabelText('Çmimi në EUR')).toHaveValue('12.50'));

    await userEvent.clear(screen.getByLabelText('Çmimi në ALL'));
    await userEvent.clear(screen.getByLabelText('Çmimi në EUR'));
    await userEvent.type(screen.getByLabelText('Çmimi në EUR'), '0');
    // After the first save the loading icon leaves with an animation (it never ends in jsdom), so the
    // accessible name may still start with "loading"; the button itself is active again.
    await userEvent.click(screen.getByRole('button', { name: /Ruaj çmimet$/ }));
    await waitFor(() => expect(bodies).toHaveLength(2));
    // The second save uses the version from the first response.
    expect(bodies.at(-1)).toEqual({ all: null, eur: 0, version: 6 });
  });

  it('rejects amounts outside the currency scale and negatives without calling the API or rounding', async () => {
    const bodies: unknown[] = [];
    server.use(detailHandler(), categoriesHandler(), pricesPut(bodies, () => crown));
    renderRoutes('/products/p-1', { user: administrator() });

    const all = await screen.findByLabelText('Çmimi në ALL');
    await userEvent.clear(all);
    await userEvent.type(all, '12000.5');
    await userEvent.type(screen.getByLabelText('Çmimi në EUR'), '-1');
    await userEvent.click(screen.getByRole('button', { name: 'Ruaj çmimet' }));

    expect(await screen.findByText('Çmimi në ALL duhet të jetë numër i plotë, jo negativ.')).toBeInTheDocument();
    expect(screen.getByText('Çmimi nuk mund të jetë negativ.')).toBeInTheDocument();
    expect(all).toHaveValue('12000.5');

    await userEvent.clear(screen.getByLabelText('Çmimi në EUR'));
    await userEvent.type(screen.getByLabelText('Çmimi në EUR'), '9.999');
    await userEvent.click(screen.getByRole('button', { name: 'Ruaj çmimet' }));
    expect(await screen.findByText('Çmimi në EUR mund të ketë deri në 2 shifra dhjetore dhe nuk mund të jetë negativ.')).toBeInTheDocument();
    expect(bodies).toHaveLength(0);
  });

  it('shows server price validation in Albanian on the right currency', async () => {
    server.use(
      detailHandler(),
      categoriesHandler(),
      http.put(api('/api/products/p-1/prices'), () => problem(400, 'validation_failed', { errors: { eur: ['The amount has too many decimals.'] } })),
    );
    renderRoutes('/products/p-1', { user: administrator() });

    await userEvent.type(await screen.findByLabelText('Çmimi në EUR'), '10');
    await userEvent.click(screen.getByRole('button', { name: 'Ruaj çmimet' }));

    const message = await screen.findByText('Çmimi në EUR mund të ketë deri në 2 shifra dhjetore dhe nuk mund të jetë negativ.');
    expect(message.closest('.ant-form-item')).toContainElement(screen.getByLabelText('Çmimi në EUR'));
    expect(screen.queryByText(/too many decimals/)).not.toBeInTheDocument();
  });

  it('offers a reload when the product changed meanwhile and never replays the prices', async () => {
    let loads = 0;
    let puts = 0;
    server.use(
      categoriesHandler(),
      http.get(api('/api/products/p-1'), () => {
        loads += 1;
        return HttpResponse.json(loads === 1 ? crown : { ...crown, prices: { all: 13000, eur: 110 }, version: 8 });
      }),
      http.put(api('/api/products/p-1/prices'), () => {
        puts += 1;
        return problem(409, 'concurrency_conflict');
      }),
    );
    renderRoutes('/products/p-1', { user: administrator() });

    await userEvent.type(await screen.findByLabelText('Çmimi në EUR'), '100');
    await userEvent.click(screen.getByRole('button', { name: 'Ruaj çmimet' }));
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Të dhënat janë ndryshuar ndërkohë.');
    await userEvent.click(within(alert).getByRole('button', { name: 'Ringarko' }));

    await waitFor(() => expect(screen.getByLabelText('Çmimi në ALL')).toHaveValue('13000'));
    expect(screen.getByLabelText('Çmimi në EUR')).toHaveValue('110.00');
    expect(puts).toBe(1);
  });
});

describe('catalog audit labels', () => {
  const t = i18n.t.bind(i18n);

  it('names the catalog and pricing actions and entity types in Albanian', () => {
    expect(t('audit.actions.product_category.created')).toBe('Krijim kategorie produkti');
    expect(t('audit.actions.product_category.updated')).toBe('Riemërtim kategorie produkti');
    expect(t('audit.actions.product_category.deleted')).toBe('Fshirje kategorie produkti');
    expect(t('audit.actions.product.created')).toBe('Krijim produkti');
    expect(t('audit.actions.product.updated')).toBe('Ndryshim produkti');
    expect(t('audit.actions.product.deleted')).toBe('Fshirje produkti');
    expect(t('audit.actions.product.prices_updated')).toBe('Ndryshim çmimesh standarde');
    expect(t('audit.actions.customer_price.created')).toBe('Shtim çmimi individual');
    expect(t('audit.actions.customer_price.updated')).toBe('Ndryshim çmimi individual');
    expect(t('audit.actions.customer_price.deleted')).toBe('Heqje çmimi individual');
    expect(t('audit.entityTypes.product_category')).toBe('Kategori produkti');
    expect(t('audit.entityTypes.product')).toBe('Produkt');
    expect(t('audit.entityTypes.customer_price')).toBe('Çmim individual');
  });

  it('describes product and price changes, and redacted price changes only as "changed"', () => {
    expect(describeChanges(JSON.stringify({ code: { from: 'ZR-1', to: 'ZR-01' }, unit: 'copë', category: { from: null, to: 'Kurora' } }), t)).toEqual([
      'Kodi: ZR-1 → ZR-01',
      'Njësia: copë',
      'Kategoria: (bosh) → Kurora',
    ]);
    expect(describeChanges(JSON.stringify({ ALL: { from: 12000, to: 13000 }, EUR: { from: null, to: 0 } }), t)).toEqual(['Çmimi ALL: 12000 → 13000', 'Çmimi EUR: (bosh) → 0']);
    // What GET /api/audit returns without Prices.View: identifying fields only, amounts as flags.
    const redacted = describeChanges(JSON.stringify({ ALLChanged: true, EURChanged: true }), t);
    expect(redacted).toEqual(['Çmimi ALL: u ndryshua', 'Çmimi EUR: u ndryshua']);
    const customerPrice = describeChanges(JSON.stringify({ customerId: 'c-1', productId: 'p-1', productCode: 'ZR-01', currency: 'EUR', amountChanged: true }), t);
    expect(customerPrice).toEqual(['Klienti (ID): c-1', 'Produkti (ID): p-1', 'Kodi i produktit: ZR-01', 'Monedha: EUR', 'Çmimi: u ndryshua']);
    expect([...redacted, ...customerPrice].join(' ')).not.toMatch(/\d{3}/);
  });

  it('shows redacted price entries on the audit page and keeps unknown actions readable', async () => {
    server.use(
      http.get(api('/api/audit'), () =>
        HttpResponse.json({
          items: [
            {
              id: 2,
              occurredAt: '2026-12-08T10:00:00Z',
              actorUserId: 'admin-1',
              actorUserName: 'admin',
              action: 'product.prices_updated',
              entityType: 'product',
              entityId: 'p-1',
              correlationId: null,
              changes: JSON.stringify({ ALLChanged: true }),
            },
            {
              id: 1,
              occurredAt: '2026-12-08T09:00:00Z',
              actorUserId: 'admin-1',
              actorUserName: 'admin',
              action: 'product.future_action',
              entityType: 'product',
              entityId: 'p-1',
              correlationId: null,
              changes: null,
            },
          ],
          page: 1,
          pageSize: 20,
          totalCount: 2,
        }),
      ),
    );
    renderRoutes('/audit', { user: user('Audit.View') });

    const row = (await screen.findByText('Ndryshim çmimesh standarde')).closest('tr')!;
    expect(within(row).getByText('Produkt')).toBeInTheDocument();
    expect(within(row).getByText('Çmimi ALL: u ndryshua')).toBeInTheDocument();
    expect(screen.getByText('product.future_action')).toBeInTheDocument();
  });
});
