import { Alert, App, Button, Descriptions, Form, Input, Modal, Space, Typography } from 'antd';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { useCan } from '../auth/AuthProvider';
import '../payments/translations';
import { PriceValue } from '../catalog/PriceValue';
import { DocumentPdfButton } from '../quotations/DocumentPdfButton';
import { hasPdf } from '../quotations/quotationRules';
import { useKeyedAttempt } from '../quotations/useKeyedAttempt';
import { describeInvoiceError, hasActivePayments, isBillingDataChanged, isConflict, needsRefresh } from './invoiceErrors';
import { canCancel, canIssue, canRefreshOrders, maxReasonLength } from './invoiceRules';
import {
  invoicePdfFileName,
  useCancelInvoiceMutation,
  useInvoicePdfDownload,
  useIssueInvoiceMutation,
  useReplaceInvoiceOrdersMutation,
  type Invoice,
} from './invoicesApi';

type Dialog = 'issue' | 'cancel' | 'refresh' | undefined;

/**
 * The actions of an invoice (T23/T24 endpoints): issue, refresh the orders of an order draft, cancel and
 * download the PDF, only where its state and the user's permissions allow them. Requests carry the
 * version shown; issuing also an Idempotency-Key that survives an uncertain outcome (explicit retry only).
 * A conflict is explained and offers a reload, never a replay. After `invoice_billing_data_changed` the
 * draft is never refreshed or issued automatically: the operator refreshes the orders explicitly, reviews
 * the new lines and total, and issues again as a new attempt.
 */
export function InvoiceActions({ invoice, onReload }: { invoice: Invoice; onReload: () => Promise<Invoice | undefined> }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const can = useCan();
  const issueMutation = useIssueInvoiceMutation(invoice.id);
  const cancel = useCancelInvoiceMutation(invoice.id);
  const refresh = useReplaceInvoiceOrdersMutation(invoice.id);
  const issue = useKeyedAttempt(issueMutation);
  const [dialog, setDialog] = useState<Dialog>(undefined);
  const [error, setError] = useState<unknown>(undefined);
  const busy = issue.pending || cancel.isPending || refresh.isPending;

  const showIssue = canIssue(invoice, can);
  const showRefresh = canRefreshOrders(invoice, can);
  const showCancel = canCancel(invoice, can);
  const showPdf = hasPdf(invoice) && can('Prices.View');
  const billingChanged = isBillingDataChanged(error);

  const fail = (failure: unknown) => {
    setDialog(undefined);
    setError(failure);
    if (needsRefresh(failure)) {
      void onReload();
    }
  };

  /** A reload that shows the effect of an unresolved issue (no longer a draft) settles it. */
  const reloadAndSettle = async () => {
    const fresh = await onReload();
    if (fresh !== undefined && fresh.status !== 'Draft') {
      issue.settle();
    }
  };

  const issued = (saved: Invoice) => {
    setDialog(undefined);
    setError(undefined);
    void message.success(t('invoices.issue.done', { number: saved.number ?? '' }));
  };

  if (!showIssue && !showRefresh && !showCancel && !showPdf && error === undefined && !issue.unresolved) {
    return null;
  }

  return (
    <Space orientation="vertical" size={8} style={{ width: '100%' }}>
      <Space wrap align="start" role="group" aria-label={t('invoices.actions')}>
        {showIssue && (
          <Button type="primary" disabled={busy || issue.unresolved} onClick={() => setDialog('issue')}>
            {t('invoices.issue.action')}
          </Button>
        )}
        {showRefresh && (
          <Button disabled={busy || issue.unresolved} onClick={() => setDialog('refresh')}>
            {t('invoices.refresh.action')}
          </Button>
        )}
        {showPdf && (
          <InvoicePdfButton invoice={invoice} />
        )}
        {showCancel && (
          <Button danger disabled={busy || issue.unresolved} onClick={() => setDialog('cancel')}>
            {t('invoices.cancel.action')}
          </Button>
        )}
      </Space>

      {issue.unresolved && (
        <Alert
          type="warning"
          showIcon
          role="alert"
          title={t('invoices.issue.uncertainTitle')}
          description={
            <Space orientation="vertical" size={4}>
              <span>{t('invoices.issue.uncertainDescription')}</span>
              {issue.lastError !== undefined && <span>{describeInvoiceError(issue.lastError, t)}</span>}
            </Space>
          }
          action={
            <Space orientation="vertical" size={4}>
              <Button size="small" type="primary" loading={issue.pending} disabled={issue.pending} onClick={() => issue.retry(issued, fail)}>
                {t('invoices.issue.retry')}
              </Button>
              <Button size="small" disabled={issue.pending} onClick={() => void reloadAndSettle()}>
                {t('invoices.reloadInvoice')}
              </Button>
            </Space>
          }
        />
      )}

      {error !== undefined && (
        <Alert
          type="error"
          showIcon
          role="alert"
          title={describeInvoiceError(error, t)}
          description={
            billingChanged ? (
              t(showRefresh ? 'invoices.refresh.explainConflict' : 'invoices.refresh.needsPermission')
            ) : hasActivePayments(error) && can('Payments.View') && invoice.number !== null ? (
              <Link to={`/payments?${new URLSearchParams({ invoiceId: invoice.id, invoiceNumber: invoice.number }).toString()}`}>{t('payments.invoice.history')}</Link>
            ) : undefined
          }
          action={
            isConflict(error) ? (
              <Button
                size="small"
                onClick={() => {
                  setError(undefined);
                  void onReload();
                }}
              >
                {t('common.reload')}
              </Button>
            ) : billingChanged && showRefresh ? (
              <Button size="small" type="primary" disabled={busy} onClick={() => setDialog('refresh')}>
                {t('invoices.refresh.action')}
              </Button>
            ) : undefined
          }
        />
      )}

      {dialog === 'issue' && (
        <Modal
          open
          title={t('invoices.issue.title')}
          okText={t('invoices.issue.confirm')}
          okButtonProps={{ loading: issue.pending, disabled: issue.pending }}
          cancelText={t('common.cancel')}
          onCancel={() => setDialog(undefined)}
          onOk={() => {
            setError(undefined);
            issue.start(invoice.version, issued, fail);
          }}
        >
          <Typography.Paragraph>{t('invoices.issue.explain')}</Typography.Paragraph>
          <Descriptions column={1} size="small">
            <Descriptions.Item label={t('invoices.fields.customer')}>{invoice.customer.name}</Descriptions.Item>
            {invoice.kind === 'Orders' && <Descriptions.Item label={t('invoices.fields.orderCount')}>{invoice.orders.length}</Descriptions.Item>}
            <Descriptions.Item label={t('invoices.fields.total')}>
              <PriceValue value={invoice.total} currency={invoice.currency} />
            </Descriptions.Item>
          </Descriptions>
        </Modal>
      )}
      {dialog === 'refresh' && (
        <Modal
          open
          title={t('invoices.refresh.title')}
          okText={t('invoices.refresh.confirm')}
          okButtonProps={{ loading: refresh.isPending, disabled: refresh.isPending }}
          cancelText={t('common.cancel')}
          onCancel={() => setDialog(undefined)}
          onOk={() =>
            refresh.mutate(
              { orderIds: invoice.orders.map((order) => order.id), version: invoice.version },
              {
                onSuccess: () => {
                  setDialog(undefined);
                  setError(undefined);
                  void message.success(t('invoices.refresh.done'));
                },
                onError: fail,
              },
            )
          }
        >
          <Typography.Paragraph>{t('invoices.refresh.explain')}</Typography.Paragraph>
        </Modal>
      )}
      {dialog === 'cancel' && (
        <CancelDialog
          pending={cancel.isPending}
          issued={invoice.status === 'Issued'}
          onCancel={() => setDialog(undefined)}
          onConfirm={(reason) =>
            cancel.mutate(
              { reason, version: invoice.version },
              {
                onSuccess: (saved) => {
                  setDialog(undefined);
                  setError(undefined);
                  void message.success(t(saved.kind === 'Orders' && invoice.status === 'Issued' ? 'invoices.cancel.doneReleased' : 'invoices.cancel.done'));
                },
                onError: fail,
              },
            )
          }
        />
      )}
    </Space>
  );
}

/** Confirmation with a mandatory reason (≤ 500 characters) that must not contain patient data. */
function CancelDialog({ pending, issued, onCancel, onConfirm }: { pending: boolean; issued: boolean; onCancel: () => void; onConfirm: (reason: string) => void }) {
  const { t } = useTranslation();
  const [reason, setReason] = useState('');
  const [touched, setTouched] = useState(false);
  const blank = reason.trim().length === 0;

  return (
    <Modal
      open
      title={t('invoices.cancel.title')}
      okText={t('invoices.cancel.confirm')}
      okButtonProps={{ danger: true, loading: pending, disabled: pending }}
      cancelText={t('common.cancel')}
      onCancel={onCancel}
      onOk={() => {
        setTouched(true);
        if (!blank) {
          onConfirm(reason.trim());
        }
      }}
    >
      <Typography.Paragraph>{t(issued ? 'invoices.cancel.explainIssued' : 'invoices.cancel.explainDraft')}</Typography.Paragraph>
      <Form layout="vertical" component={false}>
        <Form.Item
          label={t('invoices.cancel.reason')}
          htmlFor="invoice-reason"
          required
          validateStatus={touched && blank ? 'error' : undefined}
          help={touched && blank ? t('orders.validation.reason') : undefined}
          extra={t('orders.lifecycle.reasonPrivacy')}
        >
          <Input.TextArea id="invoice-reason" rows={3} value={reason} maxLength={maxReasonLength} showCount onChange={(event) => setReason(event.target.value)} />
        </Form.Item>
      </Form>
    </Modal>
  );
}

/** The invoice's original PDF (shared download behaviour: Blob, Retry-After honoured, no polling). */
function InvoicePdfButton({ invoice }: { invoice: Invoice }) {
  const { t } = useTranslation();
  const download = useInvoicePdfDownload();
  return <DocumentPdfButton load={(signal) => download(invoice.id, signal)} fileName={invoicePdfFileName(invoice.number)} waitText={t('invoices.pdf.wait')} />;
}
