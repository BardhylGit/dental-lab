import { Alert, App, Button, Card, Col, Descriptions, Flex, Form, Input, Popconfirm, Row, Space, Typography } from 'antd';
import { useState } from 'react';
import { useForm } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { Link, useNavigate, useParams } from 'react-router';
import { FormField } from '../../shared/forms/FormField';
import { applyServerErrors } from '../../shared/forms/serverErrors';
import { ErrorState, LoadingState } from '../../shared/ui/States';
import { useCan } from '../auth/AuthProvider';
import { useOrderQuery, type Order } from '../orders/ordersApi';
import { OrderStatusTag } from '../orders/OrderStatusTag';
import { describeQuotationError } from './quotationErrors';
import { useCreateQuotationFromOrderMutation, type CreateQuotationFromOrderRequest, type Quotation } from './quotationsApi';
import { UncertainCreation } from './UncertainCreation';
import { clean, useNonIdempotentCreate } from './useNonIdempotentCreate';

interface FromOrderForm {
  validUntil: string;
  notes: string;
}

const datePattern = /^\d{4}-\d{2}-\d{2}$/;

/**
 * `/quotations/from-order/:orderId` (Quotations.Manage; reading the order needs Orders.View and the
 * copied prices Prices.View): a draft quotation copying the order's customer, dentist, patient
 * reference, currency and lines with their stored price snapshots (never repriced). Every order status
 * except Cancelled is accepted (the backend checks it again).
 */
export function QuotationFromOrderPage() {
  const { t } = useTranslation();
  const { orderId } = useParams();
  const can = useCan();
  const missing = [
    ...(can('Orders.View') ? [] : [t('permissions.Orders.View')]),
    ...(can('Prices.View') ? [] : [t('permissions.Prices.View')]),
  ];

  if (missing.length > 0) {
    return (
      <Card>
        <Typography.Title level={2} style={{ marginTop: 0 }}>
          {t('quotations.fromOrderTitle')}
        </Typography.Title>
        <Alert type="info" showIcon title={t('quotations.createNeeds', { permissions: missing.join(', ') })} />
      </Card>
    );
  }

  return <FromOrder orderId={orderId} />;
}

function FromOrder({ orderId }: { orderId: string | undefined }) {
  const order = useOrderQuery(orderId);
  if (order.data === undefined) {
    return order.isError ? <ErrorState error={order.error} onRetry={() => void order.refetch()} /> : <LoadingState />;
  }

  return <FromOrderForm order={order.data} />;
}

function FromOrderForm({ order }: { order: Order }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const navigate = useNavigate();
  const create = useCreateQuotationFromOrderMutation();
  const creation = useNonIdempotentCreate<CreateQuotationFromOrderRequest, Quotation>((request, handlers) => create.mutate(request, handlers));
  const [formError, setFormError] = useState<unknown>(undefined);
  const form = useForm<FromOrderForm>({ defaultValues: { validUntil: '', notes: '' } });
  const cancelled = order.status === 'Cancelled';

  const onSubmit = form.handleSubmit((values) => {
    setFormError(undefined);
    creation.submit(
      { orderId: order.id, validUntil: values.validUntil === '' ? null : values.validUntil, notes: clean(values.notes) },
      (quotation) => {
        void message.success(t('quotations.created'));
        void navigate(`/quotations/${quotation.id}`, { replace: true });
      },
      (error) => {
        const marked = applyServerErrors(error, form.setError, { validUntil: t('quotations.validation.validUntil'), notes: t('orders.validation.notes') });
        if (!marked) {
          setFormError(error);
        }
      },
    );
  });

  const saveButton = (
    <Button type="primary" loading={create.isPending} disabled={create.isPending || cancelled} onClick={creation.uncertain === undefined ? () => void onSubmit() : undefined}>
      {t('quotations.fromOrderSave')}
    </Button>
  );

  return (
    <Card>
      <Flex justify="space-between" align="center" wrap gap={12} style={{ marginBottom: 16 }}>
        <Typography.Title level={2} style={{ margin: 0 }}>
          {t('quotations.fromOrderTitle')}
        </Typography.Title>
        <Link to={`/orders/${order.id}`}>{t('quotations.backToOrder')}</Link>
      </Flex>
      {creation.uncertain !== undefined && <UncertainCreation error={creation.uncertain} />}
      {formError !== undefined && <Alert style={{ marginBottom: 16 }} type="error" showIcon role="alert" title={describeQuotationError(formError, t)} />}
      {cancelled && <Alert style={{ marginBottom: 16 }} type="info" showIcon title={t('errors.quotationSourceOrderCancelled')} />}
      <Descriptions column={{ xs: 1, md: 2 }} size="small" style={{ marginBottom: 16 }}>
        <Descriptions.Item label={t('quotations.sourceOrder')}>{order.number}</Descriptions.Item>
        <Descriptions.Item label={t('orders.fields.status')}>
          <OrderStatusTag status={order.status} />
        </Descriptions.Item>
        <Descriptions.Item label={t('quotations.fields.customer')}>{order.customer.name}</Descriptions.Item>
        <Descriptions.Item label={t('quotations.fields.currency')}>{order.currency}</Descriptions.Item>
      </Descriptions>
      <Typography.Paragraph type="secondary">{t('quotations.fromOrderExplain')}</Typography.Paragraph>
      <Form layout="vertical" component={false}>
        <Row gutter={16}>
          <Col xs={24} md={8}>
            <FormField
              control={form.control}
              name="validUntil"
              id="from-order-valid-until"
              label={t('quotations.fields.validUntilOptional')}
              extra={t('quotations.validUntilHelp')}
              rules={{ validate: (value) => value === '' || datePattern.test(value) || t('quotations.validation.validUntil') }}
            >
              {(field) => <Input {...field} type="date" />}
            </FormField>
          </Col>
          <Col xs={24}>
            <FormField control={form.control} name="notes" id="from-order-notes" label={t('orders.fields.notesOptional')} rules={{ maxLength: { value: 2000, message: t('orders.validation.notes') } }}>
              {(field) => <Input.TextArea {...field} rows={2} maxLength={2000} />}
            </FormField>
          </Col>
        </Row>
      </Form>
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
        <Link to={`/orders/${order.id}`}>
          <Button>{t('common.cancel')}</Button>
        </Link>
      </Space>
    </Card>
  );
}
