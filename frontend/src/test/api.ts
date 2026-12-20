import { http, HttpResponse } from 'msw';
import type { CurrentUser } from '../features/auth/authApi';
import { permissionCatalog, type Permission } from '../features/auth/permissions';
import type { OperationsStatus } from '../features/settings/settingsApi';

/** The API base URL used by every test that renders the app (requests are answered by MSW). */
export const testApiBase = 'https://api.dentallab.test';

export const api = (path: string) => `${testApiBase}${path}`;

type UserOverrides = Omit<Partial<CurrentUser>, 'permissions'> & { permissions?: readonly Permission[] };

export function testUser(overrides: UserOverrides = {}): CurrentUser {
  return {
    id: 'user-1',
    userName: 'ana',
    fullName: 'Ana Hoxha',
    mustChangePassword: false,
    role: { id: 'role-1', name: 'Teknik' },
    ...overrides,
    permissions: [...(overrides.permissions ?? [])],
  };
}

export const administrator = (overrides: UserOverrides = {}) =>
  testUser({ id: 'admin-1', userName: 'admin', fullName: 'Arben Admin', role: { id: 'role-admin', name: 'Administrator' }, permissions: permissionCatalog, ...overrides });

/** A ProblemDetails response like the backend's (code and correlation id). */
export function problem(status: number, code: string, extra: Record<string, unknown> = {}) {
  return HttpResponse.json(
    { status, title: 'Error', code, correlationId: `corr-${code}`, ...extra },
    { status, headers: { 'Content-Type': 'application/problem+json' } },
  );
}

/** `GET /api/auth/me`: the given user, or 401 when null. Each call can return the next value. */
export function meHandler(...users: (CurrentUser | null)[]) {
  let call = 0;
  const handler = http.get(api('/api/auth/me'), () => {
    const user = users[Math.min(call, users.length - 1)] ?? null;
    call += 1;
    return user === null ? problem(401, 'unauthorized') : HttpResponse.json(user);
  });
  return Object.assign(handler, { calls: () => call });
}

/**
 * `GET /api/settings/operations-status` (T34): by default not monitored, so the administrators' alert
 * stays hidden in tests that don't look at it.
 */
export function operationsStatusHandler(status: OperationsStatus = { monitored: false, overall: 'ok', tasks: [] }) {
  return http.get(api('/api/settings/operations-status'), () => HttpResponse.json(status));
}

/** `GET /api/antiforgery/token`: a new token per call ("token-1", "token-2", ...). */
export function antiforgeryHandler() {
  let issued = 0;
  const handler = http.get(api('/api/antiforgery/token'), () => {
    issued += 1;
    return HttpResponse.json({ token: `token-${issued}` });
  });
  return Object.assign(handler, { issued: () => issued });
}
