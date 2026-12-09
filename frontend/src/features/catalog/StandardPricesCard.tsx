import { Alert, App, Button, Card, Col, Form, Input, Row, Space, Typography } from 'antd';
import { useEffect, useState } from 'react';
import { useForm } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../shared/api/apiError';
import { FormField } from '../../shared/forms/FormField';
import { applyServerErrors } from '../../shared/forms/serverErrors';
import { describeError } from '../../shared/ui/errorMessages';
import { useCan } from '../auth/AuthProvider';
import { useUpdateStandardPricesMutation, type Product } from './catalogApi';
import { amountOf, amountRule, amountText } from './money';
import { PriceValue } from './PriceValue';

interface PricesForm {
  all: string;
  eur: string;
}

/**
 * Standard prices (D007): independent ALL and EUR amounts, never converted. An empty field removes
 * that currency's price (missing, never zero); "0" is a real price. Shown only with Prices.View;
 * changed only with Prices.Manage, through their own endpoint (not the product data form).
 *
 * Prices.Manage without Prices.View can't change prices here: the endpoint replaces both
 * currencies, and without seeing the current values a save could overwrite a hidden price.
 */
export function StandardPricesCard({ product, onReload }: { product: Product; onReload: () => void }) {
  const { t } = useTranslation();
  const can = useCan();
  const canView = can('Prices.View');
  const canManage = can('Prices.Manage');

  if (!canView) {
    return canManage ? (
      <Card>
        <Typography.Title level={3} style={{ marginTop: 0 }}>
          {t('catalog.prices.title')}
        </Typography.Title>
        <Alert type="info" showIcon title={t('catalog.prices.needsView')} />
      </Card>
    ) : null;
  }

  return (
    <Card>
      <Typography.Title level={3} style={{ marginTop: 0 }}>
        {t('catalog.prices.title')}
      </Typography.Title>
      <Typography.Paragraph type="secondary">{t('catalog.prices.help')}</Typography.Paragraph>
      {product.prices === undefined ? (
        <Alert type="info" showIcon title={t('catalog.prices.hiddenNotice')} />
      ) : canManage ? (
        <PricesEditor product={product} prices={product.prices} onReload={onReload} />
      ) : (
        <Space size={32} wrap>
          <span>
            <Typography.Text strong>{t('catalog.prices.label', { currency: 'ALL' })}: </Typography.Text>
            <PriceValue value={product.prices.all} currency="ALL" />
          </span>
          <span>
            <Typography.Text strong>{t('catalog.prices.label', { currency: 'EUR' })}: </Typography.Text>
            <PriceValue value={product.prices.eur} currency="EUR" />
          </span>
        </Space>
      )}
    </Card>
  );
}

function PricesEditor({ product, prices, onReload }: { product: Product; prices: NonNullable<Product['prices']>; onReload: () => void }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const update = useUpdateStandardPricesMutation(product.id);
  const [formError, setFormError] = useState<unknown>(undefined);
  const toForm = (): PricesForm => ({ all: amountText(prices.all, 'ALL'), eur: amountText(prices.eur, 'EUR') });
  const { control, handleSubmit, reset, setError } = useForm<PricesForm>({ defaultValues: toForm() });

  useEffect(() => {
    reset({ all: amountText(prices.all, 'ALL'), eur: amountText(prices.eur, 'EUR') });
  }, [reset, prices.all, prices.eur]);

  const onSubmit = (values: PricesForm) => {
    setFormError(undefined);
    update.mutate(
      { all: amountOf(values.all, 'ALL'), eur: amountOf(values.eur, 'EUR'), version: product.version },
      {
        onSuccess: () => void message.success(t('catalog.prices.saved')),
        onError: (error) => {
          const marked = applyServerErrors(error, setError, { all: t('catalog.validation.amountScaleALL'), eur: t('catalog.validation.amountScaleEUR') });
          if (!marked) {
            setFormError(error);
          }
        },
      },
    );
  };

  const conflict = formError instanceof ApiError && formError.code === 'concurrency_conflict';

  return (
    <form noValidate onSubmit={(event) => void handleSubmit(onSubmit)(event)}>
      {formError !== undefined && (
        <Alert
          style={{ marginBottom: 16 }}
          type="error"
          showIcon
          role="alert"
          title={describeError(formError, t)}
          action={
            conflict ? (
              <Button
                size="small"
                onClick={() => {
                  setFormError(undefined);
                  onReload();
                }}
              >
                {t('common.reload')}
              </Button>
            ) : undefined
          }
        />
      )}
      <Form layout="vertical" component={false}>
        <Row gutter={16}>
          {(['ALL', 'EUR'] as const).map((currency) => (
            <Col xs={24} md={8} key={currency}>
              <FormField
                control={control}
                name={currency === 'ALL' ? 'all' : 'eur'}
                id={`price-${currency}`}
                label={t('catalog.prices.label', { currency })}
                extra={t(currency === 'ALL' ? 'catalog.prices.helpALL' : 'catalog.prices.helpEUR')}
                rules={{ validate: amountRule(currency, t) }}
              >
                {(field) => <Input {...field} inputMode="decimal" autoComplete="off" suffix={currency} placeholder={t('catalog.prices.emptyPlaceholder')} />}
              </FormField>
            </Col>
          ))}
        </Row>
      </Form>
      <Button type="primary" htmlType="submit" loading={update.isPending}>
        {t('catalog.prices.save')}
      </Button>
    </form>
  );
}
