import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { z } from 'zod';
import { useApiClient } from '../../shared/api/ApiClientProvider';
import { ApiError } from '../../shared/api/apiError';

/** The query key of the signed-in user. Every other query is user data and is dropped when the session ends. */
export const currentUserKey = ['auth', 'me'] as const;

/** `GET /api/auth/me` and the login response (T07 contract). */
const currentUserSchema = z.object({
  id: z.string().min(1),
  userName: z.string(),
  fullName: z.string(),
  mustChangePassword: z.boolean(),
  role: z.object({ id: z.string().min(1), name: z.string() }),
  permissions: z.array(z.string()),
});

export type CurrentUser = z.infer<typeof currentUserSchema>;

export interface LoginRequest {
  readonly userName: string;
  readonly password: string;
}

export interface ChangePasswordRequest {
  readonly currentPassword: string;
  readonly newPassword: string;
}

export function parseCurrentUser(value: unknown): CurrentUser {
  const parsed = currentUserSchema.safeParse(value);
  if (!parsed.success) {
    throw new ApiError({ kind: 'invalid-response', code: 'invalid_response' });
  }

  return parsed.data;
}

export function isCurrentUserKey(key: readonly unknown[]): boolean {
  return key.length === currentUserKey.length && key.every((part, index) => part === currentUserKey[index]);
}

/**
 * The signed-in user, or null when there is no valid session (401). Network and server failures
 * stay errors: they never count as "signed out".
 */
export function useCurrentUserQuery() {
  const api = useApiClient();
  return useQuery({
    queryKey: currentUserKey,
    queryFn: async ({ signal }): Promise<CurrentUser | null> => {
      try {
        return parseCurrentUser(await api.get<unknown>('/api/auth/me', { signal }));
      } catch (error) {
        if (error instanceof ApiError && error.status === 401) {
          return null;
        }

        throw error;
      }
    },
    staleTime: 30_000,
    gcTime: Infinity,
    // Permissions can change while the app is open (T07: they apply on the next request).
    refetchOnWindowFocus: true,
  });
}

export function useLoginMutation() {
  const api = useApiClient();
  return useMutation({
    mutationFn: async (request: LoginRequest) => parseCurrentUser(await api.post<unknown>('/api/auth/login', request)),
  });
}

export function useLogoutMutation() {
  const api = useApiClient();
  return useMutation({ mutationFn: () => api.post<undefined>('/api/auth/logout') });
}

export function useChangePasswordMutation() {
  const api = useApiClient();
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (request: ChangePasswordRequest) => api.post<undefined>('/api/auth/change-password', request),
    onSuccess: async () => {
      // The backend refreshes the session cookie: start over with a fresh antiforgery token.
      api.resetAntiforgeryToken();
      await queryClient.invalidateQueries({ queryKey: currentUserKey });
    },
  });
}
