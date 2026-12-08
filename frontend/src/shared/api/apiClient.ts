import { z } from 'zod';
import type { RuntimeConfig } from '../../config/runtimeConfig';
import { createAntiforgeryTokenStore } from './antiforgery';
import { ApiError, apiErrorFromResponse, isAbortError, isJsonContentType } from './apiError';

export type HttpMethod = 'GET' | 'POST' | 'PUT' | 'PATCH' | 'DELETE';

export interface ApiRequestOptions {
  readonly method?: HttpMethod;
  /** Serialized as JSON when present; a FormData body is sent as multipart/form-data. */
  readonly body?: unknown;
  readonly signal?: AbortSignal | undefined;
  readonly headers?: Readonly<Record<string, string>>;
}

export interface ApiClient {
  readonly baseUrl: string;
  /** JSON helpers. A 204 or empty body resolves to undefined. */
  get<T>(path: string, options?: Omit<ApiRequestOptions, 'method' | 'body'>): Promise<T>;
  post<T>(path: string, body?: unknown, options?: Omit<ApiRequestOptions, 'method' | 'body'>): Promise<T>;
  put<T>(path: string, body?: unknown, options?: Omit<ApiRequestOptions, 'method' | 'body'>): Promise<T>;
  patch<T>(path: string, body?: unknown, options?: Omit<ApiRequestOptions, 'method' | 'body'>): Promise<T>;
  delete<T>(path: string, options?: Omit<ApiRequestOptions, 'method' | 'body'>): Promise<T>;
  /** The successful raw response, for non-JSON content such as future PDF or file downloads. */
  send(path: string, options?: ApiRequestOptions): Promise<Response>;
  /** Drops the cached antiforgery token (call after login and logout). */
  resetAntiforgeryToken(): void;
}

/** ADR 0003 contract, implemented by the backend in T06. */
export const antiforgeryTokenPath = '/api/antiforgery/token';
export const antiforgeryHeader = 'X-XSRF-TOKEN';

const stateChangingMethods: ReadonlySet<HttpMethod> = new Set(['POST', 'PUT', 'PATCH', 'DELETE']);
const tokenSchema = z.object({ token: z.string().min(1) });

/**
 * A small fetch-based client for the DentalLab API.
 * - Only paths on the configured API origin are allowed, and redirects are never followed, so
 *   cookies, antiforgery tokens and request bodies are never sent anywhere else.
 * - Every request sends credentials (same-site cookies, ADR 0003).
 * - State-changing requests carry the antiforgery token; nothing is retried or replayed here.
 * - Cancellation (AbortSignal) propagates as an AbortError, distinct from network failures.
 */
export function createApiClient(
  config: RuntimeConfig,
  fetchImpl: typeof fetch = (input, init) => fetch(input, init),
): ApiClient {
  const apiOrigin = new URL(config.apiBaseUrl).origin;

  function resolveUrl(path: string): string {
    if (!path.startsWith('/') || path.startsWith('//') || path.includes('\\')) {
      throw new TypeError('API paths must start with a single "/", for example "/api/orders".');
    }

    const url = new URL(config.apiBaseUrl + path);
    if (url.origin !== apiOrigin) {
      throw new TypeError('API requests must target the configured API origin.');
    }

    return url.href;
  }

  async function fetchApi(path: string, init: RequestInit): Promise<Response> {
    const url = resolveUrl(path);
    let response: Response;
    try {
      response = await fetchImpl(url, { ...init, credentials: 'include', redirect: 'manual' });
    } catch (error) {
      if (isAbortError(error)) {
        throw error;
      }

      throw ApiError.network(error);
    }

    // Browsers report a manual redirect as an opaque response with status 0; Node returns the 3xx.
    if (response.type === 'opaqueredirect' || (response.status >= 300 && response.status < 400)) {
      throw ApiError.unexpectedRedirect(response);
    }

    return response;
  }

  const antiforgeryTokens = createAntiforgeryTokenStore(async () => {
    const response = await fetchApi(antiforgeryTokenPath, {
      method: 'GET',
      headers: { Accept: 'application/json' },
    });
    if (!response.ok) {
      throw await apiErrorFromResponse(response);
    }

    const parsed = tokenSchema.safeParse(await readJson(response));
    if (!parsed.success) {
      throw ApiError.invalidResponse(response);
    }

    return parsed.data.token;
  });

  async function send(path: string, options: ApiRequestOptions = {}): Promise<Response> {
    resolveUrl(path); // Validate the target first: nothing is requested for a path outside the API.
    const method = options.method ?? 'GET';
    const headers = new Headers(options.headers);
    if (!headers.has('Accept')) {
      headers.set('Accept', 'application/json, application/problem+json');
    }

    let body: string | FormData | undefined;
    if (options.body instanceof FormData) {
      // Multipart upload (files): the browser sets Content-Type with the boundary.
      body = options.body;
    } else if (options.body !== undefined) {
      headers.set('Content-Type', 'application/json');
      body = JSON.stringify(options.body);
    }

    if (stateChangingMethods.has(method)) {
      headers.set(antiforgeryHeader, await antiforgeryTokens.get());
    }

    options.signal?.throwIfAborted();
    const response = await fetchApi(path, { method, headers, body: body ?? null, signal: options.signal ?? null });
    if (!response.ok) {
      throw await apiErrorFromResponse(response);
    }

    return response;
  }

  async function sendJson<T>(path: string, options: ApiRequestOptions): Promise<T> {
    return readJson<T>(await send(path, options));
  }

  return {
    baseUrl: config.apiBaseUrl,
    get: (path, options) => sendJson(path, { ...options, method: 'GET' }),
    post: (path, body, options) => sendJson(path, { ...options, method: 'POST', body }),
    put: (path, body, options) => sendJson(path, { ...options, method: 'PUT', body }),
    patch: (path, body, options) => sendJson(path, { ...options, method: 'PATCH', body }),
    delete: (path, options) => sendJson(path, { ...options, method: 'DELETE' }),
    send,
    resetAntiforgeryToken: () => antiforgeryTokens.reset(),
  };
}

/** Reads a JSON body; 204/205 and empty bodies give undefined. Non-JSON bodies are rejected. */
async function readJson<T>(response: Response): Promise<T> {
  if (response.status === 204 || response.status === 205) {
    return undefined as T;
  }

  const text = await response.text();
  if (text.length === 0) {
    return undefined as T;
  }

  if (!isJsonContentType(response.headers.get('Content-Type'))) {
    throw ApiError.invalidResponse(response);
  }

  try {
    return JSON.parse(text) as T;
  } catch {
    throw ApiError.invalidResponse(response);
  }
}
