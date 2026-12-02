import { createContext, useContext, type ReactNode } from 'react';
import type { ApiClient } from './apiClient';

const ApiClientContext = createContext<ApiClient | undefined>(undefined);

export function ApiClientProvider({ client, children }: { client: ApiClient; children: ReactNode }) {
  return <ApiClientContext value={client}>{children}</ApiClientContext>;
}

/** The API client for the configured backend. Feature hooks use it inside TanStack Query. */
export function useApiClient(): ApiClient {
  const client = useContext(ApiClientContext);
  if (client === undefined) {
    throw new Error('useApiClient must be used inside ApiClientProvider.');
  }

  return client;
}
