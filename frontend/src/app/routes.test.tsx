import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '../shared/api/apiError';
import { RouteErrorBoundary } from '../shared/ui/RouteErrorBoundary';
import { renderRoutes } from '../test/render';
import { AppLayout } from './AppLayout';

describe('navigation', () => {
  it('shows the home page inside the layout', () => {
    renderRoutes('/');

    expect(screen.getByRole('heading', { name: 'Mirë se vini në DentalLab' })).toBeInTheDocument();
    expect(screen.getByRole('main')).toBeInTheDocument();
  });

  it('has only the functional Home entry in the menu, as a real link', () => {
    renderRoutes('/');

    const menu = within(screen.getByRole('navigation', { name: 'Navigimi kryesor' }));
    const items = menu.getAllByRole('menuitem');
    expect(items).toHaveLength(1);
    expect(menu.getByRole('link', { name: 'Kreu' })).toHaveAttribute('href', '/');
    expect(screen.queryByText(/së shpejti/i)).not.toBeInTheDocument();
  });

  it('shows the not-found page for unknown routes and navigates back home', async () => {
    const { router } = renderRoutes('/orders/does-not-exist');

    expect(screen.getByText('Faqja nuk u gjet')).toBeInTheDocument();
    expect(screen.getByRole('navigation', { name: 'Navigimi kryesor' })).toBeInTheDocument(); // layout stays

    await userEvent.click(screen.getByRole('link', { name: 'Kthehu te Kreu' }));

    expect(router.state.location.pathname).toBe('/');
    expect(screen.getByRole('heading', { name: 'Mirë se vini në DentalLab' })).toBeInTheDocument();
  });

  it('collapses and expands the menu from the header button', async () => {
    renderRoutes('/');
    const toggle = screen.getByRole('button', { name: 'Shfaq ose fshih menunë' });

    expect(toggle).toHaveAttribute('aria-expanded', 'true');
    await userEvent.click(toggle);
    expect(toggle).toHaveAttribute('aria-expanded', 'false');
    await userEvent.click(toggle);
    expect(toggle).toHaveAttribute('aria-expanded', 'true');
  });
});

describe('route errors', () => {
  function ThrowingPage(): never {
    throw new ApiError({ kind: 'http', status: 409, code: 'concurrency_conflict', correlationId: 'corr-route' });
  }

  it('renders an error inside the layout, with a message chosen by code and the reference id', () => {
    vi.spyOn(console, 'error').mockImplementation(() => undefined); // React logs caught render errors
    renderRoutes('/', [
      {
        path: '/',
        element: <AppLayout />,
        children: [{ errorElement: <RouteErrorBoundary />, children: [{ index: true, element: <ThrowingPage /> }] }],
      },
    ]);

    expect(screen.getByText('Diçka shkoi keq')).toBeInTheDocument();
    expect(screen.getByText('Të dhënat janë ndryshuar ndërkohë. Rifreskoni faqen dhe provoni përsëri.')).toBeInTheDocument();
    expect(screen.getByText('Kodi i referencës: corr-route')).toBeInTheDocument();
    expect(screen.getByRole('navigation', { name: 'Navigimi kryesor' })).toBeInTheDocument();
  });

  it('shows a generic message, never the exception text, for unexpected errors', () => {
    vi.spyOn(console, 'error').mockImplementation(() => undefined);
    function Boom(): never {
      throw new Error('secret internal detail');
    }
    renderRoutes('/', [{ path: '/', errorElement: <RouteErrorBoundary />, element: <Boom /> }]);

    expect(screen.getByText('Ndodhi një gabim i papritur. Provoni përsëri.')).toBeInTheDocument();
    expect(screen.queryByText(/secret internal detail/)).not.toBeInTheDocument();
  });
});
