import { Button, Result } from 'antd';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';

/** Shown for a page the user's permissions don't allow (direct URL or a stale link). */
export function AccessDeniedPage() {
  const { t } = useTranslation();
  return (
    <Result
      status="403"
      title={t('auth.accessDenied.title')}
      subTitle={t('auth.accessDenied.description')}
      extra={
        <Link to="/">
          <Button type="primary">{t('common.backHome')}</Button>
        </Link>
      }
    />
  );
}
