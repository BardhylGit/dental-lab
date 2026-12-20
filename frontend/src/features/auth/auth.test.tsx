import { act, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { administrator, api, antiforgeryHandler, meHandler, problem, testUser } from '../../test/api';
import { renderRoutes } from '../../test/render';
import { server } from '../../test/server';
import { currentUserKey } from './authApi';
import { safeReturnPath } from './guards';

const emptyPage = { items: [], page: 1, pageSize: 20, totalCount: 0 };

async function signIn(userName = 'ana', password = 'correct-horse') {
  await userEvent.type(await screen.findByLabelText('Emri i përdoruesit'), userName);
  await userEvent.type(screen.getByLabelText('Fjalëkalimi'), password);
  await userEvent.click(screen.getByRole('button', { name: 'Hyr' }));
}

describe('initialization', () => {
  it('loads the current user and shows the app', async () => {
    renderRoutes('/', { user: testUser({ fullName: 'Ana Hoxha' }) });

    expect(screen.getByRole('status')).toBeInTheDocument(); // loading state while `me` is pending
    expect(await screen.findByRole('heading', { name: 'Mirë se vini në DentalLab' })).toBeInTheDocument();
    expect(screen.getByText('Ana Hoxha')).toBeInTheDocument();
  });

  it('sends a signed-out visitor to the login page and returns there after login', async () => {
    const { router } = renderRoutes('/users?search=x', { user: null });
    server.use(
      http.post(api('/api/auth/login'), () => HttpResponse.json(administrator())),
      http.get(api('/api/users'), () => HttpResponse.json(emptyPage)),
    );

    expect(await screen.findByRole('button', { name: 'Hyr' })).toBeInTheDocument();
    expect(router.state.location.pathname).toBe('/login');

    await signIn('admin');

    await waitFor(() => expect(router.state.location.pathname).toBe('/users'));
    expect(router.state.location.search).toBe('?search=x');
    expect(await screen.findByRole('heading', { name: 'Përdoruesit' })).toBeInTheDocument();
  });

  it('shows a network failure as an error with retry, not as signed out', async () => {
    let fail = true;
    server.use(
      http.get(api('/api/auth/me'), () => (fail ? HttpResponse.error() : HttpResponse.json(testUser()))),
      antiforgeryHandler(),
    );
    const { router } = renderRoutes('/');

    // Network errors are retried once (queryClient), then shown with a retry button.
    expect(await screen.findByText(/Shërbimi nuk mund të kontaktohet/, undefined, { timeout: 5000 })).toBeInTheDocument();
    expect(router.state.location.pathname).toBe('/');

    fail = false;
    await userEvent.click(screen.getByRole('button', { name: 'Provo përsëri' }));

    expect(await screen.findByRole('heading', { name: 'Mirë se vini në DentalLab' })).toBeInTheDocument();
  });

  it('sends a signed-in user away from the login page', async () => {
    const { router } = renderRoutes('/login', { user: testUser() });

    await waitFor(() => expect(router.state.location.pathname).toBe('/'));
  });

  it.each([
    [undefined, '/'],
    ['/users', '/users'],
    ['/login', '/'],
    ['/change-password', '/'],
    ['//evil.example', '/'],
    ['https://evil.example', '/'],
  ])('returns only to safe in-app paths (%s → %s)', (from, expected) => {
    expect(safeReturnPath(from)).toBe(expected);
  });
});

describe('login', () => {
  it('shows one generic message for invalid credentials and clears the password', async () => {
    renderRoutes('/login', { user: null });
    server.use(http.post(api('/api/auth/login'), () => problem(401, 'invalid_credentials')));

    await signIn('ana', 'wrong-password');

    expect(await screen.findByRole('alert')).toHaveTextContent('Emri i përdoruesit ose fjalëkalimi nuk është i saktë');
    expect(screen.getByLabelText('Fjalëkalimi')).toHaveValue('');
    expect(screen.getByLabelText('Emri i përdoruesit')).toHaveValue('ana');
  });

  it('validates the fields before sending anything', async () => {
    renderRoutes('/login', { user: null });

    await userEvent.click(await screen.findByRole('button', { name: 'Hyr' }));

    expect(await screen.findByText('Shkruani emrin e përdoruesit.')).toBeInTheDocument();
    expect(screen.getByText('Shkruani fjalëkalimin.')).toBeInTheDocument();
  });

  it('starts with a fresh antiforgery token and fetches a new one after login', async () => {
    const tokensSeen: (string | null)[] = [];
    const { antiforgery } = renderRoutes('/login', { user: null });
    server.use(
      http.post(api('/api/auth/login'), ({ request }) => {
        tokensSeen.push(request.headers.get('X-XSRF-TOKEN'));
        return HttpResponse.json(testUser());
      }),
      http.post(api('/api/auth/logout'), ({ request }) => {
        tokensSeen.push(request.headers.get('X-XSRF-TOKEN'));
        return new HttpResponse(null, { status: 204 });
      }),
    );

    await signIn();
    await userEvent.click(await screen.findByRole('button', { name: /Dil$/ }));

    await screen.findByRole('button', { name: 'Hyr' });
    expect(tokensSeen).toEqual(['token-1', 'token-2']); // the post-login request didn't reuse the anonymous token
    expect(antiforgery.issued()).toBe(2);
  });

  it('sends a user with a pending password change to the change-password page', async () => {
    const { router } = renderRoutes('/login', { user: null });
    server.use(http.post(api('/api/auth/login'), () => HttpResponse.json(administrator({ mustChangePassword: true }))));

    await signIn('admin');

    expect(await screen.findByText('Duhet të vendosni një fjalëkalim të ri përpara se të përdorni aplikacionin.')).toBeInTheDocument();
    expect(router.state.location.pathname).toBe('/change-password');
  });
});

describe('mandatory password change', () => {
  it('blocks every page until the password is changed, then restores access', async () => {
    const me = meHandler(administrator({ mustChangePassword: true }), administrator());
    let changeBody: unknown;
    server.use(
      me,
      antiforgeryHandler(),
      http.post(api('/api/auth/change-password'), async ({ request }) => {
        changeBody = await request.json();
        return new HttpResponse(null, { status: 204 });
      }),
      // Since T31 the landing page of a user with Dashboard.View is the dashboard.
      http.get(api('/api/dashboard'), () => HttpResponse.json({ today: '2026-12-20' })),
    );
    const { router } = renderRoutes('/users');

    await screen.findByText('Duhet të vendosni një fjalëkalim të ri përpara se të përdorni aplikacionin.');
    expect(router.state.location.pathname).toBe('/change-password');
    expect(screen.queryByRole('navigation')).not.toBeInTheDocument();

    await userEvent.type(screen.getByLabelText('Fjalëkalimi aktual'), 'initial-secret');
    await userEvent.type(screen.getByLabelText('Fjalëkalimi i ri'), 'brand-new-secret');
    await userEvent.type(screen.getByLabelText('Përsërit fjalëkalimin e ri'), 'brand-new-secret');
    await userEvent.click(screen.getByRole('button', { name: 'Ruaj fjalëkalimin' }));

    expect(await screen.findByRole('heading', { name: 'Paneli' })).toBeInTheDocument();
    expect(changeBody).toEqual({ currentPassword: 'initial-secret', newPassword: 'brand-new-secret' });
    expect(within(screen.getByRole('navigation', { name: 'Navigimi kryesor' })).getByRole('link', { name: 'Përdoruesit' })).toBeInTheDocument();
  });

  it('checks the confirmation locally and shows server validation on the fields', async () => {
    server.use(
      meHandler(testUser({ mustChangePassword: true })),
      antiforgeryHandler(),
      http.post(api('/api/auth/change-password'), () =>
        problem(400, 'validation_failed', { errors: { currentPassword: ['Incorrect password.'] } }),
      ),
    );
    renderRoutes('/change-password');

    await userEvent.type(await screen.findByLabelText('Fjalëkalimi aktual'), 'wrong-one');
    await userEvent.type(screen.getByLabelText('Fjalëkalimi i ri'), 'brand-new-secret');
    await userEvent.type(screen.getByLabelText('Përsërit fjalëkalimin e ri'), 'something-else');
    await userEvent.click(screen.getByRole('button', { name: 'Ruaj fjalëkalimin' }));
    expect(await screen.findByText('Fjalëkalimet nuk përputhen.')).toBeInTheDocument();

    await userEvent.clear(screen.getByLabelText('Përsërit fjalëkalimin e ri'));
    await userEvent.type(screen.getByLabelText('Përsërit fjalëkalimin e ri'), 'brand-new-secret');
    await userEvent.click(screen.getByRole('button', { name: 'Ruaj fjalëkalimin' }));

    expect(await screen.findByText('Fjalëkalimi aktual nuk është i saktë.')).toBeInTheDocument();
    expect(screen.queryByText('Incorrect password.')).not.toBeInTheDocument(); // never the server's text
  });

  it('follows a 403 password_change_required from any request', async () => {
    const me = meHandler(administrator(), administrator({ mustChangePassword: true }));
    server.use(me, antiforgeryHandler(), http.get(api('/api/users'), () => problem(403, 'password_change_required')));
    const { router } = renderRoutes('/users');

    await waitFor(() => expect(router.state.location.pathname).toBe('/change-password'));
    expect(me.calls()).toBe(2);
  });
});

describe('logout and session end', () => {
  it('logs out, drops all user data and shows a notice', async () => {
    server.use(
      http.get(api('/api/users'), () => HttpResponse.json(emptyPage)),
      http.post(api('/api/auth/logout'), () => new HttpResponse(null, { status: 204 })),
    );
    const { router, queryClient } = renderRoutes('/users', { user: administrator() });
    await screen.findByText('Nuk u gjet asnjë përdorues.');
    expect(queryClient.getQueryCache().findAll({ queryKey: ['identity'] }).length).toBeGreaterThan(0);

    await userEvent.click(screen.getByRole('button', { name: /Dil$/ }));

    expect(await screen.findByText('Dolët nga aplikacioni.')).toBeInTheDocument();
    expect(router.state.location.pathname).toBe('/login');
    expect(queryClient.getQueryCache().findAll({ queryKey: ['identity'] })).toHaveLength(0);
    expect(queryClient.getQueryData(currentUserKey)).toBeNull();
  });

  it('stays signed in when logout fails because of the network', async () => {
    server.use(http.post(api('/api/auth/logout'), () => HttpResponse.error()));
    const { router } = renderRoutes('/', { user: testUser() });

    await userEvent.click(await screen.findByRole('button', { name: /Dil$/ }));

    expect(await screen.findByText(/Shërbimi nuk mund të kontaktohet/)).toBeInTheDocument();
    expect(router.state.location.pathname).toBe('/');
    expect(screen.getByText('Ana Hoxha')).toBeInTheDocument();
  });

  it('ends the session once when several requests return 401 together', async () => {
    const role = http.get(api('/api/roles/role-9'), () => problem(401, 'unauthorized'));
    const catalog = http.get(api('/api/permissions'), () => problem(401, 'unauthorized'));
    server.use(role, catalog);
    const { router, queryClient, me } = renderRoutes('/roles/role-9', { user: administrator() });

    expect(await screen.findByText('Sesioni juaj përfundoi ose aksesi juaj u ndryshua. Identifikohuni përsëri.')).toBeInTheDocument();
    expect(router.state.location.pathname).toBe('/login');
    expect(router.state.location.state).toEqual({ from: '/roles/role-9' });
    expect(queryClient.getQueryCache().findAll({ queryKey: ['identity'] })).toHaveLength(0);
    expect(me.calls()).toBe(1); // no refetch loop
  });

  it('ends the session when `me` reports it revoked (deactivated user, role change)', async () => {
    const me = meHandler(testUser(), null);
    server.use(me, antiforgeryHandler());
    const { router, queryClient } = renderRoutes('/');
    await screen.findByText('Ana Hoxha');

    await act(() => queryClient.invalidateQueries({ queryKey: currentUserKey })); // e.g. window focus

    expect(await screen.findByText('Sesioni juaj përfundoi ose aksesi juaj u ndryshua. Identifikohuni përsëri.')).toBeInTheDocument();
    expect(router.state.location.pathname).toBe('/login');
  });

  it("never shows the previous user's data to the next user", async () => {
    let current = administrator();
    server.use(
      http.get(api('/api/users'), () =>
        HttpResponse.json({ ...emptyPage, items: [{ id: 'u-9', userName: 'secret', fullName: 'Secret Person', email: null, role: { id: 'r', name: 'R' }, isActive: true, canLogin: true, mustChangePassword: false }], totalCount: 1 }),
      ),
      http.post(api('/api/auth/logout'), () => new HttpResponse(null, { status: 204 })),
      http.post(api('/api/auth/login'), () => HttpResponse.json(current)),
    );
    const { router, queryClient } = renderRoutes('/users', { user: administrator() });
    await screen.findByText('Secret Person');

    await userEvent.click(screen.getByRole('button', { name: /Dil$/ }));
    current = testUser({ id: 'user-2', fullName: 'Besa Lala' });
    await signIn('besa');
    await screen.findByText('Besa Lala');
    await act(() => router.navigate('/users'));

    expect(await screen.findByText('Nuk keni akses')).toBeInTheDocument();
    expect(screen.queryByText('Secret Person')).not.toBeInTheDocument();
    expect(queryClient.getQueryCache().findAll({ queryKey: ['identity'] })).toHaveLength(0);
  });
});

describe('permissions', () => {
  it('refreshes permissions after a 403 and hides what is no longer allowed', async () => {
    const me = meHandler(testUser({ permissions: ['Users.Manage'] }), testUser());
    server.use(me, antiforgeryHandler(), http.get(api('/api/users'), () => problem(403, 'forbidden')));
    renderRoutes('/users');

    expect(await screen.findByText('Nuk keni akses')).toBeInTheDocument();
    const menu = within(screen.getByRole('navigation', { name: 'Navigimi kryesor' }));
    expect(menu.queryByRole('link', { name: 'Përdoruesit' })).not.toBeInTheDocument();
    expect(me.calls()).toBe(2);
  });

  it('shows menu entries only for granted permissions and protects direct URLs', async () => {
    const { router } = renderRoutes('/', { user: testUser({ permissions: ['Users.Manage'] }) });

    const menu = within(await screen.findByRole('navigation', { name: 'Navigimi kryesor' }));
    expect(menu.getByRole('link', { name: 'Përdoruesit' })).toBeInTheDocument();
    expect(menu.queryByRole('link', { name: 'Rolet' })).not.toBeInTheDocument();

    await act(() => router.navigate('/roles'));
    expect(await screen.findByText('Nuk keni akses')).toBeInTheDocument();
    await act(() => router.navigate('/roles/new'));
    expect(await screen.findByText('Nuk keni akses')).toBeInTheDocument();
  });

  it('never relies on the role name: an "Administrator" role without permissions sees nothing extra', async () => {
    renderRoutes('/', { user: testUser({ role: { id: 'r', name: 'Administrator' } }) });

    const menu = within(await screen.findByRole('navigation', { name: 'Navigimi kryesor' }));
    expect(menu.getAllByRole('menuitem')).toHaveLength(1);
  });
});
