import { PlusOutlined } from '@ant-design/icons';
import { Alert, App, Button, Flex, Form, Input, Modal, Popconfirm, Select, Space, Switch, Table } from 'antd';
import { useState } from 'react';
import { useForm } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { FormField } from '../../shared/forms/FormField';
import { applyServerErrors } from '../../shared/forms/serverErrors';
import { ErrorState } from '../../shared/ui/States';
import { useCan } from '../auth/AuthProvider';
import { clean } from '../quotations/useNonIdempotentCreate';
import { useDeleteSupplierMutation, useSaveSupplierMutation, useSuppliersQuery, type Supplier, type SupplierListParams } from './inventoryApi';
import { describeInventoryError, errorCode } from './inventoryErrors';
import { ActiveTag, InventoryPage } from './InventoryShared';

type StatusFilter = 'all' | 'active' | 'inactive';

const defaultPageSize = 20;
const emailPattern = /^[^\s@]+@[^\s@]+$/u;

/**
 * `/inventory/suppliers` (Materials.View): the material suppliers. Created, changed and deleted with
 * Materials.Manage; a supplier linked to materials is deactivated instead of deleted.
 */
export function SuppliersPage() {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const canManage = useCan()('Materials.Manage');
  const [params, setParams] = useState<SupplierListParams>({ page: 1, pageSize: defaultPageSize, search: '', isActive: undefined });
  const suppliers = useSuppliersQuery(params);
  const remove = useDeleteSupplierMutation();
  const [editing, setEditing] = useState<Supplier | 'new' | undefined>(undefined);
  const [error, setError] = useState<unknown>(undefined);
  const status: StatusFilter = params.isActive === undefined ? 'all' : params.isActive ? 'active' : 'inactive';

  const onDelete = (supplier: Supplier) => {
    setError(undefined);
    remove.mutate(supplier.id, {
      onSuccess: () => void message.success(t('inventory.suppliers.deleted')),
      onError: (failure) => setError(failure),
    });
  };

  return (
    <InventoryPage
      title={t('inventory.suppliers.title')}
      actions={
        canManage && (
          <Button type="primary" icon={<PlusOutlined />} onClick={() => setEditing('new')}>
            {t('inventory.suppliers.create')}
          </Button>
        )
      }
    >
      {editing !== undefined && (
        <SupplierModal
          supplier={editing === 'new' ? undefined : editing}
          onClose={() => setEditing(undefined)}
          onReload={() => {
            setEditing(undefined);
            void suppliers.refetch();
          }}
        />
      )}
      <Flex wrap gap={12} style={{ marginBottom: 16 }}>
        <Input.Search
          aria-label={t('inventory.suppliers.search')}
          placeholder={t('inventory.suppliers.search')}
          allowClear
          style={{ maxWidth: 320 }}
          onSearch={(search) => setParams((current) => ({ ...current, page: 1, search }))}
        />
        <Select<StatusFilter>
          aria-label={t('inventory.suppliers.fields.status')}
          value={status}
          style={{ width: 170 }}
          onChange={(value) => setParams((current) => ({ ...current, page: 1, isActive: value === 'all' ? undefined : value === 'active' }))}
          options={[
            { value: 'all', label: t('inventory.filters.allStatuses') },
            { value: 'active', label: t('inventory.filters.active') },
            { value: 'inactive', label: t('inventory.filters.inactive') },
          ]}
        />
      </Flex>
      {error !== undefined && (
        <Alert style={{ marginBottom: 16 }} type="error" showIcon role="alert" closable title={describeInventoryError(error, t)} onClose={() => setError(undefined)} />
      )}
      {suppliers.isError && suppliers.data === undefined ? (
        <ErrorState error={suppliers.error} onRetry={() => void suppliers.refetch()} />
      ) : (
        <Table<Supplier>
          rowKey="id"
          size="middle"
          loading={suppliers.isFetching}
          dataSource={suppliers.data?.items ?? []}
          locale={{ emptyText: t('inventory.suppliers.empty') }}
          scroll={{ x: true }}
          pagination={{
            current: params.page,
            pageSize: params.pageSize,
            total: suppliers.data?.totalCount ?? 0,
            showSizeChanger: true,
            onChange: (page, pageSize) => setParams((current) => ({ ...current, page: pageSize === current.pageSize ? page : 1, pageSize })),
          }}
          columns={[
            { key: 'name', title: t('inventory.suppliers.fields.name'), dataIndex: 'name' },
            { key: 'phone', title: t('inventory.suppliers.fields.phoneColumn'), render: (_, supplier) => supplier.phone ?? '—' },
            { key: 'email', title: t('inventory.suppliers.fields.emailColumn'), render: (_, supplier) => supplier.email ?? '—' },
            { key: 'status', title: t('inventory.suppliers.fields.status'), render: (_, supplier) => <ActiveTag active={supplier.isActive} /> },
            ...(canManage
              ? [
                  {
                    key: 'actions',
                    title: t('common.actions'),
                    render: (_: unknown, supplier: Supplier) => (
                      <Space size={0} wrap>
                        <Button type="link" onClick={() => setEditing(supplier)} aria-label={t('inventory.suppliers.editFor', { name: supplier.name })}>
                          {t('common.edit')}
                        </Button>
                        <Popconfirm
                          title={t('inventory.suppliers.deleteConfirm', { name: supplier.name })}
                          okText={t('common.delete')}
                          cancelText={t('common.cancel')}
                          okButtonProps={{ danger: true }}
                          onConfirm={() => onDelete(supplier)}
                        >
                          <Button type="link" danger aria-label={t('inventory.suppliers.deleteFor', { name: supplier.name })}>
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
    </InventoryPage>
  );
}

interface SupplierForm {
  name: string;
  phone: string;
  email: string;
  address: string;
  isActive: boolean;
}

function SupplierModal({ supplier, onClose, onReload }: { supplier: Supplier | undefined; onClose: () => void; onReload: () => void }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const save = useSaveSupplierMutation();
  const [formError, setFormError] = useState<unknown>(undefined);
  const { control, handleSubmit, setError } = useForm<SupplierForm>({
    defaultValues: { name: supplier?.name ?? '', phone: supplier?.phone ?? '', email: supplier?.email ?? '', address: supplier?.address ?? '', isActive: supplier?.isActive ?? true },
  });

  const onSubmit = (values: SupplierForm) => {
    setFormError(undefined);
    save.mutate(
      {
        id: supplier?.id,
        request: {
          name: values.name.trim(),
          phone: clean(values.phone),
          email: clean(values.email),
          address: clean(values.address),
          ...(supplier === undefined ? {} : { isActive: values.isActive, version: supplier.version }),
        },
      },
      {
        onSuccess: () => {
          void message.success(t(supplier === undefined ? 'inventory.suppliers.created' : 'inventory.suppliers.saved'));
          onClose();
        },
        onError: (error) => {
          if (errorCode(error) === 'supplier_name_taken') {
            setError('name', { type: 'server', message: t('inventory.errors.supplierNameTaken') }, { shouldFocus: true });
            return;
          }

          const marked = applyServerErrors(error, setError, {
            name: t('inventory.validation.supplierName'),
            phone: t('inventory.validation.phone'),
            email: t('inventory.validation.email'),
            address: t('inventory.validation.address'),
          });
          if (!marked) {
            setFormError(error);
          }
        },
      },
    );
  };

  return (
    <Modal
      open
      title={supplier === undefined ? t('inventory.suppliers.createTitle') : t('inventory.suppliers.editTitle', { name: supplier.name })}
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
          name="name"
          id="supplier-name"
          label={t('inventory.suppliers.fields.name')}
          rules={{ validate: (value) => (value.trim().length > 0 && value.trim().length <= 200) || t('inventory.validation.supplierName') }}
        >
          {(field) => <Input {...field} maxLength={200} autoComplete="off" />}
        </FormField>
        <FormField control={control} name="phone" id="supplier-phone" label={t('inventory.suppliers.fields.phone')} rules={{ validate: (value) => value.trim().length <= 50 || t('inventory.validation.phone') }}>
          {(field) => <Input {...field} maxLength={50} autoComplete="off" />}
        </FormField>
        <FormField
          control={control}
          name="email"
          id="supplier-email"
          label={t('inventory.suppliers.fields.email')}
          rules={{ validate: (value) => value.trim().length === 0 || (value.trim().length <= 200 && emailPattern.test(value.trim())) || t('inventory.validation.email') }}
        >
          {(field) => <Input {...field} maxLength={200} autoComplete="off" />}
        </FormField>
        <FormField control={control} name="address" id="supplier-address" label={t('inventory.suppliers.fields.address')} rules={{ validate: (value) => value.trim().length <= 500 || t('inventory.validation.address') }}>
          {(field) => <Input.TextArea {...field} maxLength={500} rows={2} />}
        </FormField>
        {supplier !== undefined && (
          <FormField control={control} name="isActive" id="supplier-isActive" label={t('inventory.suppliers.fields.isActive')}>
            {(field) => <Switch id={field.id} checked={field.value} onChange={field.onChange} />}
          </FormField>
        )}
      </Form>
    </Modal>
  );
}
