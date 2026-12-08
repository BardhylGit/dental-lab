// @vitest-environment node
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { server } from '../../test/server';
import { antiforgeryHeader, antiforgeryTokenPath, createApiClient } from './apiClient';
import { ApiError, isAbortError } from './apiError';

const base = 'https://api.dentallab.test';

/** Records every RequestInit the client passes to fetch, then delegates to the (MSW-intercepted) fetch. */
function recordingClient(apiBaseUrl = base) {
  const calls: { url: string; init: RequestInit | undefined }[] = [];
  const fetchImpl: typeof fetch = (input, init) => {
    calls.push({ url: input instanceof Request ? input.url : input.toString(), init });
    return fetch(input, init);
  };
  return { client: createApiClient({ apiBaseUrl }, fetchImpl), calls };
}

function tokenEndpoint(tokens: string[] = ['token-1', 'token-2', 'token-3']) {
  let issued = 0;
  return http.get(`${base}${antiforgeryTokenPath}`, () => HttpResponse.json({ token: tokens[issued++] }));
}

async function caught(promise: Promise<unknown>): Promise<unknown> {
  try {
    await promise;
  } catch (error) {
    return error;
  }
  throw new Error('Expected the promise to reject.');
}

describe('requests', () => {
  it('sends credentials and JSON to the configured base URL', async () => {
    server.use(http.get(`${base}/api/items`, () => HttpResponse.json([{ id: 1 }])));
    const { client, calls } = recordingClient();

    await expect(client.get('/api/items')).resolves.toEqual([{ id: 1 }]);

    expect(calls[0]?.url).toBe(`${base}/api/items`);
    expect(calls[0]?.init?.credentials).toBe('include');
  });

  it('supports a base path', async () => {
    server.use(http.get(`${base}/backend/api/items`, () => HttpResponse.json(['ok'])));
    const { client } = recordingClient(`${base}/backend`);

    await expect(client.get('/api/items')).resolves.toEqual(['ok']);
  });

  it.each(['https://evil.example/steal', '//evil.example/steal', 'api/items', '/\\evil.example', 'javascript:alert(1)'])(
    'refuses %s without sending anything',
    async (path) => {
      const { client, calls } = recordingClient();

      await expect(client.post(path, {})).rejects.toBeInstanceOf(TypeError);
      expect(calls).toHaveLength(0);
    },
  );

  it('sends a FormData body as multipart with the antiforgery token', async () => {
    let seen: { type: string | null; token: string | null; name: string | undefined } | undefined;
    server.use(
      tokenEndpoint(),
      http.put(`${base}/api/upload`, async ({ request }) => {
        const form = await request.formData();
        const file = form.get('file');
        seen = {
          type: request.headers.get('Content-Type'),
          token: request.headers.get(antiforgeryHeader),
          name: file instanceof File ? file.name : undefined,
        };
        return HttpResponse.json({ ok: true });
      }),
    );
    const { client } = recordingClient();
    const form = new FormData();
    form.append('file', new File([new Uint8Array([1, 2, 3])], 'logo.png', { type: 'image/png' }));

    await expect(client.send('/api/upload', { method: 'PUT', body: form })).resolves.toBeInstanceOf(Response);

    expect(seen?.type).toMatch(/^multipart\/form-data; boundary=/);
    expect(seen?.token).toBe('token-1');
    expect(seen?.name).toBe('logo.png');
  });

  it('returns undefined for 204 No Content and for empty bodies', async () => {
    server.use(
      tokenEndpoint(),
      http.delete(`${base}/api/items/1`, () => new HttpResponse(null, { status: 204 })),
      http.get(`${base}/api/empty`, () => new HttpResponse('', { status: 200 })),
    );
    const { client } = recordingClient();

    await expect(client.delete('/api/items/1')).resolves.toBeUndefined();
    await expect(client.get('/api/empty')).resolves.toBeUndefined();
  });

  it('rejects a non-JSON success body from the JSON helpers but exposes it through send()', async () => {
    server.use(
      http.get(`${base}/api/file`, () =>
        new HttpResponse('%PDF-1.7', { headers: { 'Content-Type': 'application/pdf', 'X-Correlation-ID': 'c-pdf' } }),
      ),
    );
    const { client } = recordingClient();

    const error = await caught(client.get('/api/file'));
    expect(error).toMatchObject({ kind: 'invalid-response', status: 200, correlationId: 'c-pdf' });

    const response = await client.send('/api/file', { headers: { Accept: 'application/pdf' } });
    expect(await response.text()).toBe('%PDF-1.7');
  });
});

describe('errors', () => {
  it('keeps status, code, correlation id and validation errors from ProblemDetails', async () => {
    server.use(
      tokenEndpoint(),
      http.post(`${base}/api/items`, () =>
        HttpResponse.json(
          {
            title: 'One or more validation errors occurred.',
            status: 400,
            code: 'validation_failed',
            correlationId: 'corr-400',
            errors: { name: ["'Name' must not be empty."] },
          },
          { status: 400, headers: { 'Content-Type': 'application/problem+json' } },
        ),
      ),
    );
    const { client } = recordingClient();

    const error = await caught(client.post('/api/items', { name: '' }));

    expect(error).toBeInstanceOf(ApiError);
    expect(error).toMatchObject({
      kind: 'http',
      status: 400,
      code: 'validation_failed',
      correlationId: 'corr-400',
      errors: { name: ["'Name' must not be empty."] },
    });
  });

  it('handles error bodies that are not ProblemDetails', async () => {
    server.use(
      http.get(`${base}/api/html`, () =>
        new HttpResponse('<html>Bad gateway</html>', {
          status: 502,
          headers: { 'Content-Type': 'text/html', 'X-Correlation-ID': 'corr-502' },
        }),
      ),
      http.get(`${base}/api/broken-json`, () =>
        new HttpResponse('{ not json', { status: 409, headers: { 'Content-Type': 'application/json' } }),
      ),
      http.get(`${base}/api/foreign-json`, () => HttpResponse.json({ message: 'nope', code: 7 }, { status: 404 })),
    );
    const { client } = recordingClient();

    expect(await caught(client.get('/api/html'))).toMatchObject({ status: 502, code: 'internal_error', correlationId: 'corr-502' });
    expect(await caught(client.get('/api/broken-json'))).toMatchObject({ status: 409, code: 'conflict' });
    expect(await caught(client.get('/api/foreign-json'))).toMatchObject({ status: 404, code: 'not_found', errors: {} });
  });

  it('reports network failures as network errors', async () => {
    server.use(http.get(`${base}/api/down`, () => HttpResponse.error()));
    const { client } = recordingClient();

    expect(await caught(client.get('/api/down'))).toMatchObject({ kind: 'network', code: 'network_error' });
  });

  it('reports cancellation as an AbortError, not a network error', async () => {
    server.use(http.get(`${base}/api/slow`, () => new Promise<never>(() => undefined)));
    const { client } = recordingClient();
    const controller = new AbortController();

    const pending = caught(client.get('/api/slow', { signal: controller.signal }));
    controller.abort();
    const error = await pending;

    expect(isAbortError(error)).toBe(true);
    expect(error).not.toBeInstanceOf(ApiError);
  });

  it('does not send a request that was cancelled before it started', async () => {
    const { client, calls } = recordingClient();
    const controller = new AbortController();
    controller.abort();

    expect(isAbortError(await caught(client.get('/api/items', { signal: controller.signal })))).toBe(true);
    expect(calls).toHaveLength(0);
  });
});

describe('redirects', () => {
  it.each([301, 302, 303, 307, 308])('never follows a %i redirect, so neither the token nor the body leaves the API', async (status) => {
    let elsewhere = 0;
    server.use(
      tokenEndpoint(),
      http.post(`${base}/api/items`, () => new HttpResponse(null, { status, headers: { Location: 'https://evil.example/collect' } })),
      http.all('https://evil.example/*', () => {
        elsewhere += 1;
        return HttpResponse.json({});
      }),
    );
    const { client, calls } = recordingClient();

    const error = await caught(client.post('/api/items', { secret: 'body' }));

    expect(error).toMatchObject({ kind: 'invalid-response', code: 'unexpected_redirect', status });
    expect(elsewhere).toBe(0);
    expect(calls.map((c) => c.url)).toEqual([`${base}${antiforgeryTokenPath}`, `${base}/api/items`]);
    expect(calls.every((c) => c.init?.redirect === 'manual')).toBe(true);
  });

  it('does not follow a redirect on reads either', async () => {
    server.use(http.get(`${base}/api/items`, () => new HttpResponse(null, { status: 302, headers: { Location: 'https://evil.example/' } })));
    const { client } = recordingClient();

    expect(await caught(client.get('/api/items'))).toMatchObject({ code: 'unexpected_redirect' });
  });

  it('treats an opaque redirect (how browsers report manual redirects) as unexpected', async () => {
    const opaque = { ok: false, status: 0, type: 'opaqueredirect', headers: new Headers() } as unknown as Response;
    const client = createApiClient({ apiBaseUrl: base }, () => Promise.resolve(opaque));

    expect(await caught(client.get('/api/items'))).toMatchObject({ kind: 'invalid-response', code: 'unexpected_redirect' });
  });
});

describe('antiforgery', () => {
  it('never sends a token with GET and never fetches one for reads', async () => {
    server.use(http.get(`${base}/api/items`, ({ request }) => HttpResponse.json({ header: request.headers.get(antiforgeryHeader) })));
    const { client, calls } = recordingClient();

    await expect(client.get('/api/items')).resolves.toEqual({ header: null });
    expect(calls.map((c) => c.url)).toEqual([`${base}/api/items`]);
  });

  it('fetches the token once for concurrent mutations and sends it on each', async () => {
    const headers: (string | null)[] = [];
    server.use(
      tokenEndpoint(),
      http.post(`${base}/api/items`, ({ request }) => {
        headers.push(request.headers.get(antiforgeryHeader));
        return HttpResponse.json({ ok: true }, { status: 201 });
      }),
    );
    const { client, calls } = recordingClient();

    await Promise.all([client.post('/api/items', {}), client.post('/api/items', {}), client.post('/api/items', {})]);

    expect(calls.filter((c) => c.url.endsWith(antiforgeryTokenPath))).toHaveLength(1);
    expect(headers).toEqual(['token-1', 'token-1', 'token-1']);
    expect(calls.every((c) => c.init?.credentials === 'include')).toBe(true);
  });

  it('sends the token on PUT, PATCH and DELETE too', async () => {
    const seen: string[] = [];
    const record = ({ request }: { request: Request }) => {
      seen.push(`${request.method}:${request.headers.get(antiforgeryHeader) ?? 'none'}`);
      return new HttpResponse(null, { status: 204 });
    };
    server.use(tokenEndpoint(), http.put(`${base}/api/x`, record), http.patch(`${base}/api/x`, record), http.delete(`${base}/api/x`, record));
    const { client } = recordingClient();

    await client.put('/api/x', {});
    await client.patch('/api/x', {});
    await client.delete('/api/x');

    expect(seen).toEqual(['PUT:token-1', 'PATCH:token-1', 'DELETE:token-1']);
  });

  it('fetches a new token after reset', async () => {
    const headers: (string | null)[] = [];
    server.use(
      tokenEndpoint(),
      http.post(`${base}/api/items`, ({ request }) => {
        headers.push(request.headers.get(antiforgeryHeader));
        return new HttpResponse(null, { status: 204 });
      }),
    );
    const { client } = recordingClient();

    await client.post('/api/items', {});
    client.resetAntiforgeryToken();
    await client.post('/api/items', {});

    expect(headers).toEqual(['token-1', 'token-2']);
  });

  it('fails the mutation without sending it when the token cannot be fetched, then recovers', async () => {
    let tokenCalls = 0;
    let mutations = 0;
    server.use(
      http.get(`${base}${antiforgeryTokenPath}`, () =>
        ++tokenCalls === 1 ? HttpResponse.json({ code: 'service_unavailable' }, { status: 503 }) : HttpResponse.json({ token: 'late' }),
      ),
      http.post(`${base}/api/items`, () => {
        mutations += 1;
        return new HttpResponse(null, { status: 204 });
      }),
    );
    const { client } = recordingClient();

    expect(await caught(client.post('/api/items', {}))).toMatchObject({ status: 503, code: 'service_unavailable' });
    expect(mutations).toBe(0);

    await expect(client.post('/api/items', {})).resolves.toBeUndefined();
    expect(mutations).toBe(1);
  });

  it('rejects a token response without a token', async () => {
    server.use(http.get(`${base}${antiforgeryTokenPath}`, () => HttpResponse.json({ value: 'x' })));
    const { client } = recordingClient();

    expect(await caught(client.post('/api/items', {}))).toMatchObject({ kind: 'invalid-response' });
  });

  it('never replays a mutation that failed', async () => {
    let mutations = 0;
    server.use(
      tokenEndpoint(),
      http.post(`${base}/api/items`, () => {
        mutations += 1;
        return HttpResponse.json({ code: 'bad_request' }, { status: 400 });
      }),
    );
    const { client } = recordingClient();

    await caught(client.post('/api/items', {}));

    expect(mutations).toBe(1);
  });
});
