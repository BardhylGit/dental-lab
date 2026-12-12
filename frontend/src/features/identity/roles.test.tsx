import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { administrator, api, problem } from '../../test/api';
import { renderRoutes } from '../../test/render';
import { server } from '../../test/server';
import { groupOf, permissionCatalog } from '../auth/permissions';
import type { RoleDetails } from './identityApi';

const catalogHandler = http.get(api('/api/permissions'), () =>
  HttpResponse.json(permissionCatalog.map((code) => ({ code, group: groupOf(code) }))),
);

const technician: RoleDetails = {
  id: 'role-tech',
  name: 'Teknik',
  description: 'Punë laboratori',
  permissions: ['Orders.View', 'Orders.Edit'],
  userCount: 2,
  version: 5,
};

const rolesHandler = http.get(api('/api/roles'), () =>
  HttpResponse.json([
    { id: 'role-tech', name: 'Teknik', description: 'Punë laboratori', permissionCount: 2, userCount: 2 },
    { id: 'role-old', name: 'I vjetër', description: null, permissionCount: 0, userCount: 0 },
  ]),
);

describe('roles list', () => {
  it('lists roles and deletes only roles without users', async () => {
    let deleted = false;
    server.use(
      rolesHandler,
      http.delete(api('/api/roles/role-old'), () => {
        deleted = true;
        return new HttpResponse(null, { status: 204 });
      }),
    );
    renderRoutes('/roles', { user: administrator() });

    expect(await screen.findByRole('button', { name: 'Fshi rolin Teknik' })).toBeDisabled();
    await userEvent.click(screen.getByRole('button', { name: 'Fshi rolin I vjetër' }));
    await userEvent.click(await screen.findByRole('button', { name: 'Fshi' }));

    expect(await screen.findByText('Roli u fshi.')).toBeInTheDocument();
    expect(deleted).toBe(true);
  });

  it('explains role_in_use from the API', async () => {
    server.use(rolesHandler, http.delete(api('/api/roles/role-old'), () => problem(409, 'role_in_use')));
    renderRoutes('/roles', { user: administrator() });

    await userEvent.click(await screen.findByRole('button', { name: 'Fshi rolin I vjetër' }));
    await userEvent.click(await screen.findByRole('button', { name: 'Fshi' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('Roli ka përdorues të caktuar dhe nuk mund të fshihet.');
  });
});

describe('role editor', () => {
  it('groups the permissions by module with Albanian labels, without showing identifiers', async () => {
    server.use(catalogHandler);
    renderRoutes('/roles/new', { user: administrator() });

    // The permission group (the menu also has an entry "Porositë").
    const orders = (await screen.findByText('Porositë', { selector: 'legend, legend *' })).closest('fieldset')!;
    expect(within(orders).getAllByRole('checkbox')).toHaveLength(7);
    expect(within(orders).getByLabelText('Krijo porosi')).toBeInTheDocument();
    expect(screen.getAllByRole('checkbox')).toHaveLength(permissionCatalog.length);
    expect(screen.queryByText('Orders.Create')).not.toBeInTheDocument();
  });

  it('creates a role with the exact permission identifiers', async () => {
    let body: unknown;
    server.use(
      catalogHandler,
      rolesHandler,
      http.post(api('/api/roles'), async ({ request }) => {
        body = await request.json();
        return HttpResponse.json({ ...technician, id: 'role-new' }, { status: 201 });
      }),
    );
    const { router } = renderRoutes('/roles/new', { user: administrator() });

    await userEvent.type(await screen.findByLabelText('Emri'), ' Recepsion ');
    await userEvent.click(screen.getByLabelText('Shiko klientët'));
    await userEvent.click(screen.getByLabelText('Krijo porosi'));
    await userEvent.click(screen.getByRole('button', { name: 'Ruaj' }));

    expect(await screen.findByText('Roli u krijua.')).toBeInTheDocument();
    await waitFor(() => expect(router.state.location.pathname).toBe('/roles'));
    expect(body).toEqual({ name: 'Recepsion', description: null, permissions: ['Customers.View', 'Orders.Create'] });
  });

  it('marks a taken role name on its field', async () => {
    server.use(catalogHandler, http.post(api('/api/roles'), () => problem(409, 'role_name_taken')));
    renderRoutes('/roles/new', { user: administrator() });

    await userEvent.type(await screen.findByLabelText('Emri'), 'Teknik');
    await userEvent.click(screen.getByRole('button', { name: 'Ruaj' }));

    expect(await screen.findByText('Ekziston tashmë një rol me këtë emër.')).toBeInTheDocument();
  });

  it('edits a role with its version and explains a concurrency conflict', async () => {
    let body: unknown;
    let version = 5;
    server.use(
      catalogHandler,
      http.get(api('/api/roles/role-tech'), () => HttpResponse.json({ ...technician, version, name: version === 5 ? 'Teknik' : 'Teknik i ri' })),
      http.put(api('/api/roles/role-tech'), async ({ request }) => {
        body = await request.json();
        version = 6;
        return problem(409, 'concurrency_conflict');
      }),
    );
    renderRoutes('/roles/role-tech', { user: administrator() });

    expect(await screen.findByDisplayValue('Teknik')).toBeInTheDocument();
    expect(screen.getByLabelText('Shiko porositë')).toBeChecked();
    await userEvent.click(screen.getByLabelText('Ndrysho porositë'));
    await userEvent.click(screen.getByRole('button', { name: 'Ruaj' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('Të dhënat janë ndryshuar ndërkohë');
    expect(body).toEqual({ name: 'Teknik', description: 'Punë laboratori', permissions: ['Orders.View'], version: 5 });

    await userEvent.click(screen.getByRole('button', { name: 'Ringarko' }));
    expect(await screen.findByDisplayValue('Teknik i ri')).toBeInTheDocument();
    expect(screen.getByLabelText('Ndrysho porositë')).toBeChecked();
  });

  it('offers only the permissions the signed-in user holds', async () => {
    server.use(catalogHandler);
    renderRoutes('/roles/new', { user: administrator({ permissions: ['Roles.Manage', 'Orders.View', 'Orders.Create'] }) });

    expect(await screen.findByLabelText('Krijo porosi')).toBeEnabled();
    expect(screen.getByLabelText('Shiko porositë')).toBeEnabled();
    expect(screen.getByLabelText('Shiko klientët')).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Ruaj' })).toBeEnabled();
  });

  it('makes a role with permissions beyond the user’s own read-only', async () => {
    server.use(catalogHandler, http.get(api('/api/roles/role-tech'), () => HttpResponse.json(technician)));
    renderRoutes('/roles/role-tech', { user: administrator({ permissions: ['Roles.Manage', 'Orders.View'] }) });

    expect(await screen.findByText('Ky rol ka leje që ju nuk i keni, prandaj nuk mund ta ndryshoni ose fshini.')).toBeInTheDocument();
    expect(screen.getByLabelText('Shiko porositë')).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Ruaj' })).toBeDisabled();
  });

  it('explains permission_delegation_forbidden from the API', async () => {
    server.use(catalogHandler, http.post(api('/api/roles'), () => problem(403, 'permission_delegation_forbidden')));
    renderRoutes('/roles/new', { user: administrator() });

    await userEvent.type(await screen.findByLabelText('Emri'), 'Recepsion');
    await userEvent.click(screen.getByRole('button', { name: 'Ruaj' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('përfshin leje që ju vetë nuk i keni');
  });

  it('explains the last-administrator rule', async () => {
    server.use(
      catalogHandler,
      http.get(api('/api/roles/role-tech'), () => HttpResponse.json(technician)),
      http.put(api('/api/roles/role-tech'), () => problem(409, 'last_administrator')),
    );
    renderRoutes('/roles/role-tech', { user: administrator() });

    await screen.findByDisplayValue('Teknik');
    await userEvent.click(screen.getByRole('button', { name: 'Ruaj' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('duhet të mbetet të paktën një administrator aktiv');
  });
});
