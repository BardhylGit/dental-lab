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
import { CustomerBalanceCard } from '../payments/CustomerBalanceCard';
import {
  currencies,
  useCreateCustomerMutation,
  useCustomerQuery,
  useDeleteCustomerMutation,
  useUpdateCustomerMutation,
  type Currency,
  type CustomerDetails,
} from './customersApi';
import { CustomerPricesSection } from './CustomerPricesSection';
import { DentistsSection } from './DentistsSection';

interface CustomerForm {
  name: string;
  businessIdentifier: string;
  phone: string;
  email: string;
  address: string;
  defaultCurrency: Currency;
  isActive: boolean;
}

const emptyForm: CustomerForm = { name: '', businessIdentifier: '', phone: '', email: '', address: '', defaultCurrency: 'ALL', isActive: true };

function toForm(customer: CustomerDetails): CustomerForm {
  return {
    name: customer.name,
    businessIdentifier: customer.businessIdentifier ?? '',
    phone: customer.phone ?? '',
    email: customer.email ?? '',
    address: customer.address ?? '',
    defaultCurrency: customer.defaultCurrency,
    isActive: customer.isActive,
  };
}

const optional = (value: string) => (value.trim().length > 0 ? value.trim() : null);

/**
 * `/customers/new` (Customers.Manage) creates a customer; `/customers/:customerId` (Customers.View)
 * shows one with its dentist contacts and, with Prices.View, its own product prices (T14). Without
 * Customers.Manage everything is read-only and no change action is offered (the API refuses them anyway).
 */
export function CustomerEditorPage() {
  const { customerId } = useParams();
  const customer = useCustomerQuery(customerId);

  if (customerId === undefined) {
    return <CustomerFormCard customer={undefined} onReload={() => undefined} />;
  }

  if (customer.data === undefined) {
    return customer.isError ? (
      <Card>
        <ErrorState error={customer.error} onRetry={() => void customer.refetch()} />
      </Card>
    ) : (
      <LoadingState />
    );
  }

  return (
    <Space direction="vertical" size={16} style={{ width: '100%' }}>
      <CustomerFormCard customer={customer.data} onReload={() => void customer.refetch()} />
      <DentistsSection customerId={customer.data.id} />
      <CustomerPricesSection customerId={customer.data.id} />
      <FinancialSection customer={customer.data} />
    </Space>
  );
}

/** The customer's balance per currency (T27) with Payments.View and Prices.View; otherwise the placeholder. */
function FinancialSection({ customer }: { customer: CustomerDetails }) {
  const can = useCan();
  return can('Payments.View') && can('Prices.View') ? <CustomerBalanceCard customer={customer} /> : <FinancialPlaceholder />;
}

/** Placeholder for the customer's orders, documents and balance, which later tasks add (T11 scope). */
function FinancialPlaceholder() {
  const { t } = useTranslation();
  return (
    <Card>
      <Typography.Title level={3} style={{ marginTop: 0 }}>
        {t('customers.financial.title')}
      </Typography.Title>
      <Typography.Text type="secondary">{t('customers.financial.placeholder')}</Typography.Text>
    </Card>
  );
}

function CustomerFormCard({ customer, onReload }: { customer: CustomerDetails | undefined; onReload: () => void }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const navigate = useNavigate();
  const canManage = useCan()('Customers.Manage');
  const editing = customer !== undefined;
  const create = useCreateCustomerMutation();
  const update = useUpdateCustomerMutation(customer?.id ?? '');
  const remove = useDeleteCustomerMutation();
  const [formError, setFormError] = useState<unknown>(undefined);
  const { control, handleSubmit, reset, setError } = useForm<CustomerForm>({ defaultValues: customer === undefined ? emptyForm : toForm(customer) });
  const readOnly = !canManage;

  useEffect(() => {
    if (customer !== undefined) {
      reset(toForm(customer));
    }
  }, [reset, customer]);

  const onSubmit = (values: CustomerForm) => {
    setFormError(undefined);
    const request = {
      name: values.name.trim(),
      businessIdentifier: optional(values.businessIdentifier),
      phone: optional(values.phone),
      email: optional(values.email),
      address: optional(values.address),
      defaultCurrency: values.defaultCurrency,
    };
    const onError = (error: Error) => {
      if (error instanceof ApiError && error.code === 'customer_business_identifier_taken') {
        setError('businessIdentifier', { type: 'server', message: t('errors.customerBusinessIdentifierTaken') }, { shouldFocus: true });
        return;
      }

      const marked = applyServerErrors(error, setError, {
        name: t('customers.validation.name'),
        businessIdentifier: t('customers.validation.businessIdentifier'),
        phone: t('customers.validation.phone'),
        email: t('validation.email'),
        address: t('customers.validation.address'),
        defaultCurrency: t('customers.validation.currency'),
      });
      if (!marked) {
        setFormError(error);
      }
    };

    if (customer === undefined) {
      create.mutate(request, {
        onSuccess: (saved) => {
          void message.success(t('customers.created'));
          void navigate(`/customers/${saved.id}`, { replace: true });
        },
        onError,
      });
    } else {
      update.mutate(
        { ...request, isActive: values.isActive, version: customer.version },
        { onSuccess: () => void message.success(t('customers.updated')), onError },
      );
    }
  };

  const onDelete = () => {
    if (customer === undefined) {
      return;
    }

    setFormError(undefined);
    remove.mutate(customer.id, {
      onSuccess: () => {
        void message.success(t('customers.deleted'));
        void navigate('/customers', { replace: true });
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
            {customer === undefined ? t('customers.createTitle') : customer.name}
          </Typography.Title>
          {customer !== undefined && (
            <Tag color={customer.isActive ? 'green' : 'default'}>{t(customer.isActive ? 'customers.active' : 'customers.inactive')}</Tag>
          )}
        </Space>
        <Link to="/customers">{t('customers.back')}</Link>
      </Flex>
      {customer !== undefined && !customer.isActive && <Alert style={{ marginBottom: 16 }} type="warning" showIcon title={t('customers.inactiveNotice')} />}
      {editing && readOnly && <Alert style={{ marginBottom: 16 }} type="info" showIcon title={t('customers.readOnly')} />}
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
            <Col xs={24} md={12}>
              <FormField
                control={control}
                name="name"
                id="customer-name"
                label={t('customers.fields.name')}
                rules={{ validate: (value) => value.trim().length > 0 || t('validation.required') }}
              >
                {(field) => <Input {...field} maxLength={200} autoComplete="off" disabled={readOnly} />}
              </FormField>
            </Col>
            <Col xs={24} md={12}>
              <FormField
                control={control}
                name="businessIdentifier"
                id="customer-businessIdentifier"
                label={t('customers.fields.businessIdentifier')}
                rules={{ validate: (value) => /^[A-Za-z0-9]*$/.test(value.trim()) || t('customers.validation.businessIdentifier') }}
              >
                {(field) => <Input {...field} maxLength={20} autoComplete="off" disabled={readOnly} />}
              </FormField>
            </Col>
            <Col xs={24} md={12}>
              <FormField control={control} name="phone" id="customer-phone" label={t('customers.fields.phone')}>
                {(field) => <Input {...field} maxLength={50} autoComplete="off" disabled={readOnly} />}
              </FormField>
            </Col>
            <Col xs={24} md={12}>
              <FormField control={control} name="email" id="customer-email" label={t('customers.fields.email')}>
                {(field) => <Input {...field} type="email" maxLength={256} autoComplete="off" disabled={readOnly} />}
              </FormField>
            </Col>
            <Col xs={24}>
              <FormField control={control} name="address" id="customer-address" label={t('customers.fields.address')}>
                {(field) => <Input {...field} maxLength={500} autoComplete="off" disabled={readOnly} />}
              </FormField>
            </Col>
            <Col xs={24} md={12}>
              <FormField
                control={control}
                name="defaultCurrency"
                id="customer-defaultCurrency"
                label={t('customers.fields.defaultCurrency')}
                rules={{ required: t('customers.validation.currency') }}
                extra={t('customers.currencyHelp')}
              >
                {(field) => (
                  <Select<Currency>
                    id={field.id}
                    value={field.value}
                    onChange={field.onChange}
                    onBlur={field.onBlur}
                    status={field.status}
                    disabled={readOnly}
                    options={currencies.map((currency) => ({ value: currency, label: t(`customers.currencies.${currency}`) }))}
                  />
                )}
              </FormField>
            </Col>
            {editing && (
              <Col xs={24} md={12}>
                <FormField control={control} name="isActive" id="customer-isActive" label={t('customers.fields.isActive')} extra={t('customers.isActiveHelp')}>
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
            {customer === undefined ? (
              <Link to="/customers">
                <Button>{t('common.cancel')}</Button>
              </Link>
            ) : (
              <Popconfirm
                title={t('customers.deleteConfirm', { name: customer.name })}
                okText={t('common.delete')}
                cancelText={t('common.cancel')}
                okButtonProps={{ danger: true }}
                onConfirm={onDelete}
              >
                <Button danger loading={remove.isPending}>
                  {t('customers.delete')}
                </Button>
              </Popconfirm>
            )}
          </Space>
        )}
      </form>
    </Card>
  );
}
