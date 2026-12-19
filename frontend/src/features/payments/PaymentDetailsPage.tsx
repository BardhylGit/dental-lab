import { Alert, App, Button, Card, Descriptions, Flex, Form, Input, Modal, Space, Table, Typography } from 'antd';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';
import { ApiError } from '../../shared/api/apiError';
import { ErrorState, LoadingState } from '../../shared/ui/States';
import { useCan } from '../auth/AuthProvider';
import { PriceValue } from '../catalog/PriceValue';
import { formatDate } from '../orders/orderDates';
import { describePaymentError } from './paymentErrors';
import { maxReasonLength, usePaymentQuery, useReversePaymentMutation, type Payment, type PaymentAllocation } from './paymentsApi';
import { PaymentMethodLabel, PaymentStatusTag } from './PaymentTags';

const dateTime = new Intl.DateTimeFormat('sq-AL', { dateStyle: 'short', timeStyle: 'short', timeZone: 'Europe/Tirane' });

/**
 * `/payments/:paymentId` (Payments.View): one payment with its allocations (amounts with Prices.View)
 * and, for an active payment and Payments.Reverse, the reversal. A reversed payment stays as history
 * with its reason; its allocations no longer count towards the invoices.
 */
export function PaymentDetailsPage() {
  const { paymentId } = useParams();
  const payment = usePaymentQuery(paymentId);

  if (payment.data === undefined) {
    return payment.isError ? <ErrorState error={payment.error} onRetry={() => void payment.refetch()} /> : <LoadingState />;
  }

  return <PaymentView payment={payment.data} reload={() => void payment.refetch()} />;
}

function PaymentView({ payment, reload }: { payment: Payment; reload: () => void }) {
  const { t } = useTranslation();
  const can = useCan();
  const canOpenInvoices = can('Invoices.View');
  const reversed = payment.status === 'Reversed';

  return (
    <Space orientation="vertical" size={16} style={{ width: '100%' }}>
      <Card>
        <Flex justify="space-between" align="center" wrap gap={12} style={{ marginBottom: 16 }}>
          <Space size={12} wrap>
            <Typography.Title level={2} style={{ margin: 0 }}>
              {t('payments.details.title', { date: formatDate(payment.paymentDate), customer: payment.customer.name })}
            </Typography.Title>
            <PaymentStatusTag status={payment.status} />
          </Space>
          <Link to="/payments">{t('payments.back')}</Link>
        </Flex>
        {reversed && <Alert style={{ marginBottom: 16 }} type="info" showIcon title={t('payments.details.reversedNotice')} />}
        <Descriptions column={{ xs: 1, md: 2 }} size="small">
          <Descriptions.Item label={t('invoices.fields.customer')}>{payment.customer.name}</Descriptions.Item>
          <Descriptions.Item label={t('invoices.fields.currency')}>{payment.currency}</Descriptions.Item>
          <Descriptions.Item label={t('payments.fields.amount')}>
            <PriceValue value={payment.amount} currency={payment.currency} />
          </Descriptions.Item>
          <Descriptions.Item label={t('payments.fields.method')}>
            <PaymentMethodLabel method={payment.method} />
          </Descriptions.Item>
          <Descriptions.Item label={t('payments.fields.paymentDate')}>{formatDate(payment.paymentDate)}</Descriptions.Item>
          <Descriptions.Item label={t('payments.fields.reference')}>{payment.reference ?? '—'}</Descriptions.Item>
          <Descriptions.Item label={t('payments.fields.recordedAt')}>{dateTime.format(new Date(payment.createdAt))}</Descriptions.Item>
          {reversed && (
            <Descriptions.Item label={t('payments.fields.reversedAt')}>{payment.reversedAt === null ? '—' : dateTime.format(new Date(payment.reversedAt))}</Descriptions.Item>
          )}
          {reversed && (
            <Descriptions.Item label={t('payments.fields.reversalReason')} span={2}>
              <span style={{ whiteSpace: 'pre-wrap' }}>{payment.reversalReason ?? '—'}</span>
            </Descriptions.Item>
          )}
          <Descriptions.Item label={t('orders.fields.notes')} span={2}>
            <span style={{ whiteSpace: 'pre-wrap' }}>{payment.notes ?? '—'}</span>
          </Descriptions.Item>
        </Descriptions>
        {!reversed && can('Payments.Reverse') && <ReverseAction payment={payment} reload={reload} />}
      </Card>

      <Card title={t('payments.details.allocations')}>
        <Table<PaymentAllocation>
          rowKey="invoiceId"
          size="small"
          pagination={false}
          dataSource={[...payment.allocations]}
          columns={[
            {
              key: 'invoice',
              title: t('payments.fields.invoice'),
              render: (_, allocation) => (canOpenInvoices ? <Link to={`/invoices/${allocation.invoiceId}`}>{allocation.invoiceNumber}</Link> : allocation.invoiceNumber),
            },
            {
              key: 'amount',
              title: t('payments.fields.allocation'),
              align: 'right',
              render: (_, allocation) => <PriceValue value={allocation.amount} currency={payment.currency} />,
            },
          ]}
        />
        {reversed && (
          <Typography.Paragraph type="secondary" style={{ marginTop: 12, marginBottom: 0 }}>
            {t('payments.details.reversedAllocations')}
          </Typography.Paragraph>
        )}
      </Card>
    </Space>
  );
}

/**
 * The reversal: a confirmation with a mandatory reason, sent with the version shown. Not idempotent
 * and never retried automatically: after any failure the payment is fetched again (a repeat of a
 * reversal that was saved answers 409, and the reloaded payment shows it as reversed).
 */
function ReverseAction({ payment, reload }: { payment: Payment; reload: () => void }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const reverse = useReversePaymentMutation(payment.id);
  const [open, setOpen] = useState(false);
  const [reason, setReason] = useState('');
  const [touched, setTouched] = useState(false);
  const [error, setError] = useState<unknown>(undefined);
  const blank = reason.trim().length === 0;
  const uncertain = error !== undefined && !(error instanceof ApiError && error.kind === 'http' && error.status !== undefined && error.status < 500);

  return (
    <Space orientation="vertical" size={8} style={{ width: '100%', marginTop: 16 }}>
      <Button danger disabled={reverse.isPending} onClick={() => setOpen(true)}>
        {t('payments.reverse.action')}
      </Button>
      {error !== undefined && (
        <Alert
          type="error"
          showIcon
          role="alert"
          title={describePaymentError(error, t)}
          description={uncertain ? t('payments.reverse.uncertain') : undefined}
          action={
            <Button
              size="small"
              onClick={() => {
                setError(undefined);
                reload();
              }}
            >
              {t('common.reload')}
            </Button>
          }
        />
      )}
      {open && (
        <Modal
          open
          title={t('payments.reverse.title')}
          okText={t('payments.reverse.confirm')}
          okButtonProps={{ danger: true, loading: reverse.isPending, disabled: reverse.isPending }}
          cancelText={t('common.cancel')}
          onCancel={() => setOpen(false)}
          onOk={() => {
            setTouched(true);
            if (blank || reverse.isPending) {
              return;
            }

            setError(undefined);
            reverse.mutate(
              { reason: reason.trim(), version: payment.version },
              {
                onSuccess: () => {
                  setOpen(false);
                  void message.success(t('payments.reverse.done'));
                },
                onError: (failure) => {
                  setOpen(false);
                  setError(failure);
                },
              },
            );
          }}
        >
          <Typography.Paragraph>{t('payments.reverse.explain')}</Typography.Paragraph>
          <Form layout="vertical" component={false}>
            <Form.Item
              label={t('payments.reverse.reason')}
              htmlFor="payment-reverse-reason"
              required
              validateStatus={touched && blank ? 'error' : undefined}
              help={touched && blank ? t('orders.validation.reason') : undefined}
              extra={t('orders.lifecycle.reasonPrivacy')}
            >
              <Input.TextArea id="payment-reverse-reason" rows={3} value={reason} maxLength={maxReasonLength} showCount onChange={(event) => setReason(event.target.value)} />
            </Form.Item>
          </Form>
        </Modal>
      )}
    </Space>
  );
}
