import { FilePdfOutlined } from '@ant-design/icons';
import { Alert, Button, Space } from 'antd';
import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { isAbortError } from '../../shared/api/apiError';
import { describeError } from '../../shared/ui/errorMessages';
import { saveBlob } from '../orders/attachmentsApi';
import { isPdfPending } from './quotationErrors';

/** Seconds to wait before offering the download again when the server sent no usable Retry-After. */
const fallbackRetryAfterSeconds = 30;

/**
 * The original PDF of an issued document (quotation T22, invoice T25) through the authenticated API
 * client, saved through a temporary object URL (revoked right after; nothing is stored or previewed).
 * A 503 `document_pdf_unavailable` is shown as "being prepared" (not a failure of the document) and the
 * download is offered again only after its Retry-After; there is no automatic polling.
 */
export function DocumentPdfButton({ load, fileName, waitText }: { load: (signal: AbortSignal) => Promise<Blob>; fileName: string; waitText: string }) {
  const { t } = useTranslation();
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
      saveBlob(await load(controller.signal), fileName);
    } catch (failure) {
      if (isAbortError(failure)) {
        return;
      }

      setError(failure);
      if (isPdfPending(failure)) {
        setWaitUntil(Date.now() + (failure.retryAfterSeconds ?? fallbackRetryAfterSeconds) * 1000);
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
          <Alert type="info" showIcon role="status" title={t('quotations.pdf.preparing')} description={waiting ? waitText : t('quotations.pdf.tryAgain')} />
        ) : (
          <Alert type="error" showIcon role="alert" title={t('quotations.pdf.failed')} description={describeError(error, t)} />
        ))}
    </Space>
  );
}
