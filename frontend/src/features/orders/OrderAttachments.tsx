import { DeleteOutlined, DownloadOutlined, EyeOutlined, FileImageOutlined, FileOutlined, FilePdfOutlined, UploadOutlined } from '@ant-design/icons';
import { Alert, App, Button, Card, Modal, Popconfirm, Space, Table, Typography, Upload } from 'antd';
import type { TFunction } from 'i18next';
import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { ErrorState, LoadingState } from '../../shared/ui/States';
import { describeError } from '../../shared/ui/errorMessages';
import { useCan } from '../auth/AuthProvider';
import {
  allowedExtensions,
  hasAllowedExtension,
  isPreviewable,
  saveBlob,
  useAttachmentDownload,
  useAttachmentsQuery,
  useRemoveAttachmentMutation,
  useUploadAttachmentMutation,
  type Attachment,
} from './attachmentsApi';
import { allowsEdits } from './lifecycle';
import { needsRefresh } from './orderErrors';
import type { Order } from './ordersApi';

const uploadedAt = new Intl.DateTimeFormat('sq-AL', { dateStyle: 'short', timeStyle: 'short' });
const sizeNumber = new Intl.NumberFormat('sq-AL', { maximumFractionDigits: 1 });

export function formatSize(bytes: number, t: TFunction): string {
  if (bytes < 1024) {
    return t('orders.attachments.size.bytes', { value: sizeNumber.format(bytes) });
  }

  if (bytes < 1024 * 1024) {
    return t('orders.attachments.size.kilobytes', { value: sizeNumber.format(bytes / 1024) });
  }

  return t('orders.attachments.size.megabytes', { value: sizeNumber.format(bytes / (1024 * 1024)) });
}

function FormatIcon({ attachment }: { attachment: Attachment }) {
  if (isPreviewable(attachment)) {
    return <FileImageOutlined aria-hidden />;
  }

  return attachment.format === 'Pdf' ? <FilePdfOutlined aria-hidden /> : <FileOutlined aria-hidden />;
}

/**
 * The order's attachments (T18), shown with Attachments.View: name, type, size, date and uploader,
 * downloads through the authenticated endpoint, and a preview of validated images only (3D scans are
 * download-only; there is no 3D viewer). Upload and removal need Attachments.Manage and an order that
 * isn't cancelled. The upload shows a loading state: the fetch-based API client has no upload progress.
 */
export function OrderAttachments({ order, onOrderChanged }: { order: Order; onOrderChanged: () => void }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const can = useCan();
  const attachments = useAttachmentsQuery(order.id);
  const upload = useUploadAttachmentMutation(order.id);
  const remove = useRemoveAttachmentMutation(order.id);
  const download = useAttachmentDownload(order.id);
  const [downloading, setDownloading] = useState<string | undefined>(undefined);
  const [preview, setPreview] = useState<Attachment | undefined>(undefined);
  const editable = allowsEdits(order.status);
  const canManage = can('Attachments.Manage') && editable;

  const fail = (error: unknown, fallback: string) => {
    void message.error(`${fallback} ${describeError(error, t)}`.trim());
    if (needsRefresh(error)) {
      onOrderChanged();
    }
  };

  const send = (file: File) => {
    if (!hasAllowedExtension(file.name)) {
      void message.error(t('orders.attachments.typeNotAllowed'));
      return;
    }

    upload.mutate(file, {
      onSuccess: () => void message.success(t('orders.attachments.uploaded')),
      onError: (error) => fail(error, t('orders.attachments.uploadFailed')),
    });
  };

  const save = async (attachment: Attachment) => {
    setDownloading(attachment.id);
    try {
      saveBlob(await download(attachment), attachment.fileName);
    } catch (error) {
      fail(error, t('orders.attachments.downloadFailed'));
    } finally {
      setDownloading(undefined);
    }
  };

  const removeAttachment = (attachment: Attachment) =>
    remove.mutateAsync(attachment.id).then(
      () => void message.success(t('orders.attachments.removed')),
      (error: unknown) => fail(error, ''),
    );

  return (
    <Card
      title={t('orders.attachments.title')}
      extra={
        canManage && (
          <Upload
            accept={allowedExtensions.join(',')}
            multiple={false}
            showUploadList={false}
            disabled={upload.isPending}
            beforeUpload={(file) => {
              send(file);
              // The file is sent by the API client, never by the Upload component itself.
              return false;
            }}
          >
            <Button icon={<UploadOutlined />} loading={upload.isPending}>
              {upload.isPending ? t('orders.attachments.uploading') : t('orders.attachments.upload')}
            </Button>
          </Upload>
        )
      }
    >
      <Space orientation="vertical" size={12} style={{ width: '100%' }}>
        {canManage && <Typography.Text type="secondary">{t('orders.attachments.allowed')}</Typography.Text>}
        {!editable && <Alert type="info" showIcon title={t('orders.attachments.cancelledHint')} />}
        {attachments.isError ? (
          <ErrorState error={attachments.error} onRetry={() => void attachments.refetch()} />
        ) : attachments.data === undefined ? (
          <LoadingState />
        ) : attachments.data.length === 0 ? (
          <Typography.Text type="secondary">{t('orders.attachments.empty')}</Typography.Text>
        ) : (
          <Table<Attachment>
            rowKey="id"
            size="small"
            pagination={false}
            scroll={{ x: true }}
            dataSource={attachments.data}
            columns={[
              {
                key: 'name',
                title: t('orders.attachments.columns.name'),
                render: (_, attachment) => (
                  <Space size={8}>
                    <FormatIcon attachment={attachment} />
                    <span style={{ wordBreak: 'break-all' }}>{attachment.fileName}</span>
                  </Space>
                ),
              },
              { key: 'type', title: t('orders.attachments.columns.type'), render: (_, attachment) => t(`orders.attachments.formats.${attachment.format}`) },
              { key: 'size', title: t('orders.attachments.columns.size'), align: 'right', render: (_, attachment) => formatSize(attachment.sizeBytes, t) },
              {
                key: 'uploadedAt',
                title: t('orders.attachments.columns.uploadedAt'),
                render: (_, attachment) => <span style={{ whiteSpace: 'nowrap' }}>{uploadedAt.format(new Date(attachment.uploadedAt))}</span>,
              },
              { key: 'uploadedBy', title: t('orders.attachments.columns.uploadedBy'), render: (_, attachment) => attachment.uploadedBy?.fullName ?? '—' },
              {
                key: 'actions',
                title: t('orders.attachments.columns.actions'),
                render: (_, attachment) => (
                  <Space size={4} wrap>
                    <Button
                      size="small"
                      icon={<DownloadOutlined />}
                      loading={downloading === attachment.id}
                      aria-label={`${t('orders.attachments.download')} ${attachment.fileName}`}
                      onClick={() => void save(attachment)}
                    >
                      {t('orders.attachments.download')}
                    </Button>
                    {isPreviewable(attachment) && (
                      <Button size="small" icon={<EyeOutlined />} aria-label={`${t('orders.attachments.preview')} ${attachment.fileName}`} onClick={() => setPreview(attachment)}>
                        {t('orders.attachments.preview')}
                      </Button>
                    )}
                    {canManage && (
                      <Popconfirm
                        title={t('orders.attachments.removeTitle')}
                        description={t('orders.attachments.removeWarning')}
                        okText={t('orders.attachments.remove')}
                        okButtonProps={{ danger: true }}
                        cancelText={t('common.cancel')}
                        onConfirm={() => void removeAttachment(attachment)}
                      >
                        <Button size="small" danger icon={<DeleteOutlined />} aria-label={`${t('orders.attachments.remove')} ${attachment.fileName}`}>
                          {t('orders.attachments.remove')}
                        </Button>
                      </Popconfirm>
                    )}
                  </Space>
                ),
              },
            ]}
          />
        )}
      </Space>
      {preview !== undefined && <ImagePreview attachment={preview} load={download} onClose={() => setPreview(undefined)} />}
    </Card>
  );
}

/** A validated image from the authenticated download, shown through an object URL revoked on close. */
function ImagePreview({ attachment, load, onClose }: { attachment: Attachment; load: (attachment: Attachment, signal?: AbortSignal) => Promise<Blob>; onClose: () => void }) {
  const { t } = useTranslation();
  const [url, setUrl] = useState<string | undefined>(undefined);
  const [error, setError] = useState<unknown>(undefined);

  useEffect(() => {
    const controller = new AbortController();
    let created: string | undefined;
    load(attachment, controller.signal).then(
      (blob) => {
        created = URL.createObjectURL(blob);
        setUrl(created);
      },
      (failure: unknown) => {
        if (!controller.signal.aborted) {
          setError(failure);
        }
      },
    );
    return () => {
      controller.abort();
      if (created !== undefined) {
        URL.revokeObjectURL(created);
      }
    };
  }, [attachment, load]);

  return (
    <Modal open title={t('orders.attachments.previewTitle', { name: attachment.fileName })} onCancel={onClose} footer={<Button onClick={onClose}>{t('orders.attachments.close')}</Button>} width={720}>
      {error !== undefined ? (
        <Alert type="error" showIcon title={`${t('orders.attachments.downloadFailed')} ${describeError(error, t)}`} />
      ) : url === undefined ? (
        <LoadingState />
      ) : (
        <img src={url} alt={t('orders.attachments.previewAlt', { name: attachment.fileName })} style={{ maxWidth: '100%', display: 'block', margin: '0 auto' }} />
      )}
    </Modal>
  );
}
