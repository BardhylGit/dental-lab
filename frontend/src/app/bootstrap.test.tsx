import { screen, waitFor } from '@testing-library/react';
import { createRoot, type Root } from 'react-dom/client';
import { act } from 'react';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { http, HttpResponse } from 'msw';
import { testUser } from '../test/api';
import { server } from '../test/server';
import { startApp } from './bootstrap';

let container: HTMLElement;
let root: Root;

beforeEach(() => {
  container = document.createElement('div');
  document.body.appendChild(container);
  root = createRoot(container);
});

afterEach(() => {
  act(() => root.unmount());
  container.remove();
});

const configResponse = (body: BodyInit | null, init?: ResponseInit) => () => Promise.resolve(new Response(body, init));

describe('startApp', () => {
  it('shows the application once the runtime configuration is valid', async () => {
    server.use(http.get('https://localhost:7230/api/auth/me', () => HttpResponse.json(testUser())));
    await act(() => startApp(root, configResponse(JSON.stringify({ apiBaseUrl: 'https://localhost:7230' }), { headers: { 'Content-Type': 'application/json' } })));

    expect(await screen.findByRole('heading', { name: 'Mirë se vini në DentalLab' })).toBeInTheDocument();
  });

  it.each([
    ['missing config.json', configResponse('', { status: 404 }), 'Skedari config.json nuk u gjet në server.'],
    ['an unreadable config.json', configResponse('<html></html>', { status: 200 }), 'Skedari config.json nuk mund të lexohet.'],
    ['an invalid apiBaseUrl', configResponse(JSON.stringify({ apiBaseUrl: 'ftp://nope' })), 'Adresa e shërbimit (apiBaseUrl) në config.json nuk është e vlefshme.'],
    ['a failing request', () => Promise.reject(new TypeError('offline')), 'Skedari config.json nuk mund të lexohet.'],
  ])('shows a clear Albanian error screen for %s', async (_name, fetchImpl, reason) => {
    await act(() => startApp(root, fetchImpl));

    await waitFor(() => expect(screen.getByText('Aplikacioni nuk mund të niset')).toBeInTheDocument());
    expect(screen.getByText(/Konfigurimi i aplikacionit \(config\.json\) mungon/)).toBeInTheDocument();
    expect(screen.getByText(reason)).toBeInTheDocument();
    expect(screen.queryByRole('navigation')).not.toBeInTheDocument();
  });
});
