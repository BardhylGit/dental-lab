import { Result } from 'antd';
import { StrictMode } from 'react';
import type { Root } from 'react-dom/client';
import { useTranslation } from 'react-i18next';
import { createBrowserRouter } from 'react-router';
import { RouterProvider } from 'react-router/dom';
import { loadRuntimeConfig, RuntimeConfigError, type RuntimeConfigFailure } from '../config/runtimeConfig';
import { createApiClient } from '../shared/api/apiClient';
import { LoadingState } from '../shared/ui/States';
import { AppProviders, DesignProvider } from './AppProviders';
import { createQueryClient } from './queryClient';
import { appRoutes } from './routes';

/**
 * Starts the application: loads and validates /config.json first, then renders the app.
 * If the configuration can't be used, a clear Albanian error screen is shown instead.
 */
export async function startApp(root: Root, fetchImpl?: typeof fetch): Promise<void> {
  root.render(
    <StrictMode>
      <DesignProvider>
        <LoadingState />
      </DesignProvider>
    </StrictMode>,
  );

  try {
    const config = await loadRuntimeConfig(fetchImpl);
    const router = createBrowserRouter(appRoutes);
    root.render(
      <StrictMode>
        <AppProviders apiClient={createApiClient(config)} queryClient={createQueryClient()}>
          <RouterProvider router={router} />
        </AppProviders>
      </StrictMode>,
    );
  } catch (error) {
    const reason: RuntimeConfigFailure = error instanceof RuntimeConfigError ? error.reason : 'unreadable';
    root.render(
      <StrictMode>
        <DesignProvider>
          <ConfigurationErrorScreen reason={reason} />
        </DesignProvider>
      </StrictMode>,
    );
  }
}

export function ConfigurationErrorScreen({ reason }: { reason: RuntimeConfigFailure }) {
  const { t } = useTranslation();
  return (
    <Result
      status="error"
      title={t('config.title')}
      subTitle={
        <>
          <p>{t('config.description')}</p>
          <p>{t(`config.reasons.${reason}`)}</p>
        </>
      }
    />
  );
}
