import { Space, Tag } from 'antd';
import { useTranslation } from 'react-i18next';
import type { QuotationStatus } from './quotationsApi';

const colors: Readonly<Record<QuotationStatus, string>> = {
  Draft: 'default',
  Issued: 'success',
  Cancelled: 'error',
};

/** The quotation status; a converted quotation stays Issued and gets a "converted" marker (not a status). */
export function QuotationStatusTag({ status, converted = false }: { status: QuotationStatus; converted?: boolean }) {
  const { t } = useTranslation();
  return (
    <Space size={4} wrap>
      <Tag color={colors[status]}>{t(`quotations.status.${status}`)}</Tag>
      {converted && <Tag color="blue">{t('quotations.convertedMarker')}</Tag>}
    </Space>
  );
}
