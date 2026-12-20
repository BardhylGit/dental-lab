import { PlusOutlined } from '@ant-design/icons';
import { Alert, App, Button, Card, Form, Input, Modal, Popconfirm, Space, Switch, Table, Typography } from 'antd';
import { useState } from 'react';
import { useForm } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { FormField } from '../../shared/forms/FormField';
import { applyServerErrors } from '../../shared/forms/serverErrors';
import { ErrorState } from '../../shared/ui/States';
import { useCan } from '../auth/AuthProvider';
import { businessToday } from '../orders/orderDates';
import { useBatchesQuery, useDeleteBatchMutation, useSaveBatchMutation, type Material, type MaterialBatch } from './inventoryApi';
import { describeInventoryError, errorCode } from './inventoryErrors';
import { ActiveTag, ExpiryValue } from './InventoryShared';

const datePattern = /^\d{4}-\d{2}-\d{2}$/u;

/**
 * The lots of a batch-tracked material (Materials.View; added, changed and deleted with Materials.Manage).
 * Expired lots are marked, never blocked. A lot with movements is deactivated instead of deleted.
 */
export function MaterialBatchesCard({ material }: { material: Material }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const canManage = useCan()('Materials.Manage');
  const batches = useBatchesQuery(material.id, material.tracksBatches);
  const remove = useDeleteBatchMutation(material.id);
  const [editing, setEditing] = useState<MaterialBatch | 'new' | undefined>(undefined);
  const [error, setError] = useState<unknown>(undefined);
  const today = businessToday();

  if (!material.tracksBatches) {
    return (
      <Card title={t('inventory.batches.title')}>
        <Typography.Text type="secondary">{t('inventory.batches.notTracked')}</Typography.Text>
      </Card>
    );
  }

  const onDelete = (batch: MaterialBatch) => {
    setError(undefined);
    remove.mutate(batch.id, {
      onSuccess: () => void message.success(t('inventory.batches.deleted')),
      onError: (failure) => setError(failure),
    });
  };

  return (
    <Card
      title={t('inventory.batches.title')}
      extra={
        canManage && (
          <Button icon={<PlusOutlined />} onClick={() => setEditing('new')}>
            {t('inventory.batches.create')}
          </Button>
        )
      }
    >
      <Typography.Paragraph type="secondary">{t('inventory.batches.help')}</Typography.Paragraph>
      {error !== undefined && (
        <Alert style={{ marginBottom: 16 }} type="error" showIcon role="alert" closable title={describeInventoryError(error, t)} onClose={() => setError(undefined)} />
      )}
      {editing !== undefined && (
        <BatchModal
          materialId={material.id}
          batch={editing === 'new' ? undefined : editing}
          onClose={() => setEditing(undefined)}
          onReload={() => {
            setEditing(undefined);
            void batches.refetch();
          }}
        />
      )}
      {batches.isError && batches.data === undefined ? (
        <ErrorState error={batches.error} onRetry={() => void batches.refetch()} />
      ) : (
        <Table<MaterialBatch>
          rowKey="id"
          size="small"
          loading={batches.isFetching}
          dataSource={batches.data ?? []}
          pagination={false}
          locale={{ emptyText: t('inventory.batches.empty') }}
          columns={[
            { key: 'lot', title: t('inventory.batch.lotNumber'), dataIndex: 'lotNumber' },
            { key: 'expiry', title: t('inventory.batch.expiryDate'), render: (_, batch) => <ExpiryValue expiryDate={batch.expiryDate} today={today} /> },
            { key: 'status', title: t('inventory.batch.status'), render: (_, batch) => <ActiveTag active={batch.isActive} /> },
            ...(canManage
              ? [
                  {
                    key: 'actions',
                    title: t('common.actions'),
                    render: (_: unknown, batch: MaterialBatch) => (
                      <Space size={0} wrap>
                        <Button type="link" onClick={() => setEditing(batch)} aria-label={t('inventory.batches.editFor', { lot: batch.lotNumber })}>
                          {t('inventory.batches.edit')}
                        </Button>
                        <Popconfirm
                          title={t('inventory.batches.deleteConfirm', { lot: batch.lotNumber })}
                          okText={t('common.delete')}
                          cancelText={t('common.cancel')}
                          okButtonProps={{ danger: true }}
                          onConfirm={() => onDelete(batch)}
                        >
                          <Button type="link" danger aria-label={t('inventory.batches.deleteFor', { lot: batch.lotNumber })}>
                            {t('common.delete')}
                          </Button>
                        </Popconfirm>
                      </Space>
                    ),
                  },
                ]
              : []),
          ]}
        />
      )}
    </Card>
  );
}

interface BatchForm {
  lotNumber: string;
  expiryDate: string;
  isActive: boolean;
}

function BatchModal({ materialId, batch, onClose, onReload }: { materialId: string; batch: MaterialBatch | undefined; onClose: () => void; onReload: () => void }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const save = useSaveBatchMutation(materialId);
  const [formError, setFormError] = useState<unknown>(undefined);
  const { control, handleSubmit, setError } = useForm<BatchForm>({
    defaultValues: { lotNumber: batch?.lotNumber ?? '', expiryDate: batch?.expiryDate ?? '', isActive: batch?.isActive ?? true },
  });

  const onSubmit = (values: BatchForm) => {
    setFormError(undefined);
    const expiryDate = values.expiryDate.trim().length === 0 ? null : values.expiryDate;
    save.mutate(
      {
        id: batch?.id,
        request: { lotNumber: values.lotNumber.trim(), expiryDate, ...(batch === undefined ? {} : { isActive: values.isActive, version: batch.version }) },
      },
      {
        onSuccess: () => {
          void message.success(t(batch === undefined ? 'inventory.batches.created' : 'inventory.batches.saved'));
          onClose();
        },
        onError: (error) => {
          if (errorCode(error) === 'batch_lot_taken') {
            setError('lotNumber', { type: 'server', message: t('inventory.errors.batchLotTaken') }, { shouldFocus: true });
            return;
          }

          if (!applyServerErrors(error, setError, { lotNumber: t('inventory.validation.lotNumber'), expiryDate: t('inventory.validation.expiryDate') })) {
            setFormError(error);
          }
        },
      },
    );
  };

  return (
    <Modal
      open
      title={batch === undefined ? t('inventory.batches.createTitle') : t('inventory.batches.editTitle', { lot: batch.lotNumber })}
      onCancel={onClose}
      okText={t('common.save')}
      cancelText={t('common.cancel')}
      confirmLoading={save.isPending}
      onOk={() => void handleSubmit(onSubmit)()}
    >
      {formError !== undefined && (
        <Alert
          style={{ marginBottom: 16 }}
          type="error"
          showIcon
          role="alert"
          title={describeInventoryError(formError, t)}
          action={
            errorCode(formError) === 'concurrency_conflict' ? (
              <Button size="small" onClick={onReload}>
                {t('common.reload')}
              </Button>
            ) : undefined
          }
        />
      )}
      <Form layout="vertical" component={false}>
        <FormField
          control={control}
          name="lotNumber"
          id="batch-lotNumber"
          label={t('inventory.batch.lotNumber')}
          rules={{ validate: (value) => (value.trim().length > 0 && value.trim().length <= 50) || t('inventory.validation.lotNumber') }}
        >
          {(field) => <Input {...field} maxLength={50} autoComplete="off" />}
        </FormField>
        <FormField
          control={control}
          name="expiryDate"
          id="batch-expiryDate"
          label={t('inventory.batch.expiryDate')}
          rules={{ validate: (value) => value.trim().length === 0 || datePattern.test(value) || t('inventory.validation.expiryDate') }}
        >
          {(field) => <Input {...field} type="date" />}
        </FormField>
        {batch !== undefined && (
          <FormField control={control} name="isActive" id="batch-isActive" label={t('inventory.materials.fields.isActive')}>
            {(field) => <Switch id={field.id} checked={field.value} onChange={field.onChange} />}
          </FormField>
        )}
      </Form>
    </Modal>
  );
}
