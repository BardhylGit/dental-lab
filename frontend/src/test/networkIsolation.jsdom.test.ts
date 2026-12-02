// @vitest-environment jsdom
import { createServer, type Server } from 'node:http';
import { afterAll, beforeAll, describe, expect, it } from 'vitest';

// Proves the global MSW guard from setup.ts with a real HTTP server: an unhandled request must be
// rejected and must never arrive. Runs in the jsdom test environment.
let realServer: Server;
let hits = 0;
let target = '';

beforeAll(async () => {
  realServer = createServer((_request, response) => {
    hits += 1;
    response.end('reached the real network');
  });
  await new Promise<void>((resolve) => realServer.listen(0, '127.0.0.1', resolve));
  const address = realServer.address();
  target = `http://127.0.0.1:${typeof address === 'object' && address !== null ? address.port : 0}/api/anything`;
});

afterAll(() => new Promise<void>((resolve) => realServer.close(() => resolve())));

describe('network isolation (jsdom)', () => {
  it('rejects unhandled requests without sending them', async () => {
    await expect(fetch(target)).rejects.toThrow();
    await expect(fetch(target, { method: 'POST', body: '{}', credentials: 'include' })).rejects.toThrow();

    expect(hits).toBe(0);
  });
});
