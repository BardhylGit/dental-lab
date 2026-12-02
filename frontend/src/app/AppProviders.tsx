import { QueryClientProvider, type QueryClient } from '@tanstack/react-query';
import { App as AntApp, ConfigProvider } from 'antd';
import sqAL from 'antd/locale/sq_AL';
import type { ReactNode } from 'react';
import type { ApiClient } from '../shared/api/apiClient';
import { ApiClientProvider } from '../shared/api/ApiClientProvider';
import { theme } from './theme';

/** Ant Design (Albanian locale, theme tokens) only: also used for the configuration error screen. */
export function DesignProvider({ children }: { children: ReactNode }) {
  return (
    <ConfigProvider locale={sqAL} theme={theme}>
      <AntApp>{children}</AntApp>
    </ConfigProvider>
  );
}

/** Everything the running application needs: design system, server state and the API client. */
export function AppProviders({
  apiClient,
  queryClient,
  children,
}: {
  apiClient: ApiClient;
  queryClient: QueryClient;
  children: ReactNode;
}) {
  return (
    <DesignProvider>
      <QueryClientProvider client={queryClient}>
        <ApiClientProvider client={apiClient}>{children}</ApiClientProvider>
      </QueryClientProvider>
    </DesignProvider>
  );
}
