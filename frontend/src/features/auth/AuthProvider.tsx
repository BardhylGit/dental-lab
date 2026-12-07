import { useQueryClient, type Query } from '@tanstack/react-query';
import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { useApiClient } from '../../shared/api/ApiClientProvider';
import { ApiError } from '../../shared/api/apiError';
import { currentUserKey, isCurrentUserKey, useCurrentUserQuery, type CurrentUser } from './authApi';
import { hasAnyPermission, type Permission } from './permissions';

/** Why the user is on the login page: shown there once. */
export type SessionNotice = 'expired' | 'loggedOut';

interface AuthContextValue {
  /** undefined while the first `me` request is pending; null when signed out. */
  readonly user: CurrentUser | null | undefined;
  readonly permissions: ReadonlySet<string>;
  readonly notice: SessionNotice | undefined;
  /** After a successful login: drops everything from before and installs the new user. */
  readonly signedIn: (user: CurrentUser) => void;
  /** Ends the local session (after logout, or when the API says the session is gone). */
  readonly signedOut: (notice: SessionNotice) => void;
}

const AuthContext = createContext<AuthContextValue | undefined>(undefined);

const isUserData = (query: Query) => !isCurrentUserKey(query.queryKey);

/**
 * Session state for the whole app. The backend is the authority: the user, role and permissions
 * come from `GET /api/auth/me` (TanStack Query, memory only; nothing is stored in the browser).
 *
 * It watches every query and mutation:
 * - 401 `unauthorized` (expired or revoked session): the session ends once, even when several
 *   requests fail together. In-flight requests are cancelled and all user data is removed, so a late
 *   response can't bring back the old session or show the previous user's data.
 * - 403 (`forbidden` or `password_change_required`): `me` is refreshed, so menus and routes follow
 *   permission changes and the mandatory password change.
 * - 400 `antiforgery_validation_failed`: the token is dropped and fetched again next time.
 * Failed requests are never replayed. Network errors don't change the session.
 */
export function AuthProvider({ children }: { children: ReactNode }) {
  const api = useApiClient();
  const queryClient = useQueryClient();
  const { data: user } = useCurrentUserQuery();
  const [notice, setNotice] = useState<SessionNotice | undefined>(undefined);
  const userIdRef = useRef<string | null>(null);

  const dropUserData = useCallback(() => {
    api.resetAntiforgeryToken();
    void queryClient.cancelQueries({ predicate: isUserData });
    queryClient.removeQueries({ predicate: isUserData });
  }, [api, queryClient]);

  // Every change of identity (signed out, or another user) clears the previous user's data.
  const observeUser = useCallback(
    (next: CurrentUser | null) => {
      const previous = userIdRef.current;
      userIdRef.current = next?.id ?? null;
      if (previous !== null && previous !== next?.id) {
        dropUserData();
        if (next === null) {
          setNotice((current) => current ?? 'expired');
        }
      }
    },
    [dropUserData],
  );

  const signedOut = useCallback(
    (reason: SessionNotice) => {
      setNotice(reason);
      void queryClient.cancelQueries({ queryKey: currentUserKey });
      queryClient.setQueryData<CurrentUser | null>(currentUserKey, null);
      observeUser(null);
    },
    [observeUser, queryClient],
  );

  const signedIn = useCallback(
    (next: CurrentUser) => {
      dropUserData();
      void queryClient.cancelQueries({ queryKey: currentUserKey });
      userIdRef.current = next.id;
      setNotice(undefined);
      queryClient.setQueryData<CurrentUser | null>(currentUserKey, next);
    },
    [dropUserData, queryClient],
  );

  useEffect(() => {
    const handleError = (error: unknown) => {
      if (!(error instanceof ApiError) || error.kind !== 'http') {
        return;
      }

      if (error.status === 401 && error.code === 'unauthorized') {
        if (userIdRef.current !== null) {
          signedOut('expired');
        }
      } else if (error.status === 403) {
        void queryClient.invalidateQueries({ queryKey: currentUserKey }, { cancelRefetch: false });
      } else if (error.code === 'antiforgery_validation_failed') {
        api.resetAntiforgeryToken();
      }
    };

    const unsubscribeQueries = queryClient.getQueryCache().subscribe((event) => {
      if (event.type !== 'updated') {
        return;
      }

      if (event.action.type === 'error') {
        handleError(event.action.error);
      } else if (event.action.type === 'success' && isCurrentUserKey(event.query.queryKey as readonly unknown[])) {
        observeUser((event.action.data as CurrentUser | null | undefined) ?? null);
      }
    });
    const unsubscribeMutations = queryClient.getMutationCache().subscribe((event) => {
      if (event.type === 'updated' && event.action.type === 'error') {
        handleError(event.action.error);
      }
    });

    return () => {
      unsubscribeQueries();
      unsubscribeMutations();
    };
  }, [api, observeUser, queryClient, signedOut]);

  const value = useMemo<AuthContextValue>(
    () => ({
      user,
      permissions: new Set(user?.permissions ?? []),
      notice,
      signedIn,
      signedOut,
    }),
    [notice, signedIn, signedOut, user],
  );

  return <AuthContext value={value}>{children}</AuthContext>;
}

export function useAuth(): AuthContextValue {
  const context = useContext(AuthContext);
  if (context === undefined) {
    throw new Error('useAuth must be used inside AuthProvider.');
  }

  return context;
}

/**
 * Checks the signed-in user's permissions (any one of the given ones). For showing and hiding UI
 * only: the API still authorizes every request.
 */
export function useCan(): (required: Permission | readonly Permission[]) => boolean {
  const { permissions } = useAuth();
  return useCallback((required) => hasAnyPermission(permissions, required), [permissions]);
}
