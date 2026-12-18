import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { administrator, api, problem, testUser } from '../../test/api';
import { renderRoutes } from '../../test/render';
import { server } from '../../test/server';
import type { LaboratorySettings } from './settingsApi';

const initial: LaboratorySettings = {
  name: 'Laboratori Test',
  address: null,
  phone: null,
  email: null,
  website: null,
  businessIdentifier: null,
  allBankAccount: { bankName: null, iban: null, swift: null },
  eurBankAccount: { bankName: null, iban: null, swift: null },
  printPatientReferenceOnQuotations: false,
  printPatientReferenceOnInvoices: false,
  logo: null,
  version: 7,
};

const withLogo: LaboratorySettings = {
  ...initial,
  logo: { contentType: 'image/png', sizeBytes: 3, sha256: 'abc', uploadedAt: '2026-12-08T10:00:00Z' },
  version: 8,
};

beforeEach(() => {
  // jsdom has no object URLs.
  URL.createObjectURL = vi.fn(() => 'blob:logo');
  URL.revokeObjectURL = vi.fn();
});

afterEach(() => {
  vi.restoreAllMocks();
});

describe('settings page', () => {
  it('is in the menu and reachable only with Settings.Manage, without loading anything otherwise', async () => {
    renderRoutes('/settings', { user: testUser({ permissions: ['Users.Manage'] }) });

    expect(await screen.findByText('Nuk keni akses')).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Konfigurimet' })).not.toBeInTheDocument();
    // No handler for /api/settings exists: any request would fail the test (MSW rejects unhandled requests).
  });

  it('saves the settings with the loaded version and the exact contract', async () => {
    let body: unknown;
    server.use(
      http.get(api('/api/settings'), () => HttpResponse.json(initial)),
      http.put(api('/api/settings'), async ({ request }) => {
        body = await request.json();
        return HttpResponse.json({ ...initial, name: 'Laboratori i Ri', version: 9 });
      }),
    );
    renderRoutes('/settings', { user: administrator() });

    expect(await screen.findByRole('link', { name: 'Konfigurimet' })).toBeInTheDocument();
    const name = await screen.findByLabelText('Emri i laboratorit');
    await userEvent.clear(name);
    await userEvent.type(name, ' Laboratori i Ri ');
    await userEvent.type(screen.getByLabelText('NIPT (opsional)'), 'L12345678A');
    await userEvent.type(screen.getAllByLabelText('IBAN')[0]!, 'AL47 2121 1009 0000 0002 3569 8741');
    await userEvent.click(screen.getByLabelText('Printo referencën e pacientit në preventivë'));
    await userEvent.click(screen.getByRole('button', { name: 'Ruaj' }));

    expect(await screen.findByText('Konfigurimet u ruajtën.')).toBeInTheDocument();
    expect(body).toEqual({
      name: 'Laboratori i Ri',
      address: null,
      phone: null,
      email: null,
      website: null,
      businessIdentifier: 'L12345678A',
      allBankAccount: { bankName: null, iban: 'AL47 2121 1009 0000 0002 3569 8741', swift: null },
      eurBankAccount: { bankName: null, iban: null, swift: null },
      printPatientReferenceOnQuotations: true,
      printPatientReferenceOnInvoices: false,
      version: 7,
    });
  });

  it('requires an IBAN when bank details are entered', async () => {
    server.use(http.get(api('/api/settings'), () => HttpResponse.json(initial)));
    renderRoutes('/settings', { user: administrator() });

    await userEvent.type((await screen.findAllByLabelText('Banka'))[1]!, 'Banka EUR');
    await userEvent.click(screen.getByRole('button', { name: 'Ruaj' }));

    expect(await screen.findByText('Shkruani IBAN-in e llogarisë.')).toBeInTheDocument();
  });

  it('shows server validation on the nested fields in Albanian', async () => {
    server.use(
      http.get(api('/api/settings'), () => HttpResponse.json(initial)),
      http.put(api('/api/settings'), () =>
        problem(400, 'validation_failed', { errors: { 'eurBankAccount.iban': ['The IBAN is not valid.'], Email: ['bad'] } }),
      ),
    );
    renderRoutes('/settings', { user: administrator() });

    await userEvent.type((await screen.findAllByLabelText('IBAN'))[1]!, 'DE00');
    await userEvent.click(screen.getByRole('button', { name: 'Ruaj' }));

    expect(await screen.findByText('IBAN-i nuk është i vlefshëm.')).toBeInTheDocument();
    expect(screen.getByText('Adresa e email-it nuk është e vlefshme.')).toBeInTheDocument();
    expect(screen.queryByText('The IBAN is not valid.')).not.toBeInTheDocument();
  });

  it('reports a concurrent change and reloads the latest values', async () => {
    let current = initial;
    server.use(
      http.get(api('/api/settings'), () => HttpResponse.json(current)),
      http.put(api('/api/settings'), () => {
        current = { ...initial, name: 'Ndryshuar nga tjetër', version: 10 };
        return problem(409, 'concurrency_conflict');
      }),
    );
    renderRoutes('/settings', { user: administrator() });

    await screen.findByDisplayValue('Laboratori Test');
    await userEvent.click(screen.getByRole('button', { name: 'Ruaj' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Të dhënat janë ndryshuar ndërkohë');

    await userEvent.click(screen.getByRole('button', { name: 'Ringarko' }));
    expect(await screen.findByDisplayValue('Ndryshuar nga tjetër')).toBeInTheDocument();
  });

  it('uploads a logo as multipart and shows its preview', async () => {
    server.use(
      http.get(api('/api/settings'), () => HttpResponse.json(initial)),
      http.get(api('/api/settings/logo'), () => new HttpResponse(new Uint8Array([1, 2, 3]), { headers: { 'Content-Type': 'image/png' } })),
    );
    const { container, apiClient } = renderRoutes('/settings', { user: administrator() });
    // jsdom's FormData can't travel through Node's fetch, so the upload itself is answered here; the
    // multipart transport is covered by the API client's own (node) tests.
    const originalSend = apiClient.send.bind(apiClient);
    let uploaded: FormDataEntryValue | null = null;
    vi.spyOn(apiClient, 'send').mockImplementation((path, options) => {
      if (path === '/api/settings/logo' && options?.method === 'PUT' && options.body instanceof FormData) {
        uploaded = options.body.get('file');
        return Promise.resolve(HttpResponse.json(withLogo));
      }

      return originalSend(path, options);
    });

    expect(await screen.findByText('Nuk ka logo.')).toBeInTheDocument();
    const input = container.querySelector<HTMLInputElement>('input[type="file"]')!;
    await userEvent.upload(input, new File([new Uint8Array([1, 2, 3])], 'logo.png', { type: 'image/png' }));

    expect(await screen.findByText('Logoja u ruajt.')).toBeInTheDocument();
    expect(uploaded).toBeInstanceOf(File);
    expect((uploaded as unknown as File).name).toBe('logo.png');
    expect(await screen.findByRole('img', { name: 'Logoja e laboratorit' })).toHaveAttribute('src', 'blob:logo');
    expect(screen.getByRole('button', { name: /Zëvendëso logon/ })).toBeInTheDocument();
  });

  it('refuses an oversized or non-image logo before uploading', async () => {
    server.use(http.get(api('/api/settings'), () => HttpResponse.json(initial)));
    const { container } = renderRoutes('/settings', { user: administrator() });

    await screen.findByText('Nuk ka logo.');
    const input = container.querySelector<HTMLInputElement>('input[type="file"]')!;
    await userEvent.upload(input, new File([new Uint8Array(1024 * 1024 + 1)], 'big.png', { type: 'image/png' }));

    expect(await screen.findByText('Logoja duhet të jetë deri në 1 MB.')).toBeInTheDocument();
  });

  it('removes the logo', async () => {
    let removed = false;
    server.use(
      http.get(api('/api/settings'), () => HttpResponse.json(withLogo)),
      http.get(api('/api/settings/logo'), () => new HttpResponse(new Uint8Array([1, 2, 3]), { headers: { 'Content-Type': 'image/png' } })),
      http.delete(api('/api/settings/logo'), () => {
        removed = true;
        return HttpResponse.json({ ...initial, version: 9 });
      }),
    );
    renderRoutes('/settings', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: /Hiq logon/ }));

    expect(await screen.findByText('Logoja u hoq.')).toBeInTheDocument();
    await waitFor(() => expect(screen.getByText('Nuk ka logo.')).toBeInTheDocument());
    expect(removed).toBe(true);
  });
});
