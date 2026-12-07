import { QueryClientProvider, type QueryClient } from '@tanstack/react-query';
import { App as AntApp, ConfigProvider } from 'antd';
import sqAL from 'antd/locale/sq_AL';
import type { ReactNode } from 'react';
import type { ApiClient } from '../shared/api/apiClient';
import { ApiClientProvider } from '../shared/api/ApiClientProvider';
import { AuthProvider } from '../features/auth/AuthProvider';
import { theme } from './theme';

/** Ant Design (Albanian locale, theme tokens) only: also used for the configuration error screen. */
export function DesignProvider({ children }: { children: ReactNode }) {
  return (
    <ConfigProvider locale={sqAL} theme={theme}>
      <AntApp>{children}</AntApp>
    </ConfigProvider>
  );
}

/** Everything the running application needs: design system, server state, the API client and the session. */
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
        <ApiClientProvider client={apiClient}>
          <AuthProvider>{children}</AuthProvider>
        </ApiClientProvider>
      </QueryClientProvider>
    </DesignProvider>
  );
}
