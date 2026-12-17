import { Alert, App, Button, Card, Col, Flex, Form, Input, Popconfirm, Row, Select, Space, Typography } from 'antd';
import { useState } from 'react';
import { useForm, useWatch } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { Link, useNavigate } from 'react-router';
import { ApiError } from '../../shared/api/apiError';
import { FormField } from '../../shared/forms/FormField';
import { applyServerErrors } from '../../shared/forms/serverErrors';
import { useCan } from '../auth/AuthProvider';
import { currencies, type Currency } from '../customers/customersApi';
import { applyLineErrors } from '../orders/orderErrors';
import { CustomerPicker, DentistField, type CustomerChoice } from '../orders/OrderLookups';
import { OrderLinesEditor, lineRequest, newLine, type LinesFormValues } from '../orders/OrderLinesEditor';
import { describeQuotationError } from './quotationErrors';
import { useCreateQuotationMutation, type CreateQuotationRequest, type Quotation } from './quotationsApi';
import { UncertainCreation } from './UncertainCreation';
import { clean, useNonIdempotentCreate } from './useNonIdempotentCreate';
import { useQuotationLinePreview } from './useQuotationLinePreview';

interface HeaderForm {
  customer: CustomerChoice | null;
  dentistId: string;
  currency: Currency;
  patientReference: string;
  validUntil: string;
  notes: string;
}

const datePattern = /^\d{4}-\d{2}-\d{2}$/;

/**
 * `/quotations/new` (Quotations.Manage): a direct draft quotation in one form. Creating it also needs
 * Prices.View (it is priced), and choosing the customer and products needs Customers.View and
 * Products.View; manual prices need Prices.Override. The backend prices and validates the draft; the
 * totals shown before saving are a preview. Drafts consume no number.
 */
export function QuotationCreatePage() {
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
          {t('quotations.createTitle')}
        </Typography.Title>
        <Alert type="info" showIcon title={t('quotations.createNeeds', { permissions: missing.join(', ') })} />
      </Card>
    );
  }

  return <QuotationCreateForm />;
}

function QuotationCreateForm() {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const navigate = useNavigate();
  const canOverride = useCan()('Prices.Override');
  const create = useCreateQuotationMutation();
  const creation = useNonIdempotentCreate<CreateQuotationRequest, Quotation>((request, handlers) => create.mutate(request, handlers));
  const [formError, setFormError] = useState<unknown>(undefined);
  const header = useForm<HeaderForm>({
    defaultValues: { customer: null, dentistId: '', currency: 'ALL', patientReference: '', validUntil: '', notes: '' },
  });
  const lines = useForm<LinesFormValues>({ defaultValues: { lines: [newLine()] } });
  const customer = useWatch({ control: header.control, name: 'customer' });
  const currency = useWatch({ control: header.control, name: 'currency' });
  const watchedLines = useWatch({ control: lines.control, name: 'lines' });
  const preview = useQuotationLinePreview(customer?.id, currency, watchedLines);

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
      header.setValue('dentistId', '');
      clearManualPrices();
    }

    if (choice !== undefined) {
      // The customer's default currency is only a suggestion.
      header.setValue('currency', choice.defaultCurrency);
    }
  };

  const onRejected = (error: unknown) => {
    let marked = applyServerErrors(error, header.setError, {
      dentistId: t('orders.validation.dentist'),
      currency: t('customers.validation.currency'),
      patientReference: t('orders.validation.patientReference'),
      validUntil: t('quotations.validation.validUntil'),
      notes: t('orders.validation.notes'),
    });
    if (error instanceof ApiError && error.code === 'validation_failed' && Object.keys(error.errors).some((name) => name.toLowerCase() === 'customerid')) {
      header.setError('customer', { type: 'server', message: t('orders.validation.customer') });
      marked = true;
    }

    marked = applyLineErrors(error, lines.setError, t) || marked;
    if (!marked) {
      setFormError(error);
    }
  };

  const onSubmit = async () => {
    setFormError(undefined);
    lines.clearErrors('root');
    const [headerValid, linesValid] = await Promise.all([header.trigger(), lines.trigger()]);
    const values = header.getValues();
    if (!headerValid || !linesValid || values.customer === null) {
      return;
    }

    creation.submit(
      {
        customerId: values.customer.id,
        dentistId: values.dentistId === '' ? null : values.dentistId,
        currency: values.currency,
        patientReference: clean(values.patientReference),
        validUntil: values.validUntil === '' ? null : values.validUntil,
        notes: clean(values.notes),
        items: lines.getValues('lines').map((line) => lineRequest(line, values.currency)),
      },
      (quotation) => {
        void message.success(t('quotations.created'));
        void navigate(`/quotations/${quotation.id}`, { replace: true });
      },
      onRejected,
    );
  };

  const saveButton = (
    <Button type="primary" loading={create.isPending} disabled={create.isPending} onClick={creation.uncertain === undefined ? () => void onSubmit() : undefined}>
      {t('quotations.save')}
    </Button>
  );

  return (
    <Space orientation="vertical" size={16} style={{ width: '100%' }}>
      <Card>
        <Flex justify="space-between" align="center" wrap gap={12} style={{ marginBottom: 16 }}>
          <Typography.Title level={2} style={{ margin: 0 }}>
            {t('quotations.createTitle')}
          </Typography.Title>
          <Link to="/quotations">{t('quotations.back')}</Link>
        </Flex>
        {creation.uncertain !== undefined && <UncertainCreation error={creation.uncertain} />}
        {formError !== undefined && <Alert style={{ marginBottom: 16 }} type="error" showIcon role="alert" title={describeQuotationError(formError, t)} />}
        <Form layout="vertical" component={false}>
          <Row gutter={16}>
            <Col xs={24} md={12}>
              <FormField control={header.control} name="customer" id="quotation-customer" label={t('quotations.fields.customer')} rules={{ validate: (value) => value !== null || t('orders.validation.customer') }}>
                {(field) => <CustomerPicker id={field.id} status={field.status} value={field.value ?? undefined} onChange={onCustomer} />}
              </FormField>
            </Col>
            <Col xs={24} md={6}>
              <FormField control={header.control} name="currency" id="quotation-currency" label={t('quotations.fields.currency')} extra={t('orders.currencyHelp')}>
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
              <FormField control={header.control} name="dentistId" id="quotation-dentist" label={t('orders.fields.dentistOptional')}>
                {(field) => <DentistField id={field.id} customerId={customer?.id} value={field.value} onChange={field.onChange} status={field.status} />}
              </FormField>
            </Col>
            <Col xs={24} md={8}>
              <FormField
                control={header.control}
                name="patientReference"
                id="quotation-patient"
                label={t('orders.fields.patientReferenceOptional')}
                extra={t('orders.patientHelp')}
                rules={{ maxLength: { value: 100, message: t('orders.validation.patientReference') } }}
              >
                {(field) => <Input {...field} maxLength={100} autoComplete="off" />}
              </FormField>
            </Col>
            <Col xs={24} md={6}>
              <FormField
                control={header.control}
                name="validUntil"
                id="quotation-valid-until"
                label={t('quotations.fields.validUntilOptional')}
                extra={t('quotations.validUntilHelp')}
                rules={{ validate: (value) => value === '' || datePattern.test(value) || t('quotations.validation.validUntil') }}
              >
                {(field) => <Input {...field} type="date" />}
              </FormField>
            </Col>
            <Col xs={24}>
              <FormField control={header.control} name="notes" id="quotation-notes" label={t('orders.fields.notesOptional')} rules={{ maxLength: { value: 2000, message: t('orders.validation.notes') } }}>
                {(field) => <Input.TextArea {...field} rows={2} maxLength={2000} />}
              </FormField>
            </Col>
          </Row>
        </Form>
      </Card>
      <Card title={t('orders.lines.title')}>
        <Form layout="vertical" component={false}>
          <OrderLinesEditor form={lines} currency={currency} preview={preview} canOverride={canOverride} missingPriceHint={t('quotations.missingNoOverride')} />
        </Form>
      </Card>
      <Space wrap>
        {creation.uncertain === undefined ? (
          saveButton
        ) : (
          <Popconfirm
            title={t('quotations.uncertain.saveAgainTitle')}
            description={t('quotations.uncertain.saveAgainWarning')}
            okText={t('quotations.uncertain.saveAgain')}
            cancelText={t('common.cancel')}
            onConfirm={() => void onSubmit()}
          >
            {saveButton}
          </Popconfirm>
        )}
        <Link to="/quotations">
          <Button>{t('common.cancel')}</Button>
        </Link>
      </Space>
    </Space>
  );
}
