import { Alert, App, Button, Card, Col, Flex, Form, Input, Modal, Popconfirm, Row, Select, Space, Typography } from 'antd';
import { useState } from 'react';
import { useForm, useWatch } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { Link, useBlocker, useNavigate } from 'react-router';
import { ApiError } from '../../shared/api/apiError';
import { FormField } from '../../shared/forms/FormField';
import { applyServerErrors } from '../../shared/forms/serverErrors';
import { useCan } from '../auth/AuthProvider';
import { currencies, type Currency } from '../customers/customersApi';
import { businessToday } from './orderDates';
import { applyLineErrors, describeOrderError } from './orderErrors';
import { AssigneePicker, CustomerPicker, DentistField, type CustomerChoice } from './OrderLookups';
import { OrderLinesEditor, lineRequest, newLine, type LinesFormValues } from './OrderLinesEditor';
import type { CreateOrderRequest, Order, PartyReference } from './ordersApi';
import { useIdempotentCreate } from './useIdempotentCreate';
import { useLinePreview } from './useLinePreview';

interface HeaderForm {
  customer: CustomerChoice | null;
  dentistId: string;
  currency: Currency;
  patientReference: string;
  receivedDate: string;
  dueDate: string;
  notes: string;
  assignees: PartyReference[];
}

const datePattern = /^\d{4}-\d{2}-\d{2}$/;

const clean = (value: string) => (value.trim().length === 0 ? null : value.trim());

/**
 * `/orders/new` (Orders.Create): a new Pending order in one form. Creating a financial document also
 * needs Prices.View, and choosing the customer and products needs Customers.View and Products.View;
 * assigning employees needs Orders.Assign and manual prices Prices.Override. The backend prices,
 * numbers and validates the order; the totals shown before saving are a preview.
 */
export function OrderCreatePage() {
  const { t } = useTranslation();
  const can = useCan();
  const missing = [
    ...(can('Prices.View') ? [] : [t('permissions.Prices.View')]),
    ...(can('Customers.View') ? [] : [t('permissions.Customers.View')]),
    ...(can('Products.View') ? [] : [t('permissions.Products.View')]),
  ];

  if (missing.length > 0) {
    return (
      <Card>
        <Typography.Title level={2} style={{ marginTop: 0 }}>
          {t('orders.createTitle')}
        </Typography.Title>
        <Alert type="info" showIcon title={t('orders.createNeeds', { permissions: missing.join(', ') })} />
      </Card>
    );
  }

  return <OrderCreateForm />;
}

function OrderCreateForm() {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const navigate = useNavigate();
  const can = useCan();
  const canAssign = can('Orders.Assign');
  const canOverride = can('Prices.Override');
  const creation = useIdempotentCreate();
  const [formError, setFormError] = useState<unknown>(undefined);
  // Set when the operator tries to save changed data while an earlier attempt is unresolved.
  const [changedWhileUnresolved, setChangedWhileUnresolved] = useState(false);
  // Leaving the page while an attempt is unresolved asks first (the order may already exist).
  const blocker = useBlocker(() => creation.isUnresolved());
  const header = useForm<HeaderForm>({
    defaultValues: { customer: null, dentistId: '', currency: 'ALL', patientReference: '', receivedDate: businessToday(), dueDate: '', notes: '', assignees: [] },
  });
  const lines = useForm<LinesFormValues>({ defaultValues: { lines: [newLine()] } });
  const customer = useWatch({ control: header.control, name: 'customer' });
  const currency = useWatch({ control: header.control, name: 'currency' });
  const watchedLines = useWatch({ control: lines.control, name: 'lines' });
  const preview = useLinePreview(customer?.id, currency, watchedLines);

  /** Manual prices belong to one currency and customer: they are cleared when either changes. */
  const clearManualPrices = () => {
    const current = lines.getValues('lines');
    if (current.some((line) => line.manualPrice.trim().length > 0)) {
      current.forEach((_, index) => lines.setValue(`lines.${index}.manualPrice`, ''));
      void message.info(t('orders.manualCleared'));
    }
  };

  const onCustomer = (choice: CustomerChoice | undefined) => {
    const previous = header.getValues('customer');
    header.setValue('customer', choice ?? null, { shouldValidate: true });
    if (previous?.id !== choice?.id) {
      // A dentist belongs to one customer.
      header.setValue('dentistId', '');
      clearManualPrices();
    }

    if (choice !== undefined) {
      // The customer's default currency is a suggestion; the operator may still choose the other one.
      header.setValue('currency', choice.defaultCurrency);
    }
  };

  const onSuccess = (order: Order) => {
    void message.success(t('orders.created', { number: order.number }));
    void navigate(`/orders/${order.id}`, { replace: true });
  };

  const onRejected = (error: unknown) => {
    let marked = applyServerErrors(error, header.setError, {
      dentistId: t('orders.validation.dentist'),
      currency: t('customers.validation.currency'),
      patientReference: t('orders.validation.patientReference'),
      receivedDate: t('orders.validation.receivedDate'),
      dueDate: t('orders.validation.dueDate'),
      notes: t('orders.validation.notes'),
    });
    if (error instanceof ApiError && error.code === 'validation_failed') {
      // The API names the customer "customerId" and the assignees "assigneeIds" (or "assigneeIds[0]").
      for (const key of Object.keys(error.errors).map((name) => name.toLowerCase())) {
        if (key === 'customerid') {
          header.setError('customer', { type: 'server', message: t('orders.validation.customer') });
          marked = true;
        } else if (key.startsWith('assigneeids') && canAssign) {
          header.setError('assignees', { type: 'server', message: t('orders.validation.assignees') });
          marked = true;
        }
      }
    }

    marked = applyLineErrors(error, lines.setError, t) || marked;
    if (!marked) {
      // Inactive customer, dentist, product or employee, missing price, forbidden override...: one message.
      setFormError(error);
    }
  };

  const onSubmit = async () => {
    setFormError(undefined);
    lines.clearErrors('root');
    const [headerValid, linesValid] = await Promise.all([header.trigger(), lines.trigger()]);
    if (!headerValid || !linesValid) {
      return;
    }

    const values = header.getValues();
    if (values.customer === null) {
      return;
    }

    const request: CreateOrderRequest = {
      customerId: values.customer.id,
      dentistId: values.dentistId === '' ? null : values.dentistId,
      currency: values.currency,
      patientReference: clean(values.patientReference),
      receivedDate: values.receivedDate,
      dueDate: values.dueDate === '' ? null : values.dueDate,
      notes: clean(values.notes),
      items: lines.getValues('lines').map((line) => lineRequest(line, values.currency)),
      assigneeIds: canAssign ? values.assignees.map((user) => user.id) : [],
    };
    setChangedWhileUnresolved(creation.submit(request, onSuccess, onRejected) === 'blocked');
  };

  const retry = () => {
    setFormError(undefined);
    setChangedWhileUnresolved(false);
    creation.retry(onSuccess, onRejected);
  };

  const abandon = () => {
    creation.abandon();
    setChangedWhileUnresolved(false);
  };

  return (
    <Space orientation="vertical" size={16} style={{ width: '100%' }}>
      <Card>
        <Flex justify="space-between" align="center" wrap gap={12} style={{ marginBottom: 16 }}>
          <Typography.Title level={2} style={{ margin: 0 }}>
            {t('orders.createTitle')}
          </Typography.Title>
          <Link to="/orders">{t('orders.back')}</Link>
        </Flex>
        {creation.unresolved && (
          <Alert
            style={{ marginBottom: 16 }}
            type="warning"
            showIcon
            role="alert"
            title={t('orders.uncertain.title')}
            description={
              <Space orientation="vertical" size={4}>
                <span>{t('orders.uncertain.description')}</span>
                {creation.lastError !== undefined && <span>{describeOrderError(creation.lastError, t)}</span>}
                {changedWhileUnresolved && <Typography.Text strong>{t('orders.uncertain.changed')}</Typography.Text>}
              </Space>
            }
            action={
              <Space orientation="vertical" size={4}>
                <Button size="small" type="primary" loading={creation.pending} onClick={retry}>
                  {t('orders.uncertain.retry')}
                </Button>
                <Popconfirm
                  title={t('orders.uncertain.abandonTitle')}
                  description={t('orders.uncertain.abandonWarning')}
                  okText={t('orders.uncertain.abandonConfirm')}
                  cancelText={t('common.cancel')}
                  onConfirm={abandon}
                >
                  <Button size="small" disabled={creation.pending}>
                    {t('orders.uncertain.abandon')}
                  </Button>
                </Popconfirm>
              </Space>
            }
          />
        )}
        {blocker.state === 'blocked' && (
          <Modal
            open
            title={t('orders.uncertain.leaveTitle')}
            okText={t('orders.uncertain.leaveConfirm')}
            okButtonProps={{ danger: true }}
            cancelText={t('orders.uncertain.stay')}
            onOk={() => blocker.proceed()}
            onCancel={() => blocker.reset()}
          >
            {t('orders.uncertain.abandonWarning')}
          </Modal>
        )}
        {formError !== undefined && <Alert style={{ marginBottom: 16 }} type="error" showIcon role="alert" title={describeOrderError(formError, t)} />}
        <Form layout="vertical" component={false}>
          <Row gutter={16}>
            <Col xs={24} md={12}>
              <FormField control={header.control} name="customer" id="order-customer" label={t('orders.fields.customer')} rules={{ validate: (value) => value !== null || t('orders.validation.customer') }}>
                {(field) => <CustomerPicker id={field.id} status={field.status} value={field.value ?? undefined} onChange={onCustomer} />}
              </FormField>
            </Col>
            <Col xs={24} md={6}>
              <FormField control={header.control} name="currency" id="order-currency" label={t('orders.fields.currency')} extra={t('orders.currencyHelp')}>
                {(field) => (
                  <Select<Currency>
                    id={field.id}
                    value={field.value}
                    onChange={(value) => {
                      if (value !== field.value) {
                        clearManualPrices();
                      }

                      field.onChange(value);
                    }}
                    options={currencies.map((value) => ({ value, label: t(`customers.currencies.${value}`) }))}
                  />
                )}
              </FormField>
            </Col>
            <Col xs={24} md={6}>
              <FormField control={header.control} name="dentistId" id="order-dentist" label={t('orders.fields.dentistOptional')}>
                {(field) => <DentistField id={field.id} customerId={customer?.id} value={field.value} onChange={field.onChange} status={field.status} />}
              </FormField>
            </Col>
            <Col xs={24} md={8}>
              <FormField
                control={header.control}
                name="patientReference"
                id="order-patient"
                label={t('orders.fields.patientReferenceOptional')}
                extra={t('orders.patientHelp')}
                rules={{ maxLength: { value: 100, message: t('orders.validation.patientReference') } }}
              >
                {(field) => <Input {...field} maxLength={100} autoComplete="off" />}
              </FormField>
            </Col>
            <Col xs={12} md={4}>
              <FormField
                control={header.control}
                name="receivedDate"
                id="order-received"
                label={t('orders.fields.receivedDate')}
                rules={{ validate: (value) => datePattern.test(value) || t('orders.validation.receivedDate') }}
              >
                {(field) => <Input {...field} type="date" />}
              </FormField>
            </Col>
            <Col xs={12} md={4}>
              <FormField
                control={header.control}
                name="dueDate"
                id="order-due"
                label={t('orders.fields.dueDateOptional')}
                rules={{ validate: (value, values) => value === '' || (datePattern.test(value) && value >= values.receivedDate) || t('orders.validation.dueDate') }}
              >
                {(field) => <Input {...field} type="date" />}
              </FormField>
            </Col>
            {canAssign && (
              <Col xs={24} md={8}>
                <FormField control={header.control} name="assignees" id="order-assignees" label={t('orders.fields.assigneesOptional')} extra={t('orders.assigneesHelp')}>
                  {(field) => <AssigneePicker id={field.id} value={field.value} onChange={field.onChange} />}
                </FormField>
              </Col>
            )}
            <Col xs={24}>
              <FormField control={header.control} name="notes" id="order-notes" label={t('orders.fields.notesOptional')} rules={{ maxLength: { value: 2000, message: t('orders.validation.notes') } }}>
                {(field) => <Input.TextArea {...field} rows={2} maxLength={2000} />}
              </FormField>
            </Col>
          </Row>
        </Form>
      </Card>
      <Card title={t('orders.lines.title')}>
        <Form layout="vertical" component={false}>
          <OrderLinesEditor form={lines} currency={currency} preview={preview} canOverride={canOverride} />
        </Form>
      </Card>
      <Space wrap>
        <Button type="primary" loading={creation.pending} disabled={creation.pending} onClick={() => void onSubmit()}>
          {t('orders.save')}
        </Button>
        <Link to="/orders">
          <Button>{t('common.cancel')}</Button>
        </Link>
      </Space>
    </Space>
  );
}
