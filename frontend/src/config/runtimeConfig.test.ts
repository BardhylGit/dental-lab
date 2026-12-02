// @vitest-environment node
import { describe, expect, it } from 'vitest';
import { loadRuntimeConfig, normalizeApiBaseUrl, parseRuntimeConfig, RuntimeConfigError } from './runtimeConfig';

const development = { requireHttps: false };
const production = { requireHttps: true };

function fetchReturning(response: Response | Error): typeof fetch {
  return () => (response instanceof Error ? Promise.reject(response) : Promise.resolve(response));
}

function reasonOf(action: () => unknown): string | undefined {
  try {
    action();
  } catch (error) {
    return error instanceof RuntimeConfigError ? error.reason : 'unexpected';
  }
  return undefined;
}

describe('normalizeApiBaseUrl', () => {
  it.each([
    ['https://api.dentallab.lan', 'https://api.dentallab.lan'],
    ['https://api.dentallab.lan/', 'https://api.dentallab.lan'],
    ['  HTTPS://API.DentalLab.lan:443/  ', 'https://api.dentallab.lan'],
    ['https://api.dentallab.lan:8443/backend//', 'https://api.dentallab.lan:8443/backend'],
  ])('normalizes %s to %s', (value, expected) => {
    expect(normalizeApiBaseUrl(value, production)).toBe(expected);
  });

  it('allows http outside production', () => {
    expect(normalizeApiBaseUrl('http://localhost:5230', development)).toBe('http://localhost:5230');
  });

  it.each([
    ['http://api.dentallab.lan', production],
    ['ftp://api.dentallab.lan', development],
    ['javascript:alert(1)', development],
    ['api.dentallab.lan', development],
    ['/api', development],
    ['https://user:secret@api.dentallab.lan', development],
    ['https://api.dentallab.lan/?x=1', development],
    ['https://api.dentallab.lan/?', development],
    ['https://api.dentallab.lan/#top', development],
  ])('rejects %s', (value, options) => {
    expect(reasonOf(() => normalizeApiBaseUrl(value, options))).toBe('invalid');
  });
});

describe('parseRuntimeConfig', () => {
  it.each([{}, { apiBaseUrl: '' }, { apiBaseUrl: 42 }, null, 'https://api.dentallab.lan'])('rejects %j', (raw) => {
    expect(reasonOf(() => parseRuntimeConfig(raw, development))).toBe('invalid');
  });
});

describe('loadRuntimeConfig', () => {
  it('loads and normalizes the configuration without caching', async () => {
    let requested: { url: unknown; init: RequestInit | undefined } | undefined;
    const fetchImpl: typeof fetch = (url, init) => {
      requested = { url, init };
      return Promise.resolve(Response.json({ apiBaseUrl: 'https://api.dentallab.lan/' }));
    };

    const config = await loadRuntimeConfig(fetchImpl, production);

    expect(config).toEqual({ apiBaseUrl: 'https://api.dentallab.lan' });
    expect(requested?.url).toBe('/config.json');
    expect(requested?.init?.cache).toBe('no-store');
  });

  it.each([
    ['missing', new Response('', { status: 404 })],
    ['unreadable', new Response('', { status: 500 })],
    ['unreadable', new Response('<!doctype html><html></html>', { status: 200, headers: { 'Content-Type': 'text/html' } })],
    ['unreadable', new TypeError('network down')],
    ['invalid', Response.json({ apiBaseUrl: 'http://api.dentallab.lan' })],
  ])('fails with reason %s', async (reason, outcome) => {
    await expect(loadRuntimeConfig(fetchReturning(outcome), production)).rejects.toMatchObject({ reason });
  });
});
