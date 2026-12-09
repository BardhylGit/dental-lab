import { PlusOutlined } from '@ant-design/icons';
import { Alert, App, Button, Card, Flex, Form, Input, Modal, Popconfirm, Select, Space, Table, Tag, Typography } from 'antd';
import { useEffect, useState } from 'react';
import { useForm, useWatch } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../shared/api/apiError';
import { FormField } from '../../shared/forms/FormField';
import { applyServerErrors } from '../../shared/forms/serverErrors';
import { describeError } from '../../shared/ui/errorMessages';
import { ErrorState, LoadingState } from '../../shared/ui/States';
import { useCan } from '../auth/AuthProvider';
import {
  useCustomerPriceQuery,
  useCustomerPricesQuery,
  useDeleteCustomerPriceMutation,
  useProductsQuery,
  useSaveCustomerPriceMutation,
  type CustomerPrice,
  type CustomerPriceListParams,
} from '../catalog/catalogApi';
import { amountOf, amountRule, amountText, formatAmount } from '../catalog/money';
import { PriceValue } from '../catalog/PriceValue';
import { currencies, type Currency } from './customersApi';

const defaultPageSize = 10;

/**
 * The customer's own product prices (T13), inside the customer page. Only products with a price of
 * their own are listed; every other product uses the standard price of the document currency, and
 * with no standard price either the price is missing. Reading needs Customers.View and Prices.View;
 * changes need Prices.ManageCustomerPrices.
 *
 * Prices.ManageCustomerPrices without Prices.View gets a notice only: the API doesn't list prices
 * for it, so existing prices can't be found, compared or safely changed from here.
 */
export function CustomerPricesSection({ customerId }: { customerId: string }) {
  const { t } = useTranslation();
  const can = useCan();

  if (!can('Prices.View')) {
    return can('Prices.ManageCustomerPrices') ? (
      <Card>
        <Typography.Title level={3} style={{ marginTop: 0 }}>
          {t('customerPrices.title')}
        </Typography.Title>
        <Alert type="info" showIcon title={t('customerPrices.needsView')} />
      </Card>
    ) : null;
  }

  return <CustomerPricesList customerId={customerId} />;
}

function CustomerPricesList({ customerId }: { customerId: string }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const canManage = useCan()('Prices.ManageCustomerPrices');
  const [params, setParams] = useState<CustomerPriceListParams>({ page: 1, pageSize: defaultPageSize, search: '', currency: undefined });
  const prices = useCustomerPricesQuery(customerId, params);
  const remove = useDeleteCustomerPriceMutation(customerId);
  const [editing, setEditing] = useState<{ id: string | undefined } | undefined>(undefined);

  const onDelete = (price: CustomerPrice) => {
    remove.mutate(price.id, { onSuccess: () => void message.success(t('customerPrices.deleted')) });
  };

  const deleteConfirm = (price: CustomerPrice) => {
    const standard = price.prices?.standardAmount;
    return t(standard === null || standard === undefined ? 'customerPrices.deleteConfirmMissing' : 'customerPrices.deleteConfirm', {
      product: `${price.productCode} · ${price.productName}`,
      currency: price.currency,
      standard: standard === null || standard === undefined ? '' : formatAmount(standard, price.currency),
    });
  };

  return (
    <Card>
      <Flex justify="space-between" align="center" wrap gap={12} style={{ marginBottom: 8 }}>
        <Typography.Title level={3} style={{ margin: 0 }}>
          {t('customerPrices.title')}
        </Typography.Title>
        {canManage && (
          <Button icon={<PlusOutlined />} onClick={() => setEditing({ id: undefined })}>
            {t('customerPrices.create')}
          </Button>
        )}
      </Flex>
      <Typography.Paragraph type="secondary">{t('customerPrices.help')}</Typography.Paragraph>
      <Flex wrap gap={12} style={{ marginBottom: 16 }}>
        <Input.Search
          aria-label={t('customerPrices.search')}
          placeholder={t('customerPrices.search')}
          allowClear
          style={{ maxWidth: 320 }}
          onSearch={(search) => setParams((current) => ({ ...current, page: 1, search }))}
        />
        <Select<Currency | 'all'>
          aria-label={t('customerPrices.currencyFilter')}
          value={params.currency ?? 'all'}
          style={{ width: 200 }}
          onChange={(value) => setParams((current) => ({ ...current, page: 1, currency: value === 'all' ? undefined : value }))}
          options={[
            { value: 'all', label: t('customers.filter.allCurrencies') },
            ...currencies.map((currency) => ({ value: currency, label: t(`customers.currencies.${currency}`) })),
          ]}
        />
      </Flex>
      {remove.isError && (
        <Alert style={{ marginBottom: 16 }} type="error" showIcon role="alert" closable title={describeError(remove.error, t)} onClose={() => remove.reset()} />
      )}
      {prices.isError && prices.data === undefined ? (
        <ErrorState error={prices.error} onRetry={() => void prices.refetch()} />
      ) : (
        <Table<CustomerPrice>
          rowKey="id"
          size="small"
          loading={prices.isFetching}
          dataSource={prices.data?.items ?? []}
          locale={{ emptyText: t('customerPrices.empty') }}
          scroll={{ x: true }}
          pagination={{
            current: params.page,
            pageSize: params.pageSize,
            total: prices.data?.totalCount ?? 0,
            onChange: (page, pageSize) => setParams((current) => ({ ...current, page: pageSize === current.pageSize ? page : 1, pageSize })),
          }}
          columns={[
            {
              key: 'product',
              title: t('customerPrices.fields.product'),
              render: (_, price) => (
                <Space size={4} wrap>
                  <span>{`${price.productCode} · ${price.productName}`}</span>
                  {!price.productIsActive && <Tag>{t('catalog.inactive')}</Tag>}
                </Space>
              ),
            },
            { key: 'currency', title: t('customerPrices.fields.currency'), dataIndex: 'currency' },
            {
              key: 'amount',
              title: t('customerPrices.fields.amount'),
              render: (_, price) => <PriceValue value={price.prices?.amount} currency={price.currency} />,
            },
            {
              key: 'standard',
              title: t('customerPrices.fields.standard'),
              render: (_, price) => (
                <PriceValue value={price.prices === undefined ? undefined : price.prices.standardAmount} currency={price.currency} missingText={t('customerPrices.noStandard')} />
              ),
            },
            ...(canManage
              ? [
                  {
                    key: 'actions',
                    title: t('common.actions'),
                    render: (_: unknown, price: CustomerPrice) => (
                      <Space size={0} wrap>
                        <Button type="link" onClick={() => setEditing({ id: price.id })} aria-label={t('customerPrices.editFor', { product: price.productCode, currency: price.currency })}>
                          {t('common.edit')}
                        </Button>
                        <Popconfirm
                          title={deleteConfirm(price)}
                          okText={t('customerPrices.remove')}
                          cancelText={t('common.cancel')}
                          okButtonProps={{ danger: true }}
                          onConfirm={() => onDelete(price)}
                        >
                          <Button type="link" danger aria-label={t('customerPrices.removeFor', { product: price.productCode, currency: price.currency })}>
                            {t('customerPrices.remove')}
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
      {editing !== undefined &&
        (editing.id === undefined ? (
          <CreatePriceModal customerId={customerId} onClose={() => setEditing(undefined)} />
        ) : (
          <EditPriceModal customerId={customerId} priceId={editing.id} onClose={() => setEditing(undefined)} />
        ))}
    </Card>
  );
}

interface CreateForm {
  productId: string;
  currency: Currency;
  amount: string;
}

const productLookupSize = 20;

function CreatePriceModal({ customerId, onClose }: { customerId: string; onClose: () => void }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const canLookUp = useCan()('Products.View');
  const save = useSaveCustomerPriceMutation(customerId);
  const [formError, setFormError] = useState<unknown>(undefined);
  const [typed, setTyped] = useState('');
  const [search, setSearch] = useState('');
  const { control, handleSubmit, setError } = useForm<CreateForm>({ defaultValues: { productId: '', currency: 'ALL', amount: '' } });
  const currency = useWatch({ control, name: 'currency' });
  // Products (active or not) are searched through the product list: one server-side page, never the whole catalog.
  const products = useProductsQuery({ page: 1, pageSize: productLookupSize, search, categoryId: undefined, isActive: undefined }, canLookUp);
  const options = (products.data?.items ?? []).map((product) => ({
    value: product.id,
    label: `${product.code} · ${product.name}${product.isActive ? '' : ` (${t('catalog.inactive')})`}`,
  }));

  // Search the catalog once typing pauses.
  useEffect(() => {
    const timer = setTimeout(() => setSearch(typed), 300);
    return () => clearTimeout(timer);
  }, [typed]);

  const onSubmit = (values: CreateForm) => {
    setFormError(undefined);
    const amount = amountOf(values.amount, values.currency);
    if (amount === null) {
      return;
    }

    save.mutate(
      { id: undefined, request: { productId: values.productId, currency: values.currency, amount } },
      {
        onSuccess: () => {
          void message.success(t('customerPrices.created'));
          onClose();
        },
        onError: (error) => {
          if (error instanceof ApiError && error.code === 'customer_price_exists') {
            setError('productId', { type: 'server', message: t('errors.customerPriceExists') }, { shouldFocus: true });
            return;
          }

          const marked = applyServerErrors(error, setError, {
            productId: t('customerPrices.validation.product'),
            currency: t('customers.validation.currency'),
            amount: t(values.currency === 'ALL' ? 'catalog.validation.amountScaleALL' : 'catalog.validation.amountScaleEUR'),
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
      title={t('customerPrices.createTitle')}
      onCancel={onClose}
      footer={[
        <Button key="cancel" onClick={onClose}>
          {t('common.cancel')}
        </Button>,
        <Button key="save" type="primary" htmlType="submit" form="customer-price-form" loading={save.isPending} disabled={!canLookUp}>
          {t('common.save')}
        </Button>,
      ]}
    >
      {!canLookUp ? (
        <Alert type="info" showIcon title={t('customerPrices.needsProducts')} />
      ) : (
        <form id="customer-price-form" noValidate onSubmit={(event) => void handleSubmit(onSubmit)(event)}>
          {formError !== undefined && <Alert style={{ marginBottom: 16 }} type="error" showIcon role="alert" title={describeError(formError, t)} />}
          {products.isError && <Alert style={{ marginBottom: 16 }} type="error" showIcon role="alert" title={describeError(products.error, t)} />}
          <Form layout="vertical" component={false}>
            <FormField control={control} name="productId" id="customer-price-product" label={t('customerPrices.fields.product')} rules={{ required: t('customerPrices.validation.product') }}>
              {(field) => (
                <Select<string>
                  id={field.id}
                  value={field.value === '' ? undefined : field.value}
                  onChange={field.onChange}
                  onBlur={field.onBlur}
                  status={field.status}
                  showSearch={{ filterOption: false, onSearch: setTyped }}
                  placeholder={t('customerPrices.productSearch')}
                  loading={products.isFetching}
                  notFoundContent={t('customerPrices.noProducts')}
                  options={options}
                />
              )}
            </FormField>
            <FormField control={control} name="currency" id="customer-price-currency" label={t('customerPrices.fields.currency')} rules={{ required: t('customers.validation.currency') }}>
              {(field) => (
                <Select<Currency>
                  id={field.id}
                  value={field.value}
                  onChange={field.onChange}
                  onBlur={field.onBlur}
                  status={field.status}
                  options={currencies.map((value) => ({ value, label: t(`customers.currencies.${value}`) }))}
                />
              )}
            </FormField>
            <FormField
              control={control}
              name="amount"
              id="customer-price-amount"
              label={t('customerPrices.fields.amount')}
              extra={t(currency === 'ALL' ? 'catalog.prices.helpALL' : 'catalog.prices.helpEUR')}
              rules={{ validate: (value, values) => amountRule(values.currency, t, true)(value) }}
            >
              {(field) => <Input {...field} inputMode="decimal" autoComplete="off" suffix={currency} />}
            </FormField>
          </Form>
        </form>
      )}
    </Modal>
  );
}

/** Changes the amount of one customer price, from its latest version. */
function EditPriceModal({ customerId, priceId, onClose }: { customerId: string; priceId: string; onClose: () => void }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const price = useCustomerPriceQuery(customerId, priceId);
  const save = useSaveCustomerPriceMutation(customerId);
  const [formError, setFormError] = useState<unknown>(undefined);
  const { control, handleSubmit, reset, setError } = useForm<{ amount: string }>({ defaultValues: { amount: '' } });
  const loaded = price.data;

  useEffect(() => {
    if (loaded?.prices !== undefined) {
      reset({ amount: amountText(loaded.prices.amount, loaded.currency) });
    }
  }, [reset, loaded]);

  const onSubmit = ({ amount }: { amount: string }) => {
    if (loaded === undefined) {
      return;
    }

    setFormError(undefined);
    const value = amountOf(amount, loaded.currency);
    if (value === null) {
      return;
    }

    save.mutate(
      { id: priceId, request: { amount: value, version: loaded.version } },
      {
        onSuccess: () => {
          void message.success(t('customerPrices.updated'));
          onClose();
        },
        onError: (error) => {
          const marked = applyServerErrors(error, setError, {
            amount: t(loaded.currency === 'ALL' ? 'catalog.validation.amountScaleALL' : 'catalog.validation.amountScaleEUR'),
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
    void price.refetch();
  };

  const conflict = formError instanceof ApiError && formError.code === 'concurrency_conflict';

  return (
    <Modal
      open
      title={loaded === undefined ? t('customerPrices.editTitle') : t('customerPrices.editTitleFor', { product: `${loaded.productCode} · ${loaded.productName}`, currency: loaded.currency })}
      onCancel={onClose}
      footer={[
        <Button key="cancel" onClick={onClose}>
          {t('common.cancel')}
        </Button>,
        <Button key="save" type="primary" htmlType="submit" form="customer-price-edit-form" loading={save.isPending} disabled={loaded?.prices === undefined}>
          {t('common.save')}
        </Button>,
      ]}
    >
      {loaded === undefined ? (
        price.isError ? (
          <ErrorState error={price.error} onRetry={reload} />
        ) : (
          <LoadingState />
        )
      ) : loaded.prices === undefined ? (
        <Alert type="info" showIcon title={t('customerPrices.needsView')} />
      ) : (
        <form id="customer-price-edit-form" noValidate onSubmit={(event) => void handleSubmit(onSubmit)(event)}>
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
          <Typography.Paragraph type="secondary">
            {t('customerPrices.standardIs')} <PriceValue value={loaded.prices.standardAmount} currency={loaded.currency} missingText={t('customerPrices.noStandard')} />
          </Typography.Paragraph>
          <Form layout="vertical" component={false}>
            <FormField
              control={control}
              name="amount"
              id="customer-price-edit-amount"
              label={t('customerPrices.fields.amount')}
              extra={t(loaded.currency === 'ALL' ? 'catalog.prices.helpALL' : 'catalog.prices.helpEUR')}
              rules={{ validate: amountRule(loaded.currency, t, true) }}
            >
              {(field) => <Input {...field} inputMode="decimal" autoComplete="off" suffix={loaded.currency} />}
            </FormField>
          </Form>
        </form>
      )}
    </Modal>
  );
}
