import { Button, Empty, Flex, Result, Spin, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { correlationIdOf, describeError } from './errorMessages';

/** Centered spinner with an accessible Albanian label. */
export function LoadingState() {
  const { t } = useTranslation();
  return (
    <Flex justify="center" align="center" style={{ padding: 48 }} role="status" aria-live="polite">
      <Spin size="large" description={t('common.loading')}>
        <div style={{ padding: 32 }} />
      </Spin>
    </Flex>
  );
}

/** Shown when a list or page has nothing to display. */
export function EmptyState({ description }: { description?: string }) {
  const { t } = useTranslation();
  return <Empty description={description ?? t('common.empty')} />;
}

/**
 * Shown when something failed. The message is chosen by the error's stable code, and the
 * correlation id is shown so staff can report it.
 */
export function ErrorState({ error, onRetry }: { error: unknown; onRetry?: () => void }) {
  const { t } = useTranslation();
  const correlationId = correlationIdOf(error);
  return (
    <Result
      status="error"
      title={t('errors.title')}
      subTitle={
        <>
          <Typography.Paragraph>{describeError(error, t)}</Typography.Paragraph>
          {correlationId !== undefined && (
            <Typography.Text type="secondary" copyable={{ text: correlationId }}>
              {t('errors.reference', { id: correlationId })}
            </Typography.Text>
          )}
        </>
      }
      extra={
        onRetry !== undefined && (
          <Button type="primary" onClick={onRetry}>
            {t('common.retry')}
          </Button>
        )
      }
    />
  );
}

/** Unknown client routes. */
export function NotFoundPage() {
  const { t } = useTranslation();
  return (
    <Result
      status="404"
      title={t('notFound.title')}
      subTitle={t('notFound.description')}
      extra={
        <Link to="/">
          <Button type="primary">{t('common.backHome')}</Button>
        </Link>
      }
    />
  );
}
