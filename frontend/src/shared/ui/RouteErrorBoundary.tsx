import { isRouteErrorResponse, useRouteError } from 'react-router';
import { ErrorState, NotFoundPage } from './States';

/** Route-level error element: 404 responses show the not-found page, anything else ErrorState. */
export function RouteErrorBoundary() {
  const error = useRouteError();
  if (isRouteErrorResponse(error) && error.status === 404) {
    return <NotFoundPage />;
  }

  return <ErrorState error={error} />;
}
