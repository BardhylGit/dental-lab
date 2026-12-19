import { Tag } from 'antd';
import { useTranslation } from 'react-i18next';
import type { InvoicePaymentStatus } from '../invoices/invoicesApi';
import type { PaymentMethod, PaymentStatus } from './paymentsApi';
import './translations';

const invoiceColors: Readonly<Record<InvoicePaymentStatus, string>> = {
  Unpaid: 'error',
  PartiallyPaid: 'warning',
  Paid: 'success',
};

/** The derived payment status of an issued invoice (from the backend, never computed here). */
export function InvoicePaymentStatusTag({ status }: { status: InvoicePaymentStatus }) {
  const { t } = useTranslation();
  return <Tag color={invoiceColors[status]}>{t(`payments.invoiceStatus.${status}`)}</Tag>;
}

export function PaymentStatusTag({ status }: { status: PaymentStatus }) {
  const { t } = useTranslation();
  return <Tag color={status === 'Active' ? 'success' : 'default'}>{t(`payments.status.${status}`)}</Tag>;
}

export function PaymentMethodLabel({ method }: { method: PaymentMethod }) {
  const { t } = useTranslation();
  return <span>{t(`payments.method.${method}`)}</span>;
}
