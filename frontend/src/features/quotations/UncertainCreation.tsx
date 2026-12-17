import { Alert, Space } from 'antd';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { describeQuotationError } from './quotationErrors';

/** The "may already exist" warning of a non-idempotent draft creation, with a link to verify in the list. */
export function UncertainCreation({ error }: { error: unknown }) {
  const { t } = useTranslation();
  return (
    <Alert
      style={{ marginBottom: 16 }}
      type="warning"
      showIcon
      role="alert"
      title={t('quotations.uncertain.title')}
      description={
        <Space orientation="vertical" size={4}>
          <span>{t('quotations.uncertain.description')}</span>
          <span>{describeQuotationError(error, t)}</span>
          <Link to="/quotations">{t('quotations.uncertain.checkList')}</Link>
        </Space>
      }
    />
  );
}
