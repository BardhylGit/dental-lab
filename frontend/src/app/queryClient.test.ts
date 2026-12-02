// @vitest-environment node
import { describe, expect, it } from 'vitest';
import { ApiError } from '../shared/api/apiError';
import { createQueryClient, shouldRetryQuery } from './queryClient';

const http = (status: number, code = 'x') => new ApiError({ kind: 'http', status, code });

describe('query retry policy', () => {
  it.each([
    ['a network error', ApiError.network(new TypeError('down')), true],
    ['503', http(503), true],
    ['502', http(502), true],
    ['504', http(504), true],
    ['500', http(500), false],
    ['400', http(400), false],
    ['401', http(401), false],
    ['403', http(403), false],
    ['404', http(404), false],
    ['409', http(409), false],
    ['a cancellation', new DOMException('Aborted', 'AbortError'), false],
    ['an unknown error', new Error('boom'), false],
  ])('first failure with %s → retry: %s', (_name, error, expected) => {
    expect(shouldRetryQuery(0, error)).toBe(expected);
  });

  it('retries at most once', () => {
    expect(shouldRetryQuery(1, ApiError.network(new TypeError('down')))).toBe(false);
  });

  it('never retries mutations', () => {
    expect(createQueryClient().getDefaultOptions().mutations?.retry).toBe(false);
  });
});
