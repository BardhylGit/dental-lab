import { Alert, Button, Card, Col, Descriptions, Row, Space, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { useCan } from '../auth/AuthProvider';
import { PriceValue } from '../catalog/PriceValue';
import { describePaymentError } from './paymentErrors';
import { useCustomerBalanceQuery, type CurrencyBalance } from './paymentsApi';

/**
 * The customer's financial card (Payments.View and Prices.View): invoiced, paid and outstanding
 * amounts per currency, exactly as the backend derives them from issued invoices and active payments.
 * ALL and EUR are always shown separately and never added together.
 */
export function CustomerBalanceCard({ customer }: { customer: { id: string; name: string } }) {
  const { t } = useTranslation();
  const can = useCan();
  const balance = useCustomerBalanceQuery(customer.id);
  const filter = new URLSearchParams({ customerId: customer.id, customerName: customer.name }).toString();

  return (
    <Card
      title={t('payments.balance.title')}
      extra={
        <Space wrap>
          <Link to={`/payments?${filter}`}>{t('payments.balance.payments')}</Link>
          {can('Payments.Manage') && (
            <Link to={`/payments/new?${filter}`}>
              <Button size="small">{t('payments.create.action')}</Button>
            </Link>
          )}
        </Space>
      }
    >
      {balance.data === undefined ? (
        balance.isError ? (
          <Alert
            type="error"
            showIcon
            role="alert"
            title={describePaymentError(balance.error, t)}
            action={
              <Button size="small" onClick={() => void balance.refetch()}>
                {t('common.retry')}
              </Button>
            }
          />
        ) : (
          <Typography.Text type="secondary">{t('common.loading')}</Typography.Text>
        )
      ) : balance.data.balances.length === 0 ? (
        <Typography.Text type="secondary">{t('payments.balance.empty')}</Typography.Text>
      ) : (
        <Row gutter={[16, 16]}>
          {balance.data.balances.map((entry) => (
            <Col key={entry.currency} xs={24} md={12}>
              <CurrencyBalanceView balance={entry} />
            </Col>
          ))}
        </Row>
      )}
    </Card>
  );
}

function CurrencyBalanceView({ balance }: { balance: CurrencyBalance }) {
  const { t } = useTranslation();
  return (
    <section aria-label={t('payments.balance.currency', { currency: balance.currency })}>
      <Typography.Title level={4} style={{ marginTop: 0 }}>
        {t('payments.balance.currency', { currency: balance.currency })}
      </Typography.Title>
      <Descriptions column={1} size="small" bordered>
        <Descriptions.Item label={t('payments.balance.invoiced')}>
          <PriceValue value={balance.invoicedAmount} currency={balance.currency} />
        </Descriptions.Item>
        <Descriptions.Item label={t('payments.fields.paid')}>
          <PriceValue value={balance.paidAmount} currency={balance.currency} />
        </Descriptions.Item>
        <Descriptions.Item label={t('payments.fields.outstanding')}>
          <Typography.Text strong>
            <PriceValue value={balance.outstandingAmount} currency={balance.currency} />
          </Typography.Text>
        </Descriptions.Item>
        <Descriptions.Item label={t('payments.balance.invoiceCounts')}>
          {t('payments.balance.invoiceCountsValue', { issued: balance.issuedInvoiceCount, open: balance.openInvoiceCount })}
        </Descriptions.Item>
      </Descriptions>
    </section>
  );
}
