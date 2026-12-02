import { z } from 'zod';

/**
 * Runtime configuration, read from /config.json before the app renders (ADR 0001, D028).
 * One build serves any hostname; the file holds no secrets.
 */
export interface RuntimeConfig {
  /** Normalized API base: scheme + host [+ port] [+ path], without a trailing slash. */
  readonly apiBaseUrl: string;
}

export type RuntimeConfigFailure = 'missing' | 'unreadable' | 'invalid';

export class RuntimeConfigError extends Error {
  constructor(
    readonly reason: RuntimeConfigFailure,
    message: string,
  ) {
    super(message);
    this.name = 'RuntimeConfigError';
  }
}

export interface RuntimeConfigOptions {
  /** Production builds only accept an HTTPS API (ADR 0001: HTTPS on both sites). */
  readonly requireHttps: boolean;
}

const configSchema = z.object({ apiBaseUrl: z.string().min(1) });

export function parseRuntimeConfig(raw: unknown, options: RuntimeConfigOptions): RuntimeConfig {
  const parsed = configSchema.safeParse(raw);
  if (!parsed.success) {
    throw new RuntimeConfigError('invalid', 'config.json must contain a non-empty "apiBaseUrl" string.');
  }

  return { apiBaseUrl: normalizeApiBaseUrl(parsed.data.apiBaseUrl, options) };
}

export function normalizeApiBaseUrl(value: string, options: RuntimeConfigOptions): string {
  const text = value.trim();
  let url: URL;
  try {
    url = new URL(text);
  } catch {
    throw invalid('apiBaseUrl must be an absolute URL.');
  }

  if (url.protocol !== 'https:' && url.protocol !== 'http:') {
    throw invalid('apiBaseUrl must use https (or http outside production).');
  }

  if (options.requireHttps && url.protocol !== 'https:') {
    throw invalid('apiBaseUrl must use https.');
  }

  if (url.username !== '' || url.password !== '') {
    throw invalid('apiBaseUrl must not contain credentials.');
  }

  if (url.search !== '' || url.hash !== '' || text.includes('?') || text.includes('#')) {
    throw invalid('apiBaseUrl must not contain a query string or fragment.');
  }

  return url.origin + url.pathname.replace(/\/+$/, '');
}

/** Fetches and validates /config.json from the frontend's own site. */
export async function loadRuntimeConfig(
  fetchImpl: typeof fetch = (input, init) => fetch(input, init),
  options: RuntimeConfigOptions = { requireHttps: import.meta.env.PROD },
): Promise<RuntimeConfig> {
  let response: Response;
  try {
    response = await fetchImpl('/config.json', {
      cache: 'no-store',
      credentials: 'same-origin',
      headers: { Accept: 'application/json' },
    });
  } catch {
    throw new RuntimeConfigError('unreadable', 'config.json could not be requested.');
  }

  if (response.status === 404) {
    throw new RuntimeConfigError('missing', 'config.json was not found.');
  }

  if (!response.ok) {
    throw new RuntimeConfigError('unreadable', `config.json request failed with status ${response.status}.`);
  }

  let raw: unknown;
  try {
    raw = await response.json();
  } catch {
    throw new RuntimeConfigError('unreadable', 'config.json is not valid JSON.');
  }

  return parseRuntimeConfig(raw, options);
}

function invalid(message: string): RuntimeConfigError {
  return new RuntimeConfigError('invalid', message);
}
