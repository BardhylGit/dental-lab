import { Alert, Space } from 'antd';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { describeQuotationError } from './quotationErrors';

/**
 * The "may already exist" warning of a non-idempotent draft creation, with a link to verify in the list.
 * The texts and the list default to quotations (T22); invoice drafts (T25) pass their own.
 */
export function UncertainCreation({
  error,
  title,
  description,
  listPath = '/quotations',
  listLabel,
}: {
  error: unknown;
  title?: string;
  description?: string;
  listPath?: string;
  listLabel?: string;
}) {
  const { t } = useTranslation();
  return (
    <Alert
      style={{ marginBottom: 16 }}
      type="warning"
      showIcon
      role="alert"
      title={title ?? t('quotations.uncertain.title')}
      description={
        <Space orientation="vertical" size={4}>
          <span>{description ?? t('quotations.uncertain.description')}</span>
          <span>{describeQuotationError(error, t)}</span>
          <Link to={listPath}>{listLabel ?? t('quotations.uncertain.checkList')}</Link>
        </Space>
      }
    />
  );
}
