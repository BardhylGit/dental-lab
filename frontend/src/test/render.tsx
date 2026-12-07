import { render } from '@testing-library/react';
import type { ReactElement } from 'react';
import { createMemoryRouter, type RouteObject } from 'react-router';
import { RouterProvider } from 'react-router/dom';
import { AppProviders, DesignProvider } from '../app/AppProviders';
import { createQueryClient } from '../app/queryClient';
import { appRoutes } from '../app/routes';
import type { CurrentUser } from '../features/auth/authApi';
import { createApiClient } from '../shared/api/apiClient';
import { testApiBase, antiforgeryHandler, meHandler } from './api';
import { server } from './server';

/**
 * Renders routes in a memory router inside the real providers. The API client talks to the test
 * base URL, where only MSW answers (unhandled requests fail). With `user`, `GET /api/auth/me`
 * returns that user (null: 401) and the antiforgery endpoint is available.
 */
export function renderRoutes(initialPath: string, options: { routes?: RouteObject[]; user?: CurrentUser | null } = {}) {
  const me = meHandler(options.user === undefined ? null : options.user);
  const antiforgery = antiforgeryHandler();
  if (options.user !== undefined) {
    server.use(me, antiforgery);
  }

  const router = createMemoryRouter(options.routes ?? appRoutes, { initialEntries: [initialPath] });
  const apiClient = createApiClient({ apiBaseUrl: testApiBase });
  const queryClient = createQueryClient();
  const view = render(
    <AppProviders apiClient={apiClient} queryClient={queryClient}>
      <RouterProvider router={router} />
    </AppProviders>,
  );
  return { router, queryClient, apiClient, me, antiforgery, ...view };
}

/** Renders a component with the design system (Ant Design theme and Albanian locale) only. */
export function renderWithDesign(element: ReactElement) {
  return render(<DesignProvider>{element}</DesignProvider>);
}
