import { Button, Card, Descriptions, Space, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { useCan } from '../auth/AuthProvider';
import { PriceValue } from '../catalog/PriceValue';
import type { Invoice } from '../invoices/invoicesApi';
import { InvoicePaymentStatusTag } from './PaymentTags';

/**
 * The payment state of an issued invoice on its details page (Payments.View): the derived status and,
 * with Prices.View, the paid and outstanding amounts, exactly as the invoice `GET` returned them.
 * Recording a payment for it (Payments.Manage and Prices.View) opens the payment form with the invoice
 * preselected. A mutation response (after issuing) carries no payment state: a reload shows it.
 */
export function InvoicePaymentCard({ invoice, onReload }: { invoice: Invoice; onReload: () => void }) {
  const { t } = useTranslation();
  const can = useCan();
  if (invoice.status !== 'Issued' || invoice.number === null || !can('Payments.View')) {
    return null;
  }

  const state = invoice.payment;
  const owes = state?.outstandingAmount !== undefined && state.outstandingAmount > 0;
  const invoiceFilter = new URLSearchParams({ invoiceId: invoice.id, invoiceNumber: invoice.number }).toString();

  return (
    <Card
      title={t('payments.invoice.title')}
      extra={
        <Space wrap>
          <Link to={`/payments?${invoiceFilter}`}>{t('payments.invoice.history')}</Link>
          {owes && can('Payments.Manage') && can('Prices.View') && (
            <Link to={`/payments/new?${invoiceFilter}`}>
              <Button type="primary" size="small">
                {t('payments.create.action')}
              </Button>
            </Link>
          )}
        </Space>
      }
    >
      {state === undefined ? (
        <Space wrap>
          <Typography.Text type="secondary">{t('payments.invoice.notLoaded')}</Typography.Text>
          <Button size="small" onClick={onReload}>
            {t('payments.invoice.reload')}
          </Button>
        </Space>
      ) : (
        <Descriptions column={{ xs: 1, md: 3 }} size="small">
          <Descriptions.Item label={t('payments.invoiceStatus.title')}>
            <InvoicePaymentStatusTag status={state.status} />
          </Descriptions.Item>
          <Descriptions.Item label={t('payments.fields.paid')}>
            <PriceValue value={state.paidAmount} currency={invoice.currency} />
          </Descriptions.Item>
          <Descriptions.Item label={t('payments.fields.outstanding')}>
            <PriceValue value={state.outstandingAmount} currency={invoice.currency} />
          </Descriptions.Item>
        </Descriptions>
      )}
    </Card>
  );
}
