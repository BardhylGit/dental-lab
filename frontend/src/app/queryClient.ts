import { QueryClient } from '@tanstack/react-query';
import { ApiError, isAbortError } from '../shared/api/apiError';

const maxQueryRetries = 1;
const transientStatuses: ReadonlySet<number> = new Set([502, 503, 504]);

/**
 * Queries retry once, and only for transient failures (network errors, 502/503/504).
 * Never for 4xx, other server errors or cancellations. Mutations never retry.
 */
export function shouldRetryQuery(failureCount: number, error: unknown): boolean {
  if (failureCount >= maxQueryRetries || isAbortError(error) || !(error instanceof ApiError)) {
    return false;
  }

  return error.kind === 'network' || (error.status !== undefined && transientStatuses.has(error.status));
}

export function createQueryClient(): QueryClient {
  return new QueryClient({
    defaultOptions: {
      queries: {
        retry: shouldRetryQuery,
        refetchOnWindowFocus: false,
      },
      mutations: {
        retry: false,
      },
    },
  });
}
