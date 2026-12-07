import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useApiClient } from '../../shared/api/ApiClientProvider';
import { currentUserKey } from '../auth/authApi';

/**
 * Contracts of the T07 user and role administration API, written by hand like the rest of the
 * client (T08 decision: no OpenAPI client generation for now). The backend validates everything.
 */
export interface RoleReference {
  readonly id: string;
  readonly name: string;
}

export interface UserSummary {
  readonly id: string;
  readonly userName: string;
  readonly fullName: string;
  readonly email: string | null;
  readonly role: RoleReference;
  readonly isActive: boolean;
  readonly canLogin: boolean;
  readonly mustChangePassword: boolean;
}

export interface UserDetails extends UserSummary {
  readonly version: number;
}

export interface PagedResult<T> {
  readonly items: readonly T[];
  readonly page: number;
  readonly pageSize: number;
  readonly totalCount: number;
}

export interface UserListParams {
  readonly page: number;
  readonly pageSize: number;
  readonly search: string;
  readonly isActive: boolean | undefined;
}

export interface CreateUserRequest {
  readonly userName: string;
  readonly fullName: string;
  readonly email: string | null;
  readonly roleId: string;
  readonly canLogin: boolean;
  readonly password: string | null;
}

export interface UpdateUserRequest {
  readonly fullName: string;
  readonly email: string | null;
  readonly roleId: string;
  readonly isActive: boolean;
  readonly canLogin: boolean;
  readonly version: number;
}

export interface RoleSummary {
  readonly id: string;
  readonly name: string;
  readonly description: string | null;
  readonly permissionCount: number;
  readonly userCount: number;
}

export interface RoleDetails {
  readonly id: string;
  readonly name: string;
  readonly description: string | null;
  readonly permissions: readonly string[];
  readonly userCount: number;
  readonly version: number;
}

export interface SaveRoleRequest {
  readonly name: string;
  readonly description: string | null;
  readonly permissions: readonly string[];
}

export interface CatalogPermission {
  readonly code: string;
  readonly group: string;
}

const usersKey = ['identity', 'users'] as const;
const rolesKey = ['identity', 'roles'] as const;

export function userListPath(params: UserListParams): string {
  const query = new URLSearchParams({ page: String(params.page), pageSize: String(params.pageSize) });
  if (params.search.trim().length > 0) {
    query.set('search', params.search.trim());
  }

  if (params.isActive !== undefined) {
    query.set('isActive', String(params.isActive));
  }

  return `/api/users?${query.toString()}`;
}

export function useUsersQuery(params: UserListParams) {
  const api = useApiClient();
  return useQuery({
    queryKey: [...usersKey, 'list', params],
    queryFn: ({ signal }) => api.get<PagedResult<UserSummary>>(userListPath(params), { signal }),
    placeholderData: keepPreviousData,
  });
}

export function useUserQuery(id: string | undefined) {
  const api = useApiClient();
  return useQuery({
    queryKey: [...usersKey, 'detail', id],
    queryFn: ({ signal }) => api.get<UserDetails>(`/api/users/${encodeURIComponent(id ?? '')}`, { signal }),
    enabled: id !== undefined,
    // Always edit the latest version (optimistic concurrency).
    staleTime: 0,
    gcTime: 0,
  });
}

export function useCreateUserMutation() {
  const api = useApiClient();
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (request: CreateUserRequest) => api.post<UserDetails>('/api/users', request),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: [...usersKey, 'list'] }),
  });
}

export function useUpdateUserMutation() {
  const api = useApiClient();
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ id, request }: { id: string; request: UpdateUserRequest }) =>
      api.put<UserDetails>(`/api/users/${encodeURIComponent(id)}`, request),
    // The edited user may be the signed-in one (name, role): refresh `me` as well.
    onSuccess: () =>
      Promise.all([
        queryClient.invalidateQueries({ queryKey: usersKey }),
        queryClient.invalidateQueries({ queryKey: rolesKey }),
        queryClient.invalidateQueries({ queryKey: currentUserKey }),
      ]),
  });
}

export function useResetPasswordMutation() {
  const api = useApiClient();
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ id, newPassword }: { id: string; newPassword: string }) =>
      api.post<undefined>(`/api/users/${encodeURIComponent(id)}/reset-password`, { newPassword }),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: usersKey }),
  });
}

/** Allowed with Roles.Manage or Users.Manage (role assignment needs the list). */
export function useRolesQuery(enabled = true) {
  const api = useApiClient();
  return useQuery({
    queryKey: [...rolesKey, 'list'],
    queryFn: ({ signal }) => api.get<RoleSummary[]>('/api/roles', { signal }),
    enabled,
  });
}

export function useRoleQuery(id: string | undefined) {
  const api = useApiClient();
  return useQuery({
    queryKey: [...rolesKey, 'detail', id],
    queryFn: ({ signal }) => api.get<RoleDetails>(`/api/roles/${encodeURIComponent(id ?? '')}`, { signal }),
    enabled: id !== undefined,
    staleTime: 0,
    gcTime: 0,
  });
}

export function usePermissionCatalogQuery() {
  const api = useApiClient();
  return useQuery({
    queryKey: ['identity', 'permissions'],
    queryFn: ({ signal }) => api.get<CatalogPermission[]>('/api/permissions', { signal }),
    staleTime: Infinity,
  });
}

export function useSaveRoleMutation() {
  const api = useApiClient();
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ id, request, version }: { id: string | undefined; request: SaveRoleRequest; version: number | undefined }) =>
      id === undefined
        ? api.post<RoleDetails>('/api/roles', request)
        : api.put<RoleDetails>(`/api/roles/${encodeURIComponent(id)}`, { ...request, version }),
    // The signed-in user's own role may have changed: permissions apply on the next request.
    onSuccess: () =>
      Promise.all([queryClient.invalidateQueries({ queryKey: rolesKey }), queryClient.invalidateQueries({ queryKey: currentUserKey })]),
  });
}

export function useDeleteRoleMutation() {
  const api = useApiClient();
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (id: string) => api.delete<undefined>(`/api/roles/${encodeURIComponent(id)}`),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: rolesKey }),
  });
}
