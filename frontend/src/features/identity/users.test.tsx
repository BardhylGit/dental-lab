import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { administrator, api, problem } from '../../test/api';
import { renderRoutes } from '../../test/render';
import { server } from '../../test/server';
import type { UserDetails, UserSummary } from './identityApi';

const roles = [
  { id: 'role-admin', name: 'Administrator', description: null, permissionCount: 38, userCount: 1 },
  { id: 'role-tech', name: 'Teknik', description: null, permissionCount: 3, userCount: 2 },
];

const ana: UserSummary = {
  id: 'u-1',
  userName: 'ana',
  fullName: 'Ana Hoxha',
  email: null,
  role: { id: 'role-tech', name: 'Teknik' },
  isActive: true,
  canLogin: true,
  mustChangePassword: false,
};

const besa: UserSummary = { ...ana, id: 'u-2', userName: 'besa', fullName: 'Besa Lala', canLogin: false, isActive: false };

function listHandler(requests: URL[] = [], items: UserSummary[] = [ana, besa], totalCount = items.length) {
  return http.get(api('/api/users'), ({ request }) => {
    const url = new URL(request.url);
    requests.push(url);
    return HttpResponse.json({ items, page: Number(url.searchParams.get('page')), pageSize: Number(url.searchParams.get('pageSize')), totalCount });
  });
}

const rolesHandler = http.get(api('/api/roles'), () => HttpResponse.json(roles));

/** Picks an option in an Ant Design Select opened from its labelled input. */
async function choose(label: string, option: string) {
  await userEvent.click(screen.getByLabelText(label));
  const options = await screen.findAllByTitle(option);
  await userEvent.click(options[options.length - 1]!);
}

describe('users list', () => {
  it('lists users with role and status, and filters and pages on the server', async () => {
    const requests: URL[] = [];
    server.use(listHandler(requests, [ana, besa], 45));
    renderRoutes('/users', { user: administrator() });

    const row = (await screen.findByText('Besa Lala')).closest('tr')!;
    expect(within(row).getByText('Joaktiv')).toBeInTheDocument();
    expect(within(row).getByText('Pa akses në aplikacion')).toBeInTheDocument();
    expect(requests.at(-1)?.search).toBe('?page=1&pageSize=20');

    await userEvent.type(screen.getByLabelText('Kërko sipas emrit ose përdoruesit'), 'hox{Enter}');
    await waitFor(() => expect(requests.at(-1)?.searchParams.get('search')).toBe('hox'));

    await choose('Statusi', 'Joaktivë');
    await waitFor(() => expect(requests.at(-1)?.searchParams.get('isActive')).toBe('false'));
    expect(requests.at(-1)?.searchParams.get('page')).toBe('1');

    await userEvent.click(within(screen.getByRole('listitem', { name: '2' })).getByText('2'));
    await waitFor(() => expect(requests.at(-1)?.searchParams.get('page')).toBe('2'));
    expect(requests.at(-1)?.searchParams.get('search')).toBe('hox');
  });

  it('offers a password reset only to users with application access', async () => {
    server.use(listHandler());
    renderRoutes('/users', { user: administrator() });

    expect(await screen.findByRole('button', { name: 'Rivendos fjalëkalimin e Ana Hoxha' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Rivendos fjalëkalimin e Besa Lala' })).not.toBeInTheDocument();
  });

  it('shows the access-denied page and calls no API without Users.Manage', async () => {
    const requests: URL[] = [];
    server.use(listHandler(requests));
    renderRoutes('/users', { user: administrator({ permissions: ['Roles.Manage'] }) });

    expect(await screen.findByText('Nuk keni akses')).toBeInTheDocument();
    expect(requests).toHaveLength(0);
  });
});

describe('creating users', () => {
  it('creates an employee without application access, who has no password', async () => {
    let body: unknown;
    server.use(
      listHandler(),
      rolesHandler,
      http.post(api('/api/users'), async ({ request }) => {
        body = await request.json();
        return HttpResponse.json({ ...besa, id: 'u-3', version: 1 }, { status: 201 });
      }),
    );
    renderRoutes('/users', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: /Shto përdorues/ }));
    const dialog = within(await screen.findByRole('dialog'));
    await userEvent.type(dialog.getByLabelText('Emri i përdoruesit'), 'besa');
    await userEvent.type(dialog.getByLabelText('Emri i plotë'), 'Besa Lala');
    await choose('Roli', 'Teknik');
    await userEvent.click(dialog.getByLabelText('Akses në aplikacion'));
    expect(dialog.queryByLabelText('Fjalëkalimi fillestar')).not.toBeInTheDocument();
    await userEvent.click(dialog.getByRole('button', { name: 'Ruaj' }));

    expect(await screen.findByText('Përdoruesi u krijua.')).toBeInTheDocument();
    expect(body).toEqual({ userName: 'besa', fullName: 'Besa Lala', email: null, roleId: 'role-tech', canLogin: false, password: null });
  });

  it('shows server validation on the fields, also for C# property names', async () => {
    server.use(
      listHandler(),
      rolesHandler,
      http.post(api('/api/users'), () =>
        problem(400, 'validation_failed', { errors: { UserName: ['The UserName field is required.'], password: ['Passwords must be at least 6 characters.'] } }),
      ),
    );
    renderRoutes('/users', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: /Shto përdorues/ }));
    const dialog = within(await screen.findByRole('dialog'));
    await userEvent.type(dialog.getByLabelText('Emri i përdoruesit'), 'x y');
    await userEvent.type(dialog.getByLabelText('Emri i plotë'), 'Besa');
    await choose('Roli', 'Teknik');
    await userEvent.type(dialog.getByLabelText('Fjalëkalimi fillestar'), 'secret1');
    await userEvent.click(dialog.getByRole('button', { name: 'Ruaj' }));

    expect(await dialog.findByText(/Emri i përdoruesit nuk është i vlefshëm/)).toBeInTheDocument();
    expect(dialog.getByText('Fjalëkalimi duhet të ketë të paktën 6 karaktere.')).toBeInTheDocument();
    expect(screen.queryByText(/must be at least/)).not.toBeInTheDocument();
  });

  it('marks a taken user name on its field', async () => {
    server.use(listHandler(), rolesHandler, http.post(api('/api/users'), () => problem(409, 'user_name_taken')));
    renderRoutes('/users', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: /Shto përdorues/ }));
    const dialog = within(await screen.findByRole('dialog'));
    await userEvent.type(dialog.getByLabelText('Emri i përdoruesit'), 'ana');
    await userEvent.type(dialog.getByLabelText('Emri i plotë'), 'Ana');
    await choose('Roli', 'Teknik');
    await userEvent.type(dialog.getByLabelText('Fjalëkalimi fillestar'), 'secret1');
    await userEvent.click(dialog.getByRole('button', { name: 'Ruaj' }));

    expect(await dialog.findByText('Ky emër përdoruesi është i zënë.')).toBeInTheDocument();
  });
});

describe('editing users', () => {
  const details: UserDetails = { ...ana, version: 7 };

  it('assigns a role with the current version', async () => {
    let body: unknown;
    server.use(
      listHandler(),
      rolesHandler,
      http.get(api('/api/users/u-1'), () => HttpResponse.json(details)),
      http.put(api('/api/users/u-1'), async ({ request }) => {
        body = await request.json();
        return HttpResponse.json({ ...details, role: { id: 'role-admin', name: 'Administrator' }, version: 8 });
      }),
    );
    renderRoutes('/users', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: 'Ndrysho Ana Hoxha' }));
    const dialog = within(await screen.findByRole('dialog'));
    expect(await dialog.findByDisplayValue('Ana Hoxha')).toBeInTheDocument();
    expect(dialog.getByLabelText('Emri i përdoruesit')).toBeDisabled();
    await choose('Roli', 'Administrator');
    await userEvent.click(dialog.getByRole('button', { name: 'Ruaj' }));

    expect(await screen.findByText('Ndryshimet u ruajtën.')).toBeInTheDocument();
    expect(body).toEqual({ fullName: 'Ana Hoxha', email: null, roleId: 'role-admin', isActive: true, canLogin: true, version: 7 });
  });

  it('deactivates a user and revokes application access', async () => {
    let body: unknown;
    server.use(
      listHandler(),
      rolesHandler,
      http.get(api('/api/users/u-1'), () => HttpResponse.json(details)),
      http.put(api('/api/users/u-1'), async ({ request }) => {
        body = await request.json();
        return HttpResponse.json({ ...details, isActive: false, canLogin: false, version: 8 });
      }),
    );
    renderRoutes('/users', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: 'Ndrysho Ana Hoxha' }));
    const dialog = within(await screen.findByRole('dialog'));
    await dialog.findByDisplayValue('Ana Hoxha');
    await userEvent.click(dialog.getByLabelText('Aktiv'));
    await userEvent.click(dialog.getByLabelText('Akses në aplikacion'));
    await userEvent.click(dialog.getByRole('button', { name: 'Ruaj' }));

    await screen.findByText('Ndryshimet u ruajtën.');
    expect(body).toMatchObject({ isActive: false, canLogin: false, version: 7 });
  });

  it('explains a concurrency conflict and reloads the latest version', async () => {
    let version = 7;
    server.use(
      listHandler(),
      rolesHandler,
      http.get(api('/api/users/u-1'), () => HttpResponse.json({ ...details, fullName: version === 7 ? 'Ana Hoxha' : 'Ana H.', version })),
      http.put(api('/api/users/u-1'), () => {
        version = 9;
        return problem(409, 'concurrency_conflict');
      }),
    );
    renderRoutes('/users', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: 'Ndrysho Ana Hoxha' }));
    const dialog = within(await screen.findByRole('dialog'));
    await dialog.findByDisplayValue('Ana Hoxha');
    await userEvent.click(dialog.getByRole('button', { name: 'Ruaj' }));

    expect(await dialog.findByRole('alert')).toHaveTextContent('Të dhënat janë ndryshuar ndërkohë');
    await userEvent.click(dialog.getByRole('button', { name: 'Ringarko' }));
    expect(await dialog.findByDisplayValue('Ana H.')).toBeInTheDocument();
  });

  it('explains the last-administrator rule', async () => {
    server.use(
      listHandler(),
      rolesHandler,
      http.get(api('/api/users/u-1'), () => HttpResponse.json(details)),
      http.put(api('/api/users/u-1'), () => problem(409, 'last_administrator')),
    );
    renderRoutes('/users', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: 'Ndrysho Ana Hoxha' }));
    const dialog = within(await screen.findByRole('dialog'));
    await dialog.findByDisplayValue('Ana Hoxha');
    await userEvent.click(dialog.getByLabelText('Aktiv'));
    await userEvent.click(dialog.getByRole('button', { name: 'Ruaj' }));

    expect(await dialog.findByRole('alert')).toHaveTextContent('duhet të mbetet të paktën një administrator aktiv');
  });
});

describe('password reset', () => {
  it('resets a password after a matching confirmation', async () => {
    let body: unknown;
    server.use(
      listHandler(),
      http.post(api('/api/users/u-1/reset-password'), async ({ request }) => {
        body = await request.json();
        return new HttpResponse(null, { status: 204 });
      }),
    );
    renderRoutes('/users', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: 'Rivendos fjalëkalimin e Ana Hoxha' }));
    const dialog = within(await screen.findByRole('dialog'));
    await userEvent.type(dialog.getByLabelText('Fjalëkalimi i ri'), 'reset-secret');
    await userEvent.type(dialog.getByLabelText('Përsërit fjalëkalimin e ri'), 'other-secret');
    await userEvent.click(dialog.getByRole('button', { name: 'Rivendos' }));
    expect(await dialog.findByText('Fjalëkalimet nuk përputhen.')).toBeInTheDocument();
    expect(body).toBeUndefined();

    await userEvent.clear(dialog.getByLabelText('Përsërit fjalëkalimin e ri'));
    await userEvent.type(dialog.getByLabelText('Përsërit fjalëkalimin e ri'), 'reset-secret');
    await userEvent.click(dialog.getByRole('button', { name: 'Rivendos' }));

    expect(await screen.findByText('Fjalëkalimi u rivendos.')).toBeInTheDocument();
    expect(body).toEqual({ newPassword: 'reset-secret' });
  });

  it('shows a permission-denied answer from the API even though the button was shown', async () => {
    server.use(listHandler(), http.post(api('/api/users/u-1/reset-password'), () => problem(403, 'forbidden')));
    renderRoutes('/users', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: 'Rivendos fjalëkalimin e Ana Hoxha' }));
    const dialog = within(await screen.findByRole('dialog'));
    await userEvent.type(dialog.getByLabelText('Fjalëkalimi i ri'), 'reset-secret');
    await userEvent.type(dialog.getByLabelText('Përsërit fjalëkalimin e ri'), 'reset-secret');
    await userEvent.click(dialog.getByRole('button', { name: 'Rivendos' }));

    expect(await dialog.findByRole('alert')).toHaveTextContent('Nuk keni leje për këtë veprim.');
  });
});
