import { Alert, App, Button, Form, Input, Modal, Popconfirm, Space, Table, Typography } from 'antd';
import { useState } from 'react';
import { useForm } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { FormField } from '../../shared/forms/FormField';
import { applyServerErrors } from '../../shared/forms/serverErrors';
import { ErrorState } from '../../shared/ui/States';
import { useCan } from '../auth/AuthProvider';
import { useDeleteMaterialCategoryMutation, useMaterialCategoriesQuery, useSaveMaterialCategoryMutation, type MaterialCategory } from './inventoryApi';
import { describeInventoryError, errorCode } from './inventoryErrors';

/**
 * Material categories (optional grouping): listed with Materials.View; created, renamed and deleted with
 * Materials.Manage. A category with materials can't be deleted (`material_category_in_use`).
 */
export function MaterialCategoriesModal({ onClose }: { onClose: () => void }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const canManage = useCan()('Materials.Manage');
  const categories = useMaterialCategoriesQuery();
  const remove = useDeleteMaterialCategoryMutation();
  const [renaming, setRenaming] = useState<MaterialCategory | undefined>(undefined);
  const [error, setError] = useState<unknown>(undefined);

  const onDelete = (category: MaterialCategory) => {
    setError(undefined);
    remove.mutate(category.id, {
      onSuccess: () => void message.success(t('inventory.categories.deleted')),
      onError: (failure) => setError(failure),
    });
  };

  return (
    <Modal open title={t('inventory.categories.title')} onCancel={onClose} footer={<Button onClick={onClose}>{t('common.close')}</Button>} width={640}>
      <Typography.Paragraph type="secondary">{t('inventory.categories.help')}</Typography.Paragraph>
      {canManage && <CategoryNameForm key="create" category={undefined} onDone={() => undefined} onReload={() => void categories.refetch()} />}
      {error !== undefined && (
        <Alert style={{ marginBottom: 16 }} type="error" showIcon role="alert" closable title={describeInventoryError(error, t)} onClose={() => setError(undefined)} />
      )}
      {renaming !== undefined && (
        <CategoryNameForm
          key={renaming.id}
          category={renaming}
          onDone={() => setRenaming(undefined)}
          onReload={() => {
            setRenaming(undefined);
            void categories.refetch();
          }}
        />
      )}
      {categories.isError && categories.data === undefined ? (
        <ErrorState error={categories.error} onRetry={() => void categories.refetch()} />
      ) : (
        <Table<MaterialCategory>
          rowKey="id"
          size="small"
          loading={categories.isFetching}
          dataSource={categories.data ?? []}
          pagination={false}
          locale={{ emptyText: t('inventory.categories.empty') }}
          columns={[
            { key: 'name', title: t('inventory.categories.name'), dataIndex: 'name' },
            { key: 'materialCount', title: t('inventory.categories.materialCount'), dataIndex: 'materialCount' },
            ...(canManage
              ? [
                  {
                    key: 'actions',
                    title: t('common.actions'),
                    render: (_: unknown, category: MaterialCategory) => (
                      <Space size={0} wrap>
                        <Button type="link" onClick={() => setRenaming(category)} aria-label={t('inventory.categories.renameFor', { name: category.name })}>
                          {t('inventory.categories.rename')}
                        </Button>
                        <Popconfirm
                          title={t('inventory.categories.deleteConfirm', { name: category.name })}
                          okText={t('common.delete')}
                          cancelText={t('common.cancel')}
                          okButtonProps={{ danger: true }}
                          onConfirm={() => onDelete(category)}
                        >
                          <Button type="link" danger aria-label={t('inventory.categories.deleteFor', { name: category.name })}>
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
    </Modal>
  );
}

/** Creates a category (no `category`) or renames one, from the version the list showed. */
function CategoryNameForm({ category, onDone, onReload }: { category: MaterialCategory | undefined; onDone: () => void; onReload: () => void }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const save = useSaveMaterialCategoryMutation();
  const [formError, setFormError] = useState<unknown>(undefined);
  const { control, handleSubmit, reset, setError } = useForm<{ name: string }>({ defaultValues: { name: category?.name ?? '' } });
  const renaming = category !== undefined;
  const id = renaming ? `material-category-rename-${category.id}` : 'material-category-create';

  const onSubmit = ({ name }: { name: string }) => {
    setFormError(undefined);
    save.mutate(
      { id: category?.id, name: name.trim(), ...(renaming ? { version: category.version } : {}) },
      {
        onSuccess: () => {
          void message.success(t(renaming ? 'inventory.categories.renamed' : 'inventory.categories.created'));
          reset({ name: '' });
          onDone();
        },
        onError: (error) => {
          if (errorCode(error) === 'material_category_name_taken') {
            setError('name', { type: 'server', message: t('inventory.errors.categoryNameTaken') }, { shouldFocus: true });
            return;
          }

          if (!applyServerErrors(error, setError, { name: t('inventory.validation.categoryName') })) {
            setFormError(error);
          }
        },
      },
    );
  };

  return (
    <form noValidate onSubmit={(event) => void handleSubmit(onSubmit)(event)} style={{ marginBottom: 16 }}>
      {formError !== undefined && (
        <Alert
          style={{ marginBottom: 8 }}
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
          id={id}
          label={renaming ? t('inventory.categories.renameLabel', { name: category.name }) : t('inventory.categories.newLabel')}
          rules={{ validate: (value) => value.trim().length > 0 || t('validation.required') }}
        >
          {(field) => <Input {...field} maxLength={100} autoComplete="off" />}
        </FormField>
      </Form>
      <Space>
        <Button type="primary" htmlType="submit" loading={save.isPending}>
          {renaming ? t('common.save') : t('inventory.categories.create')}
        </Button>
        {renaming && <Button onClick={onDone}>{t('common.cancel')}</Button>}
      </Space>
    </form>
  );
}
