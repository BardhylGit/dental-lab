import { Tag } from 'antd';
import { useTranslation } from 'react-i18next';
import type { InvoiceKind, InvoiceStatus } from './invoicesApi';

const colors: Readonly<Record<InvoiceStatus, string>> = {
  Draft: 'default',
  Issued: 'success',
  Cancelled: 'error',
};

/** The invoice status (there is no payment status here: it is derived from payments, T26/T27). */
export function InvoiceStatusTag({ status }: { status: InvoiceStatus }) {
  const { t } = useTranslation();
  return <Tag color={colors[status]}>{t(`invoices.status.${status}`)}</Tag>;
}

/** Direct, individual (one order) or consolidated (several orders). */
export function InvoiceKindLabel({ kind, orderCount }: { kind: InvoiceKind; orderCount: number }) {
  const { t } = useTranslation();
  if (kind === 'Direct') {
    return <span>{t('invoices.kind.Direct')}</span>;
  }

  return <span>{t(orderCount > 1 ? 'invoices.kind.consolidated' : 'invoices.kind.individual')}</span>;
}
