import { Card, Typography } from 'antd';
import { lazy, Suspense } from 'react';
import { useTranslation } from 'react-i18next';
import { LoadingState } from '../../shared/ui/States';
import { useCan } from '../auth/AuthProvider';

// A separate local chunk, fetched only for users with Dashboard.View (its strings load with it).
const DashboardPage = lazy(() => import('../dashboard/DashboardPage').then((module) => ({ default: module.DashboardPage })));

/**
 * The landing page: the dashboard (T31) for users with Dashboard.View, otherwise a welcome card (no
 * placeholder statistics). The dashboard code is never downloaded without the permission.
 */
export function HomePage() {
  const { t } = useTranslation();
  const canViewDashboard = useCan()('Dashboard.View');

  if (canViewDashboard) {
    return (
      <Suspense fallback={<LoadingState />}>
        <DashboardPage />
      </Suspense>
    );
  }

  return (
    <Card>
      <Typography.Title level={2}>{t('home.title')}</Typography.Title>
      <Typography.Paragraph type="secondary">{t('home.description')}</Typography.Paragraph>
    </Card>
  );
}
