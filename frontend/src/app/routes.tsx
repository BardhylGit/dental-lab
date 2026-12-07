import type { RouteObject } from 'react-router';
import { ChangePasswordPage } from '../features/auth/ChangePasswordPage';
import { PublicOnly, RequireAuth, RequirePermission } from '../features/auth/guards';
import { LoginPage } from '../features/auth/LoginPage';
import { HomePage } from '../features/home/HomePage';
import { RoleEditorPage } from '../features/identity/RoleEditorPage';
import { RolesPage } from '../features/identity/RolesPage';
import { UsersPage } from '../features/identity/UsersPage';
import { RouteErrorBoundary } from '../shared/ui/RouteErrorBoundary';
import { NotFoundPage } from '../shared/ui/States';
import { AppLayout } from './AppLayout';

/**
 * Application routes.
 * - `/login` is public (a signed-in user is sent on); everything else requires a session.
 * - With a pending password change, every protected route leads to `/change-password`.
 * - Pages that need a permission show the access-denied page without it (the API also refuses).
 * Page errors render inside the layout (the inner errorElement); a failure of the layout itself
 * falls back to the outer one.
 */
export const appRoutes: RouteObject[] = [
  {
    path: '/login',
    errorElement: <RouteErrorBoundary />,
    element: (
      <PublicOnly>
        <LoginPage />
      </PublicOnly>
    ),
  },
  {
    element: <RequireAuth />,
    errorElement: <RouteErrorBoundary />,
    children: [
      { path: '/change-password', element: <ChangePasswordPage /> },
      {
        path: '/',
        element: <AppLayout />,
        children: [
          {
            errorElement: <RouteErrorBoundary />,
            children: [
              { index: true, element: <HomePage /> },
              {
                path: 'users',
                element: (
                  <RequirePermission anyOf="Users.Manage">
                    <UsersPage />
                  </RequirePermission>
                ),
              },
              {
                path: 'roles',
                element: (
                  <RequirePermission anyOf="Roles.Manage">
                    <RolesPage />
                  </RequirePermission>
                ),
              },
              {
                path: 'roles/new',
                element: (
                  <RequirePermission anyOf="Roles.Manage">
                    <RoleEditorPage />
                  </RequirePermission>
                ),
              },
              {
                path: 'roles/:roleId',
                element: (
                  <RequirePermission anyOf="Roles.Manage">
                    <RoleEditorPage />
                  </RequirePermission>
                ),
              },
              { path: '*', element: <NotFoundPage /> },
            ],
          },
        ],
      },
    ],
  },
];
