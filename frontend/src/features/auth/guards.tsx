import type { ReactNode } from 'react';
import { Navigate, Outlet, useLocation } from 'react-router';
import { ErrorState, LoadingState } from '../../shared/ui/States';
import { useCurrentUserQuery } from './authApi';
import { useCan } from './AuthProvider';
import { AccessDeniedPage } from './AccessDeniedPage';
import type { Permission } from './permissions';

export const loginPath = '/login';
export const changePasswordPath = '/change-password';

/** Where the login page returns to (only paths inside the app; never back to the login page). */
export interface LoginLocationState {
  readonly from?: string;
}

/**
 * Protected area: waits for `me`, sends signed-out users to the login page (remembering where they
 * were) and users with a pending password change to the change-password page. A failure to reach
 * the API is shown as an error with retry, never treated as signed out.
 */
export function RequireAuth() {
  const location = useLocation();
  const { data: user, error, isPending, refetch } = useCurrentUserQuery();

  if (user === undefined) {
    if (isPending) {
      return <LoadingState />;
    }

    return <ErrorState error={error} onRetry={() => void refetch()} />;
  }

  if (user === null) {
    const state: LoginLocationState = { from: location.pathname + location.search };
    return <Navigate to={loginPath} replace state={state} />;
  }

  if (user.mustChangePassword && location.pathname !== changePasswordPath) {
    return <Navigate to={changePasswordPath} replace />;
  }

  return <Outlet />;
}

/** The login page is for signed-out users only; a signed-in user goes on to the app. */
export function PublicOnly({ children }: { children: ReactNode }) {
  const location = useLocation();
  const { data: user, isPending } = useCurrentUserQuery();

  if (user === undefined && isPending) {
    return <LoadingState />;
  }

  if (user !== null && user !== undefined) {
    return <Navigate to={safeReturnPath((location.state as LoginLocationState | null)?.from)} replace />;
  }

  return children;
}

/** Shows the page only with one of the permissions; otherwise the access-denied page. */
export function RequirePermission({ anyOf, children }: { anyOf: Permission | readonly Permission[]; children: ReactNode }) {
  const can = useCan();
  return can(anyOf) ? children : <AccessDeniedPage />;
}

export function safeReturnPath(from: string | undefined): string {
  if (from === undefined || !from.startsWith('/') || from.startsWith('//') || from.startsWith(loginPath) || from.startsWith(changePasswordPath)) {
    return '/';
  }

  return from;
}
