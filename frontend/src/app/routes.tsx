import type { RouteObject } from 'react-router';
import { HomePage } from '../features/home/HomePage';
import { RouteErrorBoundary } from '../shared/ui/RouteErrorBoundary';
import { NotFoundPage } from '../shared/ui/States';
import { AppLayout } from './AppLayout';

/**
 * Application routes. Page errors render inside the layout (the inner errorElement); a failure of
 * the layout itself falls back to the outer one.
 */
export const appRoutes: RouteObject[] = [
  {
    path: '/',
    element: <AppLayout />,
    errorElement: <RouteErrorBoundary />,
    children: [
      {
        errorElement: <RouteErrorBoundary />,
        children: [
          { index: true, element: <HomePage /> },
          { path: '*', element: <NotFoundPage /> },
        ],
      },
    ],
  },
];
