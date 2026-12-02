import { screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { renderWithDesign } from '../../test/render';
import { ApiError } from '../api/apiError';
import { EmptyState, ErrorState, LoadingState } from './States';

const http = (status: number, code: string, correlationId?: string) =>
  new ApiError({ kind: 'http', status, code, correlationId });

describe('LoadingState', () => {
  it('announces loading in Albanian', () => {
    renderWithDesign(<LoadingState />);

    expect(screen.getByRole('status')).toBeInTheDocument();
    expect(screen.getByText('Duke u ngarkuar…')).toBeInTheDocument();
  });
});

describe('EmptyState', () => {
  it('shows the default and a custom description', () => {
    const { rerender } = renderWithDesign(<EmptyState />);
    expect(screen.getByText("Nuk ka të dhëna për t'u shfaqur.")).toBeInTheDocument();

    rerender(<EmptyState description="Nuk ka porosi." />);
    expect(screen.getByText('Nuk ka porosi.')).toBeInTheDocument();
  });
});

describe('ErrorState', () => {
  it.each([
    [http(400, 'validation_failed'), 'Disa të dhëna nuk janë të vlefshme. Kontrolloni fushat dhe provoni përsëri.'],
    [http(401, 'unauthorized'), 'Duhet të identifikoheni për të vazhduar.'],
    [http(403, 'forbidden'), 'Nuk keni leje për këtë veprim.'],
    [http(404, 'not_found'), 'Ajo që kërkuat nuk u gjet.'],
    [http(409, 'concurrency_conflict'), 'Të dhënat janë ndryshuar ndërkohë. Rifreskoni faqen dhe provoni përsëri.'],
    [http(500, 'internal_error'), 'Ndodhi një gabim në server. Provoni përsëri pas pak.'],
    [http(503, 'service_unavailable'), 'Shërbimi nuk është i disponueshëm për momentin. Provoni përsëri pas pak.'],
    [http(500, 'some_new_code'), 'Ndodhi një gabim në server. Provoni përsëri pas pak.'],
    [http(418, 'some_new_code'), 'Ndodhi një gabim i papritur. Provoni përsëri.'],
    [ApiError.network(new TypeError('down')), 'Shërbimi nuk mund të kontaktohet. Kontrolloni lidhjen me rrjetin e laboratorit dhe provoni përsëri.'],
    [new Error('internal detail'), 'Ndodhi një gabim i papritur. Provoni përsëri.'],
    ['not even an error', 'Ndodhi një gabim i papritur. Provoni përsëri.'],
  ])('describes %s in Albanian', (error, message) => {
    renderWithDesign(<ErrorState error={error} />);

    expect(screen.getByText(message)).toBeInTheDocument();
    expect(screen.queryByText(/internal detail/)).not.toBeInTheDocument();
  });

  it('shows the correlation id for support when there is one, and none otherwise', () => {
    const { rerender } = renderWithDesign(<ErrorState error={http(500, 'internal_error', 'corr-123')} />);
    expect(screen.getByText('Kodi i referencës: corr-123')).toBeInTheDocument();

    rerender(<ErrorState error={http(500, 'internal_error')} />);
    expect(screen.queryByText(/Kodi i referencës/)).not.toBeInTheDocument();
  });

  it('offers a retry button only when a handler is given', async () => {
    const onRetry = vi.fn();
    const { rerender } = renderWithDesign(<ErrorState error={new Error('x')} onRetry={onRetry} />);

    await userEvent.click(screen.getByRole('button', { name: 'Provo përsëri' }));
    expect(onRetry).toHaveBeenCalledOnce();

    rerender(<ErrorState error={new Error('x')} />);
    expect(screen.queryByRole('button', { name: 'Provo përsëri' })).not.toBeInTheDocument();
  });
});
