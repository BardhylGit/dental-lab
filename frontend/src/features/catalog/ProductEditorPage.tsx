import { Alert, App, Button, Card, Col, Flex, Form, Input, Popconfirm, Row, Select, Space, Switch, Tag, Typography } from 'antd';
import { useEffect, useState } from 'react';
import { useForm } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { Link, useNavigate, useParams } from 'react-router';
import { ApiError } from '../../shared/api/apiError';
import { FormField } from '../../shared/forms/FormField';
import { applyServerErrors } from '../../shared/forms/serverErrors';
import { describeError } from '../../shared/ui/errorMessages';
import { ErrorState, LoadingState } from '../../shared/ui/States';
import { useCan } from '../auth/AuthProvider';
import {
  useCategoriesQuery,
  useCreateProductMutation,
  useDeleteProductMutation,
  useProductQuery,
  useUpdateProductMutation,
  type Product,
} from './catalogApi';
import { StandardPricesCard } from './StandardPricesCard';

interface ProductForm {
  code: string;
  name: string;
  unit: string;
  categoryId: string;
  isActive: boolean;
}

const noCategory = '';

const emptyForm: ProductForm = { code: '', name: '', unit: '', categoryId: noCategory, isActive: true };

const toForm = (product: Product): ProductForm => ({
  code: product.code,
  name: product.name,
  unit: product.unit,
  categoryId: product.category?.id ?? noCategory,
  isActive: product.isActive,
});

const codePattern = /^[A-Za-z0-9][A-Za-z0-9._-]*$/;

/**
 * `/products/new` (Products.Manage) creates a product without prices; `/products/:productId`
 * (Products.View) shows one. Product data needs Products.Manage to change; standard prices are a
 * separate card and operation (Prices.View to see, Prices.Manage to change).
 */
export function ProductEditorPage() {
  const { productId } = useParams();
  const product = useProductQuery(productId);

  if (productId === undefined) {
    return <ProductFormCard product={undefined} onReload={() => undefined} />;
  }

  if (product.data === undefined) {
    return product.isError ? (
      <Card>
        <ErrorState error={product.error} onRetry={() => void product.refetch()} />
      </Card>
    ) : (
      <LoadingState />
    );
  }

  return (
    <Space orientation="vertical" size={16} style={{ width: '100%' }}>
      <ProductFormCard product={product.data} onReload={() => void product.refetch()} />
      <StandardPricesCard product={product.data} onReload={() => void product.refetch()} />
    </Space>
  );
}

function ProductFormCard({ product, onReload }: { product: Product | undefined; onReload: () => void }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const navigate = useNavigate();
  const canManage = useCan()('Products.Manage');
  const categories = useCategoriesQuery();
  const create = useCreateProductMutation();
  const update = useUpdateProductMutation(product?.id ?? '');
  const remove = useDeleteProductMutation();
  const [formError, setFormError] = useState<unknown>(undefined);
  const { control, handleSubmit, reset, setError } = useForm<ProductForm>({ defaultValues: product === undefined ? emptyForm : toForm(product) });
  const readOnly = !canManage;

  useEffect(() => {
    if (product !== undefined) {
      reset(toForm(product));
    }
  }, [reset, product]);

  const onSubmit = (values: ProductForm) => {
    setFormError(undefined);
    const request = {
      code: values.code.trim(),
      name: values.name.trim(),
      unit: values.unit.trim(),
      categoryId: values.categoryId === noCategory ? null : values.categoryId,
    };
    const onError = (error: Error) => {
      if (error instanceof ApiError && error.code === 'product_code_taken') {
        setError('code', { type: 'server', message: t('errors.productCodeTaken') }, { shouldFocus: true });
        return;
      }

      const marked = applyServerErrors(error, setError, {
        code: t('catalog.validation.code'),
        name: t('catalog.validation.name'),
        unit: t('catalog.validation.unit'),
        categoryId: t('catalog.validation.category'),
      });
      if (!marked) {
        setFormError(error);
      }
    };

    if (product === undefined) {
      create.mutate(request, {
        onSuccess: (saved) => {
          void message.success(t('catalog.created'));
          void navigate(`/products/${saved.id}`, { replace: true });
        },
        onError,
      });
    } else {
      update.mutate({ ...request, isActive: values.isActive, version: product.version }, { onSuccess: () => void message.success(t('catalog.updated')), onError });
    }
  };

  const onDelete = () => {
    if (product === undefined) {
      return;
    }

    setFormError(undefined);
    remove.mutate(product.id, {
      onSuccess: () => {
        void message.success(t('catalog.deleted'));
        void navigate('/products', { replace: true });
      },
      onError: (error) => setFormError(error),
    });
  };

  const reload = () => {
    setFormError(undefined);
    onReload();
  };

  const conflict = formError instanceof ApiError && formError.code === 'concurrency_conflict';

  return (
    <Card>
      <Flex justify="space-between" align="center" wrap gap={12} style={{ marginBottom: 16 }}>
        <Space wrap align="center">
          <Typography.Title level={2} style={{ margin: 0 }}>
            {product === undefined ? t('catalog.createTitle') : `${product.code} · ${product.name}`}
          </Typography.Title>
          {product !== undefined && <Tag color={product.isActive ? 'green' : 'default'}>{t(product.isActive ? 'catalog.active' : 'catalog.inactive')}</Tag>}
        </Space>
        <Link to="/products">{t('catalog.back')}</Link>
      </Flex>
      {product !== undefined && !product.isActive && <Alert style={{ marginBottom: 16 }} type="warning" showIcon title={t('catalog.inactiveNotice')} />}
      {product !== undefined && readOnly && <Alert style={{ marginBottom: 16 }} type="info" showIcon title={t('catalog.readOnly')} />}
      {product === undefined && <Alert style={{ marginBottom: 16 }} type="info" showIcon title={t('catalog.createNotice')} />}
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
      <form noValidate onSubmit={(event) => void handleSubmit(onSubmit)(event)}>
        <Form layout="vertical" component={false}>
          <Row gutter={16}>
            <Col xs={24} md={8}>
              <FormField
                control={control}
                name="code"
                id="product-code"
                label={t('catalog.fields.code')}
                extra={t('catalog.codeHelp')}
                rules={{ validate: (value) => codePattern.test(value.trim()) || t('catalog.validation.code') }}
              >
                {(field) => <Input {...field} maxLength={30} autoComplete="off" disabled={readOnly} />}
              </FormField>
            </Col>
            <Col xs={24} md={16}>
              <FormField
                control={control}
                name="name"
                id="product-name"
                label={t('catalog.fields.name')}
                rules={{ validate: (value) => value.trim().length > 0 || t('validation.required') }}
              >
                {(field) => <Input {...field} maxLength={200} autoComplete="off" disabled={readOnly} />}
              </FormField>
            </Col>
            <Col xs={24} md={8}>
              <FormField
                control={control}
                name="unit"
                id="product-unit"
                label={t('catalog.fields.unit')}
                rules={{ validate: (value) => value.trim().length > 0 || t('validation.required') }}
              >
                {(field) => <Input {...field} maxLength={20} autoComplete="off" disabled={readOnly} placeholder={t('catalog.unitPlaceholder')} />}
              </FormField>
            </Col>
            <Col xs={24} md={8}>
              <FormField control={control} name="categoryId" id="product-category" label={t('catalog.fields.categoryOptional')}>
                {(field) => (
                  <Select<string>
                    id={field.id}
                    value={field.value}
                    onChange={field.onChange}
                    onBlur={field.onBlur}
                    status={field.status}
                    disabled={readOnly}
                    loading={categories.isFetching}
                    options={[
                      { value: noCategory, label: t('catalog.noCategory') },
                      // Keep the current category selectable even before the list has loaded.
                      ...(product?.category !== null && product?.category !== undefined && !(categories.data ?? []).some((category) => category.id === product.category?.id)
                        ? [{ value: product.category.id, label: product.category.name }]
                        : []),
                      ...(categories.data ?? []).map((category) => ({ value: category.id, label: category.name })),
                    ]}
                  />
                )}
              </FormField>
            </Col>
            {product !== undefined && (
              <Col xs={24} md={8}>
                <FormField control={control} name="isActive" id="product-isActive" label={t('catalog.fields.isActive')} extra={t('catalog.isActiveHelp')}>
                  {(field) => <Switch id={field.id} checked={field.value} onChange={field.onChange} disabled={readOnly} />}
                </FormField>
              </Col>
            )}
          </Row>
        </Form>
        {canManage && (
          <Space wrap>
            <Button type="primary" htmlType="submit" loading={create.isPending || update.isPending}>
              {t('common.save')}
            </Button>
            {product === undefined ? (
              <Link to="/products">
                <Button>{t('common.cancel')}</Button>
              </Link>
            ) : (
              <Popconfirm
                title={t('catalog.deleteConfirm', { name: product.name })}
                okText={t('common.delete')}
                cancelText={t('common.cancel')}
                okButtonProps={{ danger: true }}
                onConfirm={onDelete}
              >
                <Button danger loading={remove.isPending}>
                  {t('catalog.delete')}
                </Button>
              </Popconfirm>
            )}
          </Space>
        )}
      </form>
    </Card>
  );
}
