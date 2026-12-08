import { PlusOutlined } from '@ant-design/icons';
import { Alert, App, Button, Card, Flex, Form, Input, Modal, Popconfirm, Space, Switch, Table, Tag, Typography } from 'antd';
import { useEffect, useState } from 'react';
import { useForm } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../shared/api/apiError';
import { FormField } from '../../shared/forms/FormField';
import { applyServerErrors } from '../../shared/forms/serverErrors';
import { describeError } from '../../shared/ui/errorMessages';
import { ErrorState, LoadingState } from '../../shared/ui/States';
import { useCan } from '../auth/AuthProvider';
import { useDeleteDentistMutation, useDentistQuery, useDentistsQuery, useSaveDentistMutation, type Dentist } from './customersApi';

/**
 * The dentist contacts of one customer (D001). Contacts are created, edited, deactivated and deleted
 * only within their customer; they never move to another one. Change actions need Customers.Manage.
 */
export function DentistsSection({ customerId }: { customerId: string }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const canManage = useCan()('Customers.Manage');
  const dentists = useDentistsQuery(customerId);
  const remove = useDeleteDentistMutation(customerId);
  const [editing, setEditing] = useState<{ id: string | undefined } | undefined>(undefined);

  const onDelete = (dentist: Dentist) => {
    remove.mutate(dentist.id, { onSuccess: () => void message.success(t('customers.dentists.deleted')) });
  };

  return (
    <Card>
      <Flex justify="space-between" align="center" wrap gap={12} style={{ marginBottom: 8 }}>
        <Typography.Title level={3} style={{ margin: 0 }}>
          {t('customers.dentists.title')}
        </Typography.Title>
        {canManage && (
          <Button icon={<PlusOutlined />} onClick={() => setEditing({ id: undefined })}>
            {t('customers.dentists.create')}
          </Button>
        )}
      </Flex>
      <Typography.Paragraph type="secondary">{t('customers.dentists.help')}</Typography.Paragraph>
      {remove.isError && (
        <Alert style={{ marginBottom: 16 }} type="error" showIcon role="alert" closable title={describeError(remove.error, t)} onClose={() => remove.reset()} />
      )}
      {dentists.isError && dentists.data === undefined ? (
        <ErrorState error={dentists.error} onRetry={() => void dentists.refetch()} />
      ) : (
        <Table<Dentist>
          rowKey="id"
          size="small"
          loading={dentists.isFetching}
          dataSource={dentists.data ?? []}
          pagination={false}
          locale={{ emptyText: t('customers.dentists.empty') }}
          scroll={{ x: true }}
          columns={[
            { key: 'fullName', title: t('customers.dentists.fields.fullName'), dataIndex: 'fullName' },
            { key: 'phone', title: t('customers.dentists.fields.phone'), render: (_, dentist) => dentist.phone ?? '' },
            { key: 'email', title: t('customers.dentists.fields.email'), render: (_, dentist) => dentist.email ?? '' },
            {
              key: 'status',
              title: t('customers.dentists.fields.status'),
              render: (_, dentist) => <Tag color={dentist.isActive ? 'green' : 'default'}>{t(dentist.isActive ? 'customers.active' : 'customers.inactive')}</Tag>,
            },
            ...(canManage
              ? [
                  {
                    key: 'actions',
                    title: t('common.actions'),
                    render: (_: unknown, dentist: Dentist) => (
                      <Space size={0} wrap>
                        <Button type="link" onClick={() => setEditing({ id: dentist.id })} aria-label={t('customers.dentists.editFor', { name: dentist.fullName })}>
                          {t('common.edit')}
                        </Button>
                        <Popconfirm
                          title={t('customers.dentists.deleteConfirm', { name: dentist.fullName })}
                          okText={t('common.delete')}
                          cancelText={t('common.cancel')}
                          okButtonProps={{ danger: true }}
                          onConfirm={() => onDelete(dentist)}
                        >
                          <Button type="link" danger aria-label={t('customers.dentists.deleteFor', { name: dentist.fullName })}>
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
      {editing !== undefined && <DentistFormModal customerId={customerId} dentistId={editing.id} onClose={() => setEditing(undefined)} />}
    </Card>
  );
}

interface DentistForm {
  fullName: string;
  phone: string;
  email: string;
  isActive: boolean;
}

const emptyForm: DentistForm = { fullName: '', phone: '', email: '', isActive: true };

const optional = (value: string) => (value.trim().length > 0 ? value.trim() : null);

/** Adds a dentist contact to the customer, or edits one (always from its latest version). */
function DentistFormModal({ customerId, dentistId, onClose }: { customerId: string; dentistId: string | undefined; onClose: () => void }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const editing = dentistId !== undefined;
  const dentist = useDentistQuery(customerId, dentistId);
  const save = useSaveDentistMutation(customerId);
  const [formError, setFormError] = useState<unknown>(undefined);
  const { control, handleSubmit, reset, setError } = useForm<DentistForm>({ defaultValues: emptyForm });

  useEffect(() => {
    if (dentist.data !== undefined) {
      reset({ fullName: dentist.data.fullName, phone: dentist.data.phone ?? '', email: dentist.data.email ?? '', isActive: dentist.data.isActive });
    }
  }, [reset, dentist.data]);

  const onSubmit = (values: DentistForm) => {
    setFormError(undefined);
    const request = { fullName: values.fullName.trim(), phone: optional(values.phone), email: optional(values.email) };
    if (editing && dentist.data === undefined) {
      return;
    }

    save.mutate(
      { dentistId, request: dentist.data === undefined ? request : { ...request, isActive: values.isActive, version: dentist.data.version } },
      {
        onSuccess: () => {
          void message.success(t(editing ? 'customers.dentists.updated' : 'customers.dentists.created'));
          onClose();
        },
        onError: (error) => {
          const marked = applyServerErrors(error, setError, {
            fullName: t('validation.fullName'),
            phone: t('customers.validation.phone'),
            email: t('validation.email'),
          });
          if (!marked) {
            setFormError(error);
          }
        },
      },
    );
  };

  const reload = () => {
    setFormError(undefined);
    void dentist.refetch();
  };

  const conflict = formError instanceof ApiError && formError.code === 'concurrency_conflict';
  const loadFailed = editing && dentist.data === undefined && dentist.isError;

  return (
    <Modal
      open
      title={t(editing ? 'customers.dentists.editTitle' : 'customers.dentists.createTitle')}
      onCancel={onClose}
      footer={[
        <Button key="cancel" onClick={onClose}>
          {t('common.cancel')}
        </Button>,
        <Button key="save" type="primary" htmlType="submit" form="dentist-form" loading={save.isPending} disabled={editing && dentist.data === undefined}>
          {t('common.save')}
        </Button>,
      ]}
    >
      {loadFailed ? (
        <ErrorState error={dentist.error} onRetry={reload} />
      ) : editing && dentist.data === undefined ? (
        <LoadingState />
      ) : (
        <form id="dentist-form" noValidate onSubmit={(event) => void handleSubmit(onSubmit)(event)}>
          {formError !== undefined && (
            <Alert
              style={{ marginBottom: 16 }}
              type="error"
              showIcon
              role="alert"
              title={describeError(formError, t)}
              action={
                conflict ? (
                  <Button size="small" onClick={reload}>
                    {t('common.reload')}
                  </Button>
                ) : undefined
              }
            />
          )}
          <Form layout="vertical" component={false}>
            <FormField
              control={control}
              name="fullName"
              id="dentist-fullName"
              label={t('customers.dentists.fields.fullName')}
              rules={{ validate: (value) => value.trim().length > 0 || t('validation.required') }}
            >
              {(field) => <Input {...field} maxLength={200} autoComplete="off" />}
            </FormField>
            <FormField control={control} name="phone" id="dentist-phone" label={t('customers.dentists.fields.phone')}>
              {(field) => <Input {...field} maxLength={50} autoComplete="off" />}
            </FormField>
            <FormField control={control} name="email" id="dentist-email" label={t('customers.dentists.fields.email')}>
              {(field) => <Input {...field} type="email" maxLength={256} autoComplete="off" />}
            </FormField>
            {editing && (
              <FormField control={control} name="isActive" id="dentist-isActive" label={t('customers.dentists.fields.isActive')} extra={t('customers.dentists.isActiveHelp')}>
                {(field) => <Switch id={field.id} checked={field.value} onChange={field.onChange} />}
              </FormField>
            )}
          </Form>
        </form>
      )}
    </Modal>
  );
}
