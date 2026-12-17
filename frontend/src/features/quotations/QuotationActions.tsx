import { FilePdfOutlined } from '@ant-design/icons';
import { Alert, App, Button, Form, Input, Modal, Space, Typography } from 'antd';
import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { isAbortError } from '../../shared/api/apiError';
import { useCan } from '../auth/AuthProvider';
import { saveBlob } from '../orders/attachmentsApi';
import { describeQuotationError, isConflict, isPdfPending, needsRefresh } from './quotationErrors';
import { canCancel, canConvert, canIssue, hasPdf, maxReasonLength } from './quotationRules';
import {
  pdfFileName,
  useCancelQuotationMutation,
  useConvertQuotationMutation,
  useIssueQuotationMutation,
  useQuotationPdfDownload,
  type Quotation,
} from './quotationsApi';
import { useKeyedAttempt } from './useKeyedAttempt';

type Dialog = 'issue' | 'cancel' | 'convert' | undefined;

/**
 * The actions of a quotation (T20/T21 endpoints): issue, cancel, convert into an order and download the
 * PDF, only where its state and the user's permissions allow them. Requests carry the version shown;
 * issue and convert also an Idempotency-Key that survives an uncertain outcome (explicit retry only).
 * A conflict is explained and offers a reload, never a replay.
 */
export function QuotationActions({ quotation, onReload }: { quotation: Quotation; onReload: () => Promise<Quotation | undefined> }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const can = useCan();
  const issueMutation = useIssueQuotationMutation(quotation.id);
  const convertMutation = useConvertQuotationMutation(quotation.id);
  const cancel = useCancelQuotationMutation(quotation.id);
  const issue = useKeyedAttempt(issueMutation);
  const convert = useKeyedAttempt(convertMutation);
  const [dialog, setDialog] = useState<Dialog>(undefined);
  const [error, setError] = useState<unknown>(undefined);
  const busy = issue.pending || convert.pending || cancel.isPending;

  const showIssue = canIssue(quotation, can);
  const showCancel = canCancel(quotation, can);
  const showConvert = canConvert(quotation, can);
  const showPdf = hasPdf(quotation) && can('Prices.View');

  const fail = (failure: unknown) => {
    setDialog(undefined);
    setError(failure);
    if (needsRefresh(failure)) {
      void onReload();
    }
  };

  /** A reload that shows the effect of an unresolved attempt settles it (no retry is needed then). */
  const reloadAndSettle = async () => {
    const fresh = await onReload();
    if (fresh !== undefined && fresh.status !== 'Draft') {
      issue.settle();
    }

    if (fresh?.convertedOrder !== undefined && fresh.convertedOrder !== null) {
      convert.settle();
    }
  };

  const issued = (saved: Quotation) => {
    setDialog(undefined);
    setError(undefined);
    void message.success(t('quotations.issue.done', { number: saved.number ?? '' }));
  };

  const converted = (order: { number: string }) => {
    setDialog(undefined);
    setError(undefined);
    void message.success(t('quotations.convert.done', { number: order.number }));
    void onReload();
  };

  const startIssue = () => {
    setError(undefined);
    issue.start(quotation.version, issued, fail);
  };

  const startConvert = () => {
    setError(undefined);
    convert.start(quotation.version, converted, fail);
  };

  if (!showIssue && !showCancel && !showConvert && !showPdf && error === undefined && !issue.unresolved && !convert.unresolved) {
    return null;
  }

  return (
    <Space orientation="vertical" size={8} style={{ width: '100%' }}>
      <Space wrap role="group" aria-label={t('quotations.actions')}>
        {showIssue && (
          <Button type="primary" disabled={busy || issue.unresolved} onClick={() => setDialog('issue')}>
            {t('quotations.issue.action')}
          </Button>
        )}
        {showConvert && (
          <Button type="primary" ghost disabled={busy || convert.unresolved} onClick={() => setDialog('convert')}>
            {t('quotations.convert.action')}
          </Button>
        )}
        {showPdf && <PdfButton quotation={quotation} />}
        {showCancel && (
          <Button danger disabled={busy || issue.unresolved || convert.unresolved} onClick={() => setDialog('cancel')}>
            {t('quotations.cancel.action')}
          </Button>
        )}
      </Space>

      {issue.unresolved && (
        <UnresolvedAttempt
          title={t('quotations.issue.uncertainTitle')}
          description={t('quotations.issue.uncertainDescription')}
          error={issue.lastError}
          retryLabel={t('quotations.issue.retry')}
          pending={issue.pending}
          onRetry={() => issue.retry(issued, fail)}
          onReload={() => void reloadAndSettle()}
        />
      )}
      {convert.unresolved && (
        <UnresolvedAttempt
          title={t('quotations.convert.uncertainTitle')}
          description={t('quotations.convert.uncertainDescription')}
          error={convert.lastError}
          retryLabel={t('quotations.convert.retry')}
          pending={convert.pending}
          onRetry={() => convert.retry(converted, fail)}
          onReload={() => void reloadAndSettle()}
        />
      )}

      {error !== undefined && (
        <Alert
          type="error"
          showIcon
          role="alert"
          title={describeQuotationError(error, t)}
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
            ) : undefined
          }
        />
      )}

      {dialog === 'issue' && (
        <Modal
          open
          title={t('quotations.issue.title')}
          okText={t('quotations.issue.confirm')}
          okButtonProps={{ loading: issue.pending, disabled: issue.pending }}
          cancelText={t('common.cancel')}
          onCancel={() => setDialog(undefined)}
          onOk={startIssue}
        >
          <Typography.Paragraph>{t('quotations.issue.explain')}</Typography.Paragraph>
        </Modal>
      )}
      {dialog === 'convert' && (
        <Modal
          open
          title={t('quotations.convert.title')}
          okText={t('quotations.convert.confirm')}
          okButtonProps={{ loading: convert.pending, disabled: convert.pending }}
          cancelText={t('common.cancel')}
          onCancel={() => setDialog(undefined)}
          onOk={startConvert}
        >
          <Typography.Paragraph>{t('quotations.convert.explain')}</Typography.Paragraph>
        </Modal>
      )}
      {dialog === 'cancel' && (
        <CancelDialog
          pending={cancel.isPending}
          issued={quotation.status === 'Issued'}
          onCancel={() => setDialog(undefined)}
          onConfirm={(reason) =>
            cancel.mutate(
              { reason, version: quotation.version },
              {
                onSuccess: () => {
                  setDialog(undefined);
                  setError(undefined);
                  void message.success(t('quotations.cancel.done'));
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

function UnresolvedAttempt({
  title,
  description,
  error,
  retryLabel,
  pending,
  onRetry,
  onReload,
}: {
  title: string;
  description: string;
  error: unknown;
  retryLabel: string;
  pending: boolean;
  onRetry: () => void;
  onReload: () => void;
}) {
  const { t } = useTranslation();
  return (
    <Alert
      type="warning"
      showIcon
      role="alert"
      title={title}
      description={
        <Space orientation="vertical" size={4}>
          <span>{description}</span>
          {error !== undefined && <span>{describeQuotationError(error, t)}</span>}
        </Space>
      }
      action={
        <Space orientation="vertical" size={4}>
          <Button size="small" type="primary" loading={pending} disabled={pending} onClick={onRetry}>
            {retryLabel}
          </Button>
          <Button size="small" disabled={pending} onClick={onReload}>
            {t('quotations.reloadQuotation')}
          </Button>
        </Space>
      }
    />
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
      title={t('quotations.cancel.title')}
      okText={t('quotations.cancel.confirm')}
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
      <Typography.Paragraph>{t(issued ? 'quotations.cancel.explainIssued' : 'quotations.cancel.explainDraft')}</Typography.Paragraph>
      <Form layout="vertical" component={false}>
        <Form.Item
          label={t('orders.lifecycle.reason')}
          htmlFor="quotation-reason"
          required
          validateStatus={touched && blank ? 'error' : undefined}
          help={touched && blank ? t('orders.validation.reason') : undefined}
          extra={t('orders.lifecycle.reasonPrivacy')}
        >
          <Input.TextArea id="quotation-reason" rows={3} value={reason} maxLength={maxReasonLength} showCount onChange={(event) => setReason(event.target.value)} />
        </Form.Item>
      </Form>
    </Modal>
  );
}

/**
 * The original PDF through the authenticated API client, saved through a temporary object URL (revoked
 * right after; nothing is stored or previewed). A 503 `document_pdf_unavailable` is shown as "being
 * prepared" (not a failure of the quotation) and the retry is offered only after its Retry-After; there
 * is no automatic polling.
 */
function PdfButton({ quotation }: { quotation: Quotation }) {
  const { t } = useTranslation();
  const download = useQuotationPdfDownload();
  const [pending, setPending] = useState(false);
  const [error, setError] = useState<unknown>(undefined);
  const [waitUntil, setWaitUntil] = useState<number | undefined>(undefined);
  const abort = useRef<AbortController | undefined>(undefined);

  // Re-enables the button once the Retry-After has passed (one timer, no request).
  useEffect(() => {
    if (waitUntil === undefined) {
      return undefined;
    }

    const timer = setTimeout(() => setWaitUntil(undefined), Math.max(0, waitUntil - Date.now()));
    return () => clearTimeout(timer);
  }, [waitUntil]);

  useEffect(() => () => abort.current?.abort(), []);

  const run = async () => {
    abort.current?.abort();
    const controller = new AbortController();
    abort.current = controller;
    setPending(true);
    setError(undefined);
    try {
      const blob = await download(quotation.id, controller.signal);
      saveBlob(blob, pdfFileName(quotation.number));
    } catch (failure) {
      if (isAbortError(failure)) {
        return;
      }

      setError(failure);
      if (isPdfPending(failure)) {
        setWaitUntil(Date.now() + (failure.retryAfterSeconds ?? 30) * 1000);
      }
    } finally {
      if (abort.current === controller) {
        setPending(false);
      }
    }
  };

  const waiting = waitUntil !== undefined;
  return (
    <Space orientation="vertical" size={4}>
      <Button icon={<FilePdfOutlined />} loading={pending} disabled={pending || waiting} onClick={() => void run()}>
        {t('quotations.pdf.download')}
      </Button>
      {error !== undefined &&
        (isPdfPending(error) ? (
          <Alert type="info" showIcon role="status" title={t('quotations.pdf.preparing')} description={t(waiting ? 'quotations.pdf.wait' : 'quotations.pdf.tryAgain')} />
        ) : (
          <Alert type="error" showIcon role="alert" title={t('quotations.pdf.failed')} description={describeQuotationError(error, t)} />
        ))}
    </Space>
  );
}
