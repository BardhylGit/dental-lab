import { render } from '@testing-library/react';
import type { ReactElement } from 'react';
import { createMemoryRouter, type RouteObject } from 'react-router';
import { RouterProvider } from 'react-router/dom';
import { AppProviders, DesignProvider } from '../app/AppProviders';
import { createQueryClient } from '../app/queryClient';
import { appRoutes } from '../app/routes';
import { createApiClient } from '../shared/api/apiClient';

/** Renders routes in a memory router inside the real providers; the API is never contacted. */
export function renderRoutes(initialPath: string, routes: RouteObject[] = appRoutes) {
  const router = createMemoryRouter(routes, { initialEntries: [initialPath] });
  const apiClient = createApiClient({ apiBaseUrl: 'https://api.dentallab.test' }, () =>
    Promise.reject(new Error('The API must not be called in this test.')),
  );
  const view = render(
    <AppProviders apiClient={apiClient} queryClient={createQueryClient()}>
      <RouterProvider router={router} />
    </AppProviders>,
  );
  return { router, ...view };
}

/** Renders a component with the design system (Ant Design theme and Albanian locale) only. */
export function renderWithDesign(element: ReactElement) {
  return render(<DesignProvider>{element}</DesignProvider>);
}
