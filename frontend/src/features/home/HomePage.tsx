import { Card, Typography } from 'antd';
import { useTranslation } from 'react-i18next';

/** The landing page. It shows no data until real modules exist (no placeholder statistics). */
export function HomePage() {
  const { t } = useTranslation();
  return (
    <Card>
      <Typography.Title level={2}>{t('home.title')}</Typography.Title>
      <Typography.Paragraph type="secondary">{t('home.description')}</Typography.Paragraph>
    </Card>
  );
}
