import { Alert, App, Button, Card, Col, Flex, Form, Input, Popconfirm, Row, Segmented, Select, Space, Table, Tag, Typography } from 'antd';
import { useEffect, useRef, useState } from 'react';
import { useForm, useWatch } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { Link, useNavigate, useSearchParams } from 'react-router';
import { ApiError } from '../../shared/api/apiError';
import { FormField } from '../../shared/forms/FormField';
import { applyServerErrors } from '../../shared/forms/serverErrors';
import { useCan } from '../auth/AuthProvider';
import type { Permission } from '../auth/permissions';
import { formatAmount } from '../catalog/money';
import { PriceValue } from '../catalog/PriceValue';
import { currencies, type Currency } from '../customers/customersApi';
import { formatDate } from '../orders/orderDates';
import { applyLineErrors } from '../orders/orderErrors';
import { OrderLinesEditor, newLine, type LinesFormValues } from '../orders/OrderLinesEditor';
import { CustomerPicker, DentistField, type CustomerChoice } from '../orders/OrderLookups';
import { useOrderQuery, type Order, type PartyReference } from '../orders/ordersApi';
import { OrderStatusTag } from '../orders/OrderStatusTag';
import { fromMinor, toMinor } from '../orders/previewMoney';
import { UncertainCreation } from '../quotations/UncertainCreation';
import { clean, useNonIdempotentCreate } from '../quotations/useNonIdempotentCreate';
import { describeInvoiceError } from './invoiceErrors';
import { invoiceLineRequest } from './invoiceRules';
import {
  maxInvoiceOrders,
  useCreateInvoiceFromOrdersMutation,
  useCreateInvoiceMutation,
  useEligibleOrdersQuery,
  type CreateInvoiceFromOrdersRequest,
  type CreateInvoiceRequest,
  type EligibleOrder,
  type EligibleOrderParams,
  type Invoice,
} from './invoicesApi';
import { useInvoiceLinePreview } from './useInvoiceLinePreview';

type Mode = 'orders' | 'direct';

/** What each mode needs besides Invoices.Create (the route): both are priced documents. */
const modeNeeds: Readonly<Record<Mode, readonly Permission[]>> = {
  orders: ['Prices.View', 'Orders.View'],
  direct: ['Prices.View', 'Customers.View', 'Products.View'],
};

/**
 * `/invoices/new` (Invoices.Create): one creation form with two modes. "From orders" selects whole
 * Ready/Delivered orders that are not on an active invoice (one order: individual invoice; several of
 * one customer and currency: consolidated); "direct" enters lines priced by the server. Both create a
 * draft, which consumes no number and reserves nothing; issuing happens on the draft after review.
 * `?mode=` keeps the mode in the address, `?orderId=` preselects an order (from the order details).
 */
export function InvoiceCreatePage() {
  const { t } = useTranslation();
  const can = useCan();
  const [searchParams, setSearchParams] = useSearchParams();
  const missing = (mode: Mode) => modeNeeds[mode].filter((permission) => !can(permission));
  const requested = searchParams.get('mode');
  const mode: Mode = requested === 'direct' || requested === 'orders' ? requested : missing('orders').length === 0 ? 'orders' : 'direct';
  const preselectedOrderId = searchParams.get('orderId') ?? undefined;
  const needs = missing(mode);

  return (
    <Space orientation="vertical" size={16} style={{ width: '100%' }}>
      <Card>
        <Flex justify="space-between" align="center" wrap gap={12} style={{ marginBottom: 16 }}>
          <Typography.Title level={2} style={{ margin: 0 }}>
            {t('invoices.createTitle')}
          </Typography.Title>
          <Link to="/invoices">{t('invoices.back')}</Link>
        </Flex>
        <Segmented<Mode>
          aria-label={t('invoices.mode.label')}
          value={mode}
          onChange={(next) => setSearchParams({ mode: next }, { replace: true })}
          options={[
            { value: 'orders', label: t('invoices.mode.orders') },
            { value: 'direct', label: t('invoices.mode.direct') },
          ]}
        />
        <Typography.Paragraph type="secondary" style={{ marginTop: 12, marginBottom: 0 }}>
          {t(mode === 'orders' ? 'invoices.mode.ordersHelp' : 'invoices.mode.directHelp')}
        </Typography.Paragraph>
      </Card>
      {needs.length > 0 ? (
        <Alert type="info" showIcon title={t('invoices.createNeeds', { permissions: needs.map((permission) => t(`permissions.${permission}`)).join(', ') })} />
      ) : mode === 'orders' ? (
        <FromOrdersForm key="orders" preselectedOrderId={preselectedOrderId} />
      ) : (
        <DirectForm key="direct" />
      )}
    </Space>
  );
}

/** Draft creation is not idempotent: shared save button with the "may already exist" confirmation. */
function SaveButton({ label, pending, uncertain, onSave }: { label: string; pending: boolean; uncertain: boolean; onSave: () => void }) {
  const { t } = useTranslation();
  const button = (
    <Button type="primary" loading={pending} disabled={pending} onClick={uncertain ? undefined : onSave}>
      {label}
    </Button>
  );

  return (
    <Space wrap>
      {uncertain ? (
        <Popconfirm
          title={t('invoices.uncertain.saveAgainTitle')}
          description={t('invoices.uncertain.saveAgainWarning')}
          okText={t('quotations.uncertain.saveAgain')}
          cancelText={t('common.cancel')}
          onConfirm={onSave}
        >
          {button}
        </Popconfirm>
      ) : (
        button
      )}
      <Link to="/invoices">
        <Button>{t('common.cancel')}</Button>
      </Link>
    </Space>
  );
}

function InvoiceUncertainCreation({ error }: { error: unknown }) {
  const { t } = useTranslation();
  return (
    <UncertainCreation
      error={error}
      title={t('invoices.uncertain.title')}
      description={t('invoices.uncertain.description')}
      listPath="/invoices"
      listLabel={t('invoices.uncertain.checkList')}
    />
  );
}

const orderPageSize = 10;

/** An order shown on its details page, as a selectable eligible order (null when it can't be invoiced now). */
function asEligible(order: Order): EligibleOrder | null {
  if ((order.status !== 'Ready' && order.status !== 'Delivered') || order.invoiced === true) {
    return null;
  }

  return {
    id: order.id,
    number: order.number,
    customer: order.customer,
    status: order.status,
    receivedDate: order.receivedDate,
    currency: order.currency,
    itemCount: order.items.length,
    ...(order.total === undefined ? {} : { total: order.total }),
  };
}

/** Σ of the selected orders' stored totals, exactly (minor units), for the preview only; undefined if any is missing. */
function previewTotal(orders: readonly EligibleOrder[], currency: Currency): number | undefined {
  if (orders.length === 0 || orders.some((order) => order.total === undefined)) {
    return undefined;
  }

  return fromMinor(
    orders.reduce((sum, order) => sum + toMinor(order.total ?? 0, currency), 0n),
    currency,
  );
}

/**
 * Selection of whole eligible orders, kept across pages and searches (in memory). The first selected
 * order fixes the customer and the currency: the list is then filtered to them on the server, so orders
 * of another customer or currency can't be mixed (the backend checks it again). At most 50 orders.
 */
function FromOrdersForm({ preselectedOrderId }: { preselectedOrderId: string | undefined }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const navigate = useNavigate();
  const canFilterCustomers = useCan()('Customers.View');
  const create = useCreateInvoiceFromOrdersMutation();
  const creation = useNonIdempotentCreate<CreateInvoiceFromOrdersRequest, Invoice>((request, handlers) => create.mutate(request, handlers));
  const [selected, setSelected] = useState<ReadonlyMap<string, EligibleOrder>>(new Map());
  const [customer, setCustomer] = useState<PartyReference | undefined>(undefined);
  const [currency, setCurrency] = useState<Currency | undefined>(undefined);
  const [search, setSearch] = useState('');
  const [paging, setPaging] = useState({ page: 1, pageSize: orderPageSize });
  const [formError, setFormError] = useState<unknown>(undefined);
  const form = useForm<{ notes: string }>({ defaultValues: { notes: '' } });

  const selectedOrders = [...selected.values()];
  const anchor = selectedOrders[0];
  const params: EligibleOrderParams = {
    ...paging,
    search,
    customerId: anchor?.customer.id ?? customer?.id,
    currency: anchor?.currency ?? currency,
  };
  const eligible = useEligibleOrdersQuery(params);

  // An order chosen on its details page is preselected once, if it can be invoiced now.
  const preselected = useOrderQuery(preselectedOrderId);
  const applied = useRef(false);
  const preselectedOrder = preselected.data === undefined ? undefined : asEligible(preselected.data);
  useEffect(() => {
    if (applied.current || preselectedOrder === undefined || preselectedOrder === null) {
      return;
    }

    applied.current = true;
    setSelected(new Map([[preselectedOrder.id, preselectedOrder]]));
  }, [preselectedOrder]);

  const matchesAnchor = (order: EligibleOrder, first: EligibleOrder | undefined) =>
    first === undefined || (order.customer.id === first.customer.id && order.currency === first.currency);

  const toggle = (orders: readonly EligibleOrder[], checked: boolean) => {
    setSelected((current) => {
      const next = new Map(current);
      for (const order of orders) {
        if (!checked) {
          next.delete(order.id);
          continue;
        }

        const first = next.values().next().value;
        if (!next.has(order.id) && next.size < maxInvoiceOrders && matchesAnchor(order, first)) {
          next.set(order.id, order);
        }
      }

      return next;
    });
    // The customer and currency filters follow the selection: back to the first page.
    setPaging((current) => ({ ...current, page: 1 }));
  };

  const onSubmit = form.handleSubmit((values) => {
    setFormError(undefined);
    if (selected.size === 0) {
      return;
    }

    creation.submit(
      { orderIds: [...selected.keys()], notes: clean(values.notes) },
      (invoice) => {
        void message.success(t('invoices.created'));
        void navigate(`/invoices/${invoice.id}`, { replace: true });
      },
      (error) => {
        const marked = applyServerErrors(error, form.setError, { notes: t('orders.validation.notes') });
        if (!marked) {
          setFormError(error);
        }

        // The orders may have changed meanwhile: show the current eligible list (the selection stays as it is).
        void eligible.refetch();
      },
    );
  });

  const total = anchor === undefined ? undefined : previewTotal(selectedOrders, anchor.currency);

  return (
    <Space orientation="vertical" size={16} style={{ width: '100%' }}>
      <Card title={t('invoices.fromOrders.title')}>
        {creation.uncertain !== undefined && <InvoiceUncertainCreation error={creation.uncertain} />}
        {preselectedOrder === null && preselected.data !== undefined && (
          <Alert style={{ marginBottom: 16 }} type="warning" showIcon title={t('invoices.fromOrders.preselectedNotEligible', { number: preselected.data.number })} />
        )}
        <Flex wrap gap={12} style={{ marginBottom: 16 }}>
          <Input.Search
            aria-label={t('invoices.fromOrders.search')}
            placeholder={t('invoices.fromOrders.search')}
            allowClear
            style={{ maxWidth: 260 }}
            onSearch={(value) => {
              setSearch(value);
              setPaging((current) => ({ ...current, page: 1 }));
            }}
          />
          {canFilterCustomers && anchor === undefined && (
            <CustomerPicker
              ariaLabel={t('invoices.filters.customer')}
              placeholder={t('orders.filters.allCustomers')}
              activeOnly={false}
              allowClear
              style={{ width: 240 }}
              value={customer}
              onChange={(choice) => {
                setCustomer(choice === undefined ? undefined : { id: choice.id, name: choice.name });
                setPaging((current) => ({ ...current, page: 1 }));
              }}
            />
          )}
          <Select<Currency | 'all'>
            aria-label={t('invoices.filters.currency')}
            value={anchor?.currency ?? currency ?? 'all'}
            disabled={anchor !== undefined}
            style={{ width: 150 }}
            onChange={(value) => {
              setCurrency(value === 'all' ? undefined : value);
              setPaging((current) => ({ ...current, page: 1 }));
            }}
            options={[{ value: 'all', label: t('quotations.filters.allCurrencies') }, ...currencies.map((value) => ({ value, label: t(`customers.currencies.${value}`) }))]}
          />
        </Flex>
        {anchor !== undefined && (
          <Typography.Paragraph type="secondary">{t('invoices.fromOrders.locked', { customer: anchor.customer.name, currency: anchor.currency })}</Typography.Paragraph>
        )}
        {eligible.isError && eligible.data === undefined ? (
          <Alert type="error" showIcon role="alert" title={describeInvoiceError(eligible.error, t)} />
        ) : (
          <Table<EligibleOrder>
            rowKey="id"
            size="small"
            loading={eligible.isFetching}
            dataSource={eligible.data?.items ?? []}
            locale={{ emptyText: t('invoices.fromOrders.empty') }}
            scroll={{ x: true }}
            rowSelection={{
              selectedRowKeys: [...selected.keys()],
              preserveSelectedRowKeys: true,
              getCheckboxProps: (order) => ({
                disabled: !selected.has(order.id) && (selected.size >= maxInvoiceOrders || !matchesAnchor(order, anchor)),
                'aria-label': t('invoices.fromOrders.select', { number: order.number }),
              }),
              onSelect: (order, checked) => toggle([order], checked),
              onSelectAll: (checked, _rows, changeRows) => toggle(changeRows, checked),
            }}
            pagination={{
              current: paging.page,
              pageSize: paging.pageSize,
              total: eligible.data?.totalCount ?? 0,
              showSizeChanger: true,
              onChange: (page, pageSize) => setPaging((current) => ({ page: pageSize === current.pageSize ? page : 1, pageSize })),
            }}
            columns={[
              { key: 'number', title: t('orders.fields.number'), render: (_, order) => <Link to={`/orders/${order.id}`}>{order.number}</Link> },
              { key: 'customer', title: t('orders.fields.customer'), render: (_, order) => order.customer.name },
              { key: 'status', title: t('orders.fields.status'), render: (_, order) => <OrderStatusTag status={order.status} /> },
              { key: 'received', title: t('orders.fields.receivedDate'), render: (_, order) => formatDate(order.receivedDate) },
              { key: 'currency', title: t('orders.fields.currency'), render: (_, order) => order.currency },
              { key: 'items', title: t('invoices.fields.itemCount'), align: 'right', render: (_, order) => order.itemCount },
              {
                key: 'total',
                title: t('orders.fields.total'),
                align: 'right',
                render: (_, order) => <PriceValue value={order.total} currency={order.currency} />,
              },
            ]}
          />
        )}
      </Card>

      <Card title={t('invoices.fromOrders.selectedTitle', { count: selected.size, max: maxInvoiceOrders })}>
        {selected.size === 0 ? (
          <Typography.Text type="secondary">{t('invoices.fromOrders.noneSelected')}</Typography.Text>
        ) : (
          <Space orientation="vertical" size={12} style={{ width: '100%' }}>
            <Space wrap aria-label={t('invoices.fromOrders.selectedList')} role="list">
              {selectedOrders.map((order) => (
                <Tag key={order.id} role="listitem" closable closeIcon onClose={() => toggle([order], false)}>
                  {order.number}
                </Tag>
              ))}
            </Space>
            <Typography.Text>{t(selected.size > 1 ? 'invoices.kind.consolidated' : 'invoices.kind.individual')}</Typography.Text>
            <div aria-live="polite">
              <Typography.Text strong>{t('invoices.fromOrders.previewTotal')} </Typography.Text>
              {total === undefined || anchor === undefined ? (
                <Typography.Text type="secondary">—</Typography.Text>
              ) : (
                <Typography.Text strong>{formatAmount(total, anchor.currency)}</Typography.Text>
              )}
              <div>
                <Typography.Text type="secondary" style={{ fontSize: 12 }}>
                  {t('invoices.fromOrders.previewNotice')}
                </Typography.Text>
              </div>
            </div>
          </Space>
        )}
        <Form layout="vertical" component={false}>
          <div style={{ marginTop: 16 }}>
            <FormField control={form.control} name="notes" id="invoice-orders-notes" label={t('orders.fields.notesOptional')} rules={{ maxLength: { value: 2000, message: t('orders.validation.notes') } }}>
              {(field) => <Input.TextArea {...field} rows={2} maxLength={2000} />}
            </FormField>
          </div>
        </Form>
        {formError !== undefined && <Alert style={{ marginBottom: 16 }} type="error" showIcon role="alert" title={describeInvoiceError(formError, t)} />}
        {selected.size === 0 ? (
          <Space wrap>
            <Button type="primary" disabled>
              {t('invoices.save')}
            </Button>
            <Link to="/invoices">
              <Button>{t('common.cancel')}</Button>
            </Link>
          </Space>
        ) : (
          <SaveButton label={t('invoices.save')} pending={create.isPending} uncertain={creation.uncertain !== undefined} onSave={() => void onSubmit()} />
        )}
      </Card>
    </Space>
  );
}

interface DirectHeader {
  customer: CustomerChoice | null;
  dentistId: string;
  currency: Currency;
  patientReference: string;
  notes: string;
}

/**
 * A direct draft (no order): customer, currency, optional dentist and patient reference, and lines
 * priced by the server (customer price → standard price in the currency → missing; manual prices
 * only with Prices.Override). The totals shown before saving are a preview.
 */
function DirectForm() {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const navigate = useNavigate();
  const canOverride = useCan()('Prices.Override');
  const create = useCreateInvoiceMutation();
  const creation = useNonIdempotentCreate<CreateInvoiceRequest, Invoice>((request, handlers) => create.mutate(request, handlers));
  const [formError, setFormError] = useState<unknown>(undefined);
  const header = useForm<DirectHeader>({ defaultValues: { customer: null, dentistId: '', currency: 'ALL', patientReference: '', notes: '' } });
  const lines = useForm<LinesFormValues>({ defaultValues: { lines: [newLine()] } });
  const customer = useWatch({ control: header.control, name: 'customer' });
  const currency = useWatch({ control: header.control, name: 'currency' });
  const watchedLines = useWatch({ control: lines.control, name: 'lines' });
  const preview = useInvoiceLinePreview(customer?.id, currency, watchedLines);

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
        notes: clean(values.notes),
        items: lines.getValues('lines').map((line) => invoiceLineRequest(line, values.currency)),
      },
      (invoice) => {
        void message.success(t('invoices.created'));
        void navigate(`/invoices/${invoice.id}`, { replace: true });
      },
      onRejected,
    );
  };

  return (
    <Space orientation="vertical" size={16} style={{ width: '100%' }}>
      <Card title={t('invoices.direct.title')}>
        {creation.uncertain !== undefined && <InvoiceUncertainCreation error={creation.uncertain} />}
        {formError !== undefined && <Alert style={{ marginBottom: 16 }} type="error" showIcon role="alert" title={describeInvoiceError(formError, t)} />}
        <Form layout="vertical" component={false}>
          <Row gutter={16}>
            <Col xs={24} md={12}>
              <FormField control={header.control} name="customer" id="invoice-customer" label={t('invoices.fields.customer')} rules={{ validate: (value) => value !== null || t('orders.validation.customer') }}>
                {(field) => <CustomerPicker id={field.id} status={field.status} value={field.value ?? undefined} onChange={onCustomer} />}
              </FormField>
            </Col>
            <Col xs={24} md={6}>
              <FormField control={header.control} name="currency" id="invoice-currency" label={t('invoices.fields.currency')} extra={t('invoices.direct.currencyHelp')}>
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
              <FormField control={header.control} name="dentistId" id="invoice-dentist" label={t('orders.fields.dentistOptional')}>
                {(field) => <DentistField id={field.id} customerId={customer?.id} value={field.value} onChange={field.onChange} status={field.status} />}
              </FormField>
            </Col>
            <Col xs={24} md={8}>
              <FormField
                control={header.control}
                name="patientReference"
                id="invoice-patient"
                label={t('orders.fields.patientReferenceOptional')}
                extra={t('orders.patientHelp')}
                rules={{ maxLength: { value: 100, message: t('orders.validation.patientReference') } }}
              >
                {(field) => <Input {...field} maxLength={100} autoComplete="off" />}
              </FormField>
            </Col>
            <Col xs={24} md={16}>
              <FormField control={header.control} name="notes" id="invoice-notes" label={t('orders.fields.notesOptional')} rules={{ maxLength: { value: 2000, message: t('orders.validation.notes') } }}>
                {(field) => <Input.TextArea {...field} rows={2} maxLength={2000} />}
              </FormField>
            </Col>
          </Row>
        </Form>
      </Card>
      <Card title={t('orders.lines.title')}>
        <Form layout="vertical" component={false}>
          <OrderLinesEditor form={lines} currency={currency} preview={preview} canOverride={canOverride} missingPriceHint={t('invoices.missingNoOverride')} clinical={false} />
        </Form>
      </Card>
      <SaveButton label={t('invoices.save')} pending={create.isPending} uncertain={creation.uncertain !== undefined} onSave={() => void onSubmit()} />
    </Space>
  );
}
