import { DeleteOutlined, PlusOutlined } from '@ant-design/icons';
import { Alert, Button, Card, Col, Flex, Form, Input, Row, Select, Space, Tag, Typography } from 'antd';
import { useEffect, useState, type ReactNode } from 'react';
import { Controller, useFieldArray, useWatch, type UseFormReturn } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { useProductsQuery } from '../catalog/catalogApi';
import { amountOf, amountRule, formatAmount } from '../catalog/money';
import { PriceValue } from '../catalog/PriceValue';
import type { Currency } from '../customers/customersApi';
import { FdiSelector } from './FdiSelector';
import { dentalArches, type DentalArch, type OrderItem, type OrderItemPrices, type OrderItemRequest, type PricePreviewItem } from './ordersApi';
import { fromMinor, lineTotalMinor } from './previewMoney';

/**
 * One editable line. `lineId` is the backend id of an existing line (its identity and price snapshot
 * stay with it); new lines have none. Lines are never matched by product: the same product may
 * appear on several lines.
 */
export interface LineForm {
  lineId: string | null;
  productId: string;
  productLabel: string;
  quantity: string;
  /** Set once the operator types a quantity; until then it follows the number of selected teeth. */
  quantityTouched: boolean;
  teeth: number[];
  arch: DentalArch | '';
  shade: string;
  /** An authorized manual unit price; empty means "use the suggested (or stored) price". */
  manualPrice: string;
  /** The stored snapshot of an existing line (null for new lines or without Prices.View). */
  snapshot: OrderItemPrices | null;
}

export interface LinesFormValues {
  lines: LineForm[];
}

export const maxLines = 100;
const maxQuantity = 1_000_000;

export function newLine(): LineForm {
  return { lineId: null, productId: '', productLabel: '', quantity: '1', quantityTouched: false, teeth: [], arch: '', shade: '', manualPrice: '', snapshot: null };
}

export function lineFromItem(item: OrderItem): LineForm {
  return {
    lineId: item.id,
    productId: item.productId,
    productLabel: `${item.productCode} · ${item.productName}`,
    quantity: String(item.quantity),
    quantityTouched: true,
    teeth: [...item.teeth],
    arch: item.arch ?? '',
    shade: item.shade ?? '',
    manualPrice: '',
    snapshot: item.prices ?? null,
  };
}

/** The request line: client totals, sources and snapshots are never sent; `unitPrice` only for a manual price. */
export function lineRequest(line: LineForm, currency: Currency): OrderItemRequest {
  const shade = line.shade.trim();
  return {
    ...(line.lineId === null ? {} : { id: line.lineId }),
    productId: line.productId,
    quantity: Number(line.quantity),
    teeth: line.teeth,
    arch: line.arch === '' ? null : line.arch,
    shade: shade.length === 0 ? null : shade,
    unitPrice: line.manualPrice.trim().length === 0 ? null : amountOf(line.manualPrice, currency),
  };
}

export function isQuantity(value: string): boolean {
  return /^\d+$/.test(value.trim()) && Number(value) > 0 && Number(value) <= maxQuantity;
}

/**
 * The unit price the backend would use for a line, for the preview: the manual price, else the
 * stored snapshot (existing lines are never repriced), else the current suggested price.
 */
function effectivePrice(line: LineForm, currency: Currency, preview: PricePreviewItem | undefined): number | null | undefined {
  const manual = line.manualPrice.trim();
  if (manual.length > 0) {
    const parsed = amountOf(manual, currency);
    return parsed ?? undefined;
  }

  if (line.snapshot !== null) {
    return line.snapshot.unitPrice;
  }

  return preview === undefined ? undefined : preview.suggestedPrice;
}

export interface PreviewState {
  readonly byProduct: ReadonlyMap<string, PricePreviewItem>;
  readonly loading: boolean;
  readonly failed: boolean;
}

/**
 * The order-line editor (T17), reusable for later documents: product, independent quantity, FDI teeth,
 * optional arch and shade, and price information. Requires Prices.View (its callers show it only
 * then); a manual price input appears only with Prices.Override. Every amount it shows for unsaved
 * lines is a preview; saved orders show the backend's snapshots and totals. Without `clinical`
 * (direct invoice lines, T25) the teeth, arch and shade inputs are left out.
 */
export function OrderLinesEditor({
  form,
  currency,
  preview,
  canOverride,
  disabled = false,
  missingPriceHint,
  clinical = true,
}: {
  form: UseFormReturn<LinesFormValues>;
  currency: Currency;
  preview: PreviewState;
  canOverride: boolean;
  disabled?: boolean;
  /** The document-specific text for a missing price without Prices.Override (defaults to the order's). */
  missingPriceHint?: string;
  /** Teeth, arch and shade per line (orders and quotations); false for invoice lines, which have none. */
  clinical?: boolean;
}) {
  const { t } = useTranslation();
  const { control, getValues, setValue, formState } = form;
  const { fields, append, remove } = useFieldArray({ control, name: 'lines' });
  const lines = useWatch({ control, name: 'lines' });

  const prices = lines.map((line) => (line.productId === '' ? null : effectivePrice(line, currency, preview.byProduct.get(line.productId))));
  const quantities = lines.map((line) => (isQuantity(line.quantity) ? Number(line.quantity) : undefined));
  const totals = lines.map((_, index) => {
    const price = prices[index];
    const quantity = quantities[index];
    return typeof price === 'number' && quantity !== undefined ? lineTotalMinor(quantity, price, currency) : undefined;
  });
  const complete = lines.length > 0 && totals.every((total) => total !== undefined);
  const total = complete ? fromMinor(totals.reduce<bigint>((sum, value) => sum + (value ?? 0n), 0n), currency) : undefined;

  return (
    <Space orientation="vertical" size={12} style={{ width: '100%' }}>
      {fields.map((field, index) => {
        const line = lines[index] ?? field;
        const existing = line.lineId !== null;
        const productPreview = line.productId === '' ? undefined : preview.byProduct.get(line.productId);
        const minor = totals[index];
        const lineTotal = minor === undefined ? undefined : fromMinor(minor, currency);
        return (
          <Card key={field.id} size="small" role="group" aria-label={t('orders.lines.line', { number: index + 1 })}>
            <Row gutter={[12, 4]}>
              <Col xs={24} lg={10}>
                <Controller
                  control={control}
                  name={`lines.${index}.productId`}
                  rules={{ validate: (value) => value !== '' || t('orders.validation.product') }}
                  render={({ field: product, fieldState }) => (
                    <Form.Item label={t('orders.lines.product')} htmlFor={`line-${index}-product`} required validateStatus={fieldState.error === undefined ? undefined : 'error'} help={fieldState.error?.message}>
                      {existing ? (
                        <Typography.Text id={`line-${index}-product`}>{line.productLabel}</Typography.Text>
                      ) : (
                        <ProductPicker
                          id={`line-${index}-product`}
                          value={product.value === '' ? undefined : { id: product.value, label: line.productLabel }}
                          disabled={disabled}
                          status={fieldState.error === undefined ? undefined : 'error'}
                          onChange={(id, label) => {
                            setValue(`lines.${index}.productLabel`, label);
                            setValue(`lines.${index}.manualPrice`, '');
                            product.onChange(id);
                          }}
                        />
                      )}
                    </Form.Item>
                  )}
                />
              </Col>
              <Col xs={12} lg={4}>
                <Controller
                  control={control}
                  name={`lines.${index}.quantity`}
                  rules={{ validate: (value) => isQuantity(value) || t('orders.validation.quantity') }}
                  render={({ field: quantity, fieldState }) => (
                    <Form.Item label={t('orders.lines.quantity')} htmlFor={`line-${index}-quantity`} required validateStatus={fieldState.error === undefined ? undefined : 'error'} help={fieldState.error?.message}>
                      <Input
                        id={`line-${index}-quantity`}
                        inputMode="numeric"
                        autoComplete="off"
                        disabled={disabled}
                        value={quantity.value}
                        onBlur={quantity.onBlur}
                        onChange={(event) => {
                          setValue(`lines.${index}.quantityTouched`, true);
                          quantity.onChange(event.target.value);
                        }}
                      />
                    </Form.Item>
                  )}
                />
              </Col>
              {clinical && (
                <>
                  <Col xs={12} lg={4}>
                    <Controller
                      control={control}
                      name={`lines.${index}.arch`}
                      render={({ field: arch, fieldState }) => (
                        <Form.Item label={t('orders.lines.arch')} htmlFor={`line-${index}-arch`} validateStatus={fieldState.error === undefined ? undefined : 'error'} help={fieldState.error?.message}>
                          <Select<DentalArch | ''>
                            id={`line-${index}-arch`}
                            value={arch.value}
                            disabled={disabled}
                            onChange={arch.onChange}
                            options={[{ value: '', label: t('orders.arch.none') }, ...dentalArches.map((value) => ({ value, label: t(`orders.arch.${value}`) }))]}
                          />
                        </Form.Item>
                      )}
                    />
                  </Col>
                  <Col xs={24} lg={6}>
                    <Controller
                      control={control}
                      name={`lines.${index}.shade`}
                      rules={{ maxLength: { value: 20, message: t('orders.validation.shade') } }}
                      render={({ field: shade, fieldState }) => (
                        <Form.Item label={t('orders.lines.shade')} htmlFor={`line-${index}-shade`} validateStatus={fieldState.error === undefined ? undefined : 'error'} help={fieldState.error?.message}>
                          <Input id={`line-${index}-shade`} {...shade} maxLength={20} autoComplete="off" disabled={disabled} placeholder={t('orders.lines.shadePlaceholder')} />
                        </Form.Item>
                      )}
                    />
                  </Col>
                  <Col xs={24}>
                    <Controller
                      control={control}
                      name={`lines.${index}.teeth`}
                      render={({ field: teeth, fieldState }) => (
                        <Form.Item label={t('orders.lines.teeth')} validateStatus={fieldState.error === undefined ? undefined : 'error'} help={fieldState.error?.message ?? t('orders.lines.teethHelp')}>
                          <FdiSelector
                            label={t('orders.lines.teethFor', { number: index + 1 })}
                            value={teeth.value}
                            disabled={disabled}
                            onChange={(selected) => {
                              teeth.onChange(selected);
                              // The number of teeth suggests the quantity until the operator sets one.
                              if (!getValues(`lines.${index}.quantityTouched`) && selected.length > 0) {
                                setValue(`lines.${index}.quantity`, String(selected.length), { shouldValidate: true });
                              }
                            }}
                          />
                        </Form.Item>
                      )}
                    />
                  </Col>
                </>
              )}
              <Col xs={24}>
                <LinePrice
                  index={index}
                  form={form}
                  line={line}
                  currency={currency}
                  preview={productPreview}
                  previewState={preview}
                  canOverride={canOverride}
                  disabled={disabled}
                  lineTotal={lineTotal}
                  missingPriceHint={missingPriceHint}
                />
              </Col>
            </Row>
            {!disabled && (
              <Flex justify="end">
                <Button danger type="link" icon={<DeleteOutlined />} disabled={fields.length <= 1} onClick={() => remove(index)} aria-label={t('orders.lines.removeFor', { number: index + 1 })}>
                  {t('orders.lines.remove')}
                </Button>
              </Flex>
            )}
          </Card>
        );
      })}
      {formState.errors.root?.lines?.message !== undefined && <Alert type="error" showIcon role="alert" title={formState.errors.root.lines.message} />}
      <Flex justify="space-between" align="center" wrap gap={12}>
        {!disabled ? (
          <Button icon={<PlusOutlined />} disabled={fields.length >= maxLines} onClick={() => append(newLine())}>
            {t('orders.lines.add')}
          </Button>
        ) : (
          <span />
        )}
        <div aria-live="polite">
          <Typography.Text strong>{t('orders.preview.total')} </Typography.Text>
          {total === undefined ? (
            <Typography.Text type="secondary">{t(complete ? 'orders.preview.tooLarge' : 'orders.preview.incomplete')}</Typography.Text>
          ) : (
            <Typography.Text strong>{formatAmount(total, currency)}</Typography.Text>
          )}
          <div>
            <Typography.Text type="secondary" style={{ fontSize: 12 }}>
              {t('orders.preview.notice')}
            </Typography.Text>
          </div>
        </div>
      </Flex>
    </Space>
  );
}

/** The price part of a line: stored snapshot or current suggestion, manual override and the preview line total. */
function LinePrice({
  index,
  form,
  line,
  currency,
  preview,
  previewState,
  canOverride,
  disabled,
  lineTotal,
  missingPriceHint,
}: {
  index: number;
  form: UseFormReturn<LinesFormValues>;
  line: LineForm;
  currency: Currency;
  preview: PricePreviewItem | undefined;
  previewState: PreviewState;
  canOverride: boolean;
  disabled: boolean;
  lineTotal: number | undefined;
  missingPriceHint: string | undefined;
}) {
  const { t } = useTranslation();
  const manual = line.manualPrice.trim().length > 0;

  let suggestion: ReactNode;
  if (line.snapshot !== null) {
    suggestion = (
      <Space size={4} wrap>
        <Typography.Text type="secondary">{t('orders.lines.storedPrice')}</Typography.Text>
        <PriceValue value={line.snapshot.unitPrice} currency={currency} />
        <Tag>{t(`orders.source.${line.snapshot.priceSource}`)}</Tag>
      </Space>
    );
  } else if (line.productId === '') {
    suggestion = <Typography.Text type="secondary">{t('orders.lines.chooseProduct')}</Typography.Text>;
  } else if (preview === undefined) {
    suggestion = <Typography.Text type="secondary">{t(previewState.failed ? 'orders.preview.failed' : 'orders.preview.loading')}</Typography.Text>;
  } else if (preview.suggestedPrice === null) {
    suggestion = (
      <Space size={4} wrap>
        <Tag color="warning">{t('catalog.prices.missing')}</Tag>
        <Typography.Text type="secondary">{canOverride ? t('orders.lines.missingManual') : (missingPriceHint ?? t('orders.lines.missingNoOverride'))}</Typography.Text>
      </Space>
    );
  } else {
    suggestion = (
      <Space size={4} wrap>
        <Typography.Text type="secondary">{t('orders.lines.suggestedPrice')}</Typography.Text>
        <PriceValue value={preview.suggestedPrice} currency={currency} />
        {preview.source !== null && <Tag color={preview.source === 'Customer' ? 'blue' : undefined}>{t(`orders.source.${preview.source}`)}</Tag>}
        {preview.source === 'Customer' && (
          <Typography.Text type="secondary" style={{ fontSize: 12 }}>
            {t('orders.lines.standardWas')} <PriceValue value={preview.standardPrice} currency={currency} />
          </Typography.Text>
        )}
      </Space>
    );
  }

  return (
    <Flex wrap gap={12} align="center" justify="space-between">
      <Space orientation="vertical" size={4}>
        {suggestion}
        {canOverride && (
          <Controller
            control={form.control}
            name={`lines.${index}.manualPrice`}
            rules={{ validate: (value) => amountRule(currency, t)(value) }}
            render={({ field, fieldState }) => (
              <Form.Item
                style={{ marginBottom: 0 }}
                label={t('orders.lines.manualPrice')}
                htmlFor={`line-${index}-manual`}
                validateStatus={fieldState.error === undefined ? undefined : 'error'}
                help={fieldState.error?.message}
              >
                <Space.Compact>
                  <Input
                    id={`line-${index}-manual`}
                    {...field}
                    inputMode="decimal"
                    autoComplete="off"
                    disabled={disabled}
                    suffix={currency}
                    placeholder={t('orders.lines.manualPlaceholder')}
                    style={{ width: 200 }}
                  />
                  {manual && !disabled && (
                    <Button onClick={() => form.setValue(`lines.${index}.manualPrice`, '', { shouldValidate: true })}>{t('orders.lines.resetManual')}</Button>
                  )}
                </Space.Compact>
              </Form.Item>
            )}
          />
        )}
        {manual && <Tag color="purple">{t('orders.lines.manualTag')}</Tag>}
      </Space>
      <div>
        <Typography.Text type="secondary">{t('orders.preview.lineTotal')} </Typography.Text>
        {lineTotal === undefined ? <Typography.Text type="secondary">—</Typography.Text> : <Typography.Text>{formatAmount(lineTotal, currency)}</Typography.Text>}
      </div>
    </Flex>
  );
}

const productLookupSize = 20;

/** Active products, searched on the server one page at a time (never the whole catalog). */
function ProductPicker({
  id,
  value,
  onChange,
  disabled,
  status,
}: {
  id: string;
  value: { id: string; label: string } | undefined;
  onChange: (id: string, label: string) => void;
  disabled: boolean;
  status: 'error' | undefined;
}) {
  const { t } = useTranslation();
  const [typed, setTyped] = useState('');
  const [search, setSearch] = useState('');
  const products = useProductsQuery({ page: 1, pageSize: productLookupSize, search, categoryId: undefined, isActive: true });

  useEffect(() => {
    const timer = setTimeout(() => setSearch(typed), 300);
    return () => clearTimeout(timer);
  }, [typed]);

  const options = (products.data?.items ?? []).map((product) => ({ value: product.id, label: `${product.code} · ${product.name}` }));
  if (value !== undefined && !options.some((option) => option.value === value.id)) {
    options.unshift({ value: value.id, label: value.label });
  }

  return (
    <Select<string>
      id={id}
      value={value?.id}
      disabled={disabled}
      status={status}
      showSearch={{ filterOption: false, onSearch: setTyped }}
      placeholder={t('orders.lines.productSearch')}
      loading={products.isFetching}
      notFoundContent={products.isError ? t('orders.lookup.failed') : t('customerPrices.noProducts')}
      options={options}
      onChange={(selected) => onChange(selected, options.find((option) => option.value === selected)?.label ?? '')}
    />
  );
}
