import { Alert, App, Button, Form, Input, Modal, Popconfirm, Space, Table, Typography } from 'antd';
import { useState } from 'react';
import { useForm } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../shared/api/apiError';
import { FormField } from '../../shared/forms/FormField';
import { applyServerErrors } from '../../shared/forms/serverErrors';
import { describeError } from '../../shared/ui/errorMessages';
import { ErrorState } from '../../shared/ui/States';
import { useCan } from '../auth/AuthProvider';
import { useCategoriesQuery, useDeleteCategoryMutation, useSaveCategoryMutation, type ProductCategory } from './catalogApi';

/**
 * Product categories (optional grouping of the catalog): listed with Products.View; created,
 * renamed and deleted with Products.Manage. A category with products can't be deleted.
 */
export function CategoriesModal({ onClose }: { onClose: () => void }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const canManage = useCan()('Products.Manage');
  const categories = useCategoriesQuery();
  const remove = useDeleteCategoryMutation();
  const [renaming, setRenaming] = useState<ProductCategory | undefined>(undefined);
  const [error, setError] = useState<unknown>(undefined);

  const onDelete = (category: ProductCategory) => {
    setError(undefined);
    remove.mutate(category.id, {
      onSuccess: () => void message.success(t('catalog.categories.deleted')),
      onError: (failure) => setError(failure),
    });
  };

  return (
    <Modal open title={t('catalog.categories.title')} onCancel={onClose} footer={<Button onClick={onClose}>{t('common.close')}</Button>} width={640}>
      <Typography.Paragraph type="secondary">{t('catalog.categories.help')}</Typography.Paragraph>
      {canManage && <CategoryNameForm key="create" category={undefined} onDone={() => undefined} onReload={() => void categories.refetch()} />}
      {error !== undefined && (
        <Alert style={{ marginBottom: 16 }} type="error" showIcon role="alert" closable title={describeError(error, t)} onClose={() => setError(undefined)} />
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
        <Table<ProductCategory>
          rowKey="id"
          size="small"
          loading={categories.isFetching}
          dataSource={categories.data ?? []}
          pagination={false}
          locale={{ emptyText: t('catalog.categories.empty') }}
          columns={[
            { key: 'name', title: t('catalog.categories.fields.name'), dataIndex: 'name' },
            { key: 'productCount', title: t('catalog.categories.fields.productCount'), dataIndex: 'productCount' },
            ...(canManage
              ? [
                  {
                    key: 'actions',
                    title: t('common.actions'),
                    render: (_: unknown, category: ProductCategory) => (
                      <Space size={0} wrap>
                        <Button type="link" onClick={() => setRenaming(category)} aria-label={t('catalog.categories.renameFor', { name: category.name })}>
                          {t('catalog.categories.rename')}
                        </Button>
                        <Popconfirm
                          title={t('catalog.categories.deleteConfirm', { name: category.name })}
                          okText={t('common.delete')}
                          cancelText={t('common.cancel')}
                          okButtonProps={{ danger: true }}
                          onConfirm={() => onDelete(category)}
                        >
                          <Button type="link" danger aria-label={t('catalog.categories.deleteFor', { name: category.name })}>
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
function CategoryNameForm({ category, onDone, onReload }: { category: ProductCategory | undefined; onDone: () => void; onReload: () => void }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const save = useSaveCategoryMutation();
  const [formError, setFormError] = useState<unknown>(undefined);
  const { control, handleSubmit, reset, setError } = useForm<{ name: string }>({ defaultValues: { name: category?.name ?? '' } });
  const renaming = category !== undefined;
  const id = renaming ? `category-rename-${category.id}` : 'category-create';

  const onSubmit = ({ name }: { name: string }) => {
    setFormError(undefined);
    save.mutate(
      { id: category?.id, name: name.trim(), ...(renaming ? { version: category.version } : {}) },
      {
        onSuccess: () => {
          void message.success(t(renaming ? 'catalog.categories.renamed' : 'catalog.categories.created'));
          reset({ name: '' });
          onDone();
        },
        onError: (error) => {
          if (error instanceof ApiError && error.code === 'category_name_taken') {
            setError('name', { type: 'server', message: t('errors.categoryNameTaken') }, { shouldFocus: true });
            return;
          }

          if (!applyServerErrors(error, setError, { name: t('catalog.categories.validation.name') })) {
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
          title={describeError(formError, t)}
          action={
            formError instanceof ApiError && formError.code === 'concurrency_conflict' ? (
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
          label={renaming ? t('catalog.categories.renameLabel', { name: category.name }) : t('catalog.categories.newLabel')}
          rules={{ validate: (value) => value.trim().length > 0 || t('validation.required') }}
        >
          {(field) => <Input {...field} maxLength={100} autoComplete="off" />}
        </FormField>
      </Form>
      <Space>
        <Button type="primary" htmlType="submit" loading={save.isPending}>
          {renaming ? t('common.save') : t('catalog.categories.create')}
        </Button>
        {renaming && <Button onClick={onDone}>{t('common.cancel')}</Button>}
      </Space>
    </form>
  );
}
