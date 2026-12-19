import { DeleteOutlined } from '@ant-design/icons';
import { Alert, App, Button, Card, Col, Flex, Form, Input, Modal, Popconfirm, Row, Select, Space, Table, Typography } from 'antd';
import { useEffect, useRef, useState, type ReactNode } from 'react';
import { useForm } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { Link, useBlocker, useNavigate, useSearchParams } from 'react-router';
import { ApiError } from '../../shared/api/apiError';
import { FormField } from '../../shared/forms/FormField';
import { applyServerErrors } from '../../shared/forms/serverErrors';
import { useCan } from '../auth/AuthProvider';
import { amountOf, amountText, formatAmount } from '../catalog/money';
import { PriceValue } from '../catalog/PriceValue';
import { currencies, type Currency } from '../customers/customersApi';
import { businessToday, formatDate } from '../orders/orderDates';
import { CustomerPicker } from '../orders/OrderLookups';
import type { PartyReference } from '../orders/ordersApi';
import { useIdempotentSubmission } from '../orders/useIdempotentCreate';
import { clean } from '../quotations/useNonIdempotentCreate';
import { describePaymentError, isOutstandingChanged } from './paymentErrors';
import { allocationProblem, paymentTotal, type AllocationProblem } from './paymentRules';
import {
  maxPaymentAllocations,
  maxReferenceLength,
  paymentMethods,
  useOutstandingInvoicesQuery,
  useRecordPaymentMutation,
  type OutstandingInvoice,
  type Payment,
  type PaymentMethod,
  type RecordPaymentRequest,
} from './paymentsApi';
import { InvoicePaymentStatusTag } from './PaymentTags';

/**
 * `/payments/new` (Payments.Manage): records one payment of one customer in one currency, allocated to
 * that customer's issued invoices with something still owed. It also needs Payments.View (the list of
 * outstanding invoices) and Prices.View (amounts). `?invoiceId=&invoiceNumber=` preselects an invoice
 * (from its details page); `?customerId=&customerName=` starts filtered to a customer.
 */
export function PaymentCreatePage() {
  const { t } = useTranslation();
  const can = useCan();
  const [searchParams] = useSearchParams();
  const needs = (['Payments.View', 'Prices.View'] as const).filter((permission) => !can(permission));
  const customerId = searchParams.get('customerId');
  const customerName = searchParams.get('customerName');
  const invoiceId = searchParams.get('invoiceId');
  const invoiceNumber = searchParams.get('invoiceNumber');

  return (
    <Space orientation="vertical" size={16} style={{ width: '100%' }}>
      <Card>
        <Flex justify="space-between" align="center" wrap gap={12}>
          <Typography.Title level={2} style={{ margin: 0 }}>
            {t('payments.create.title')}
          </Typography.Title>
          <Link to="/payments">{t('payments.back')}</Link>
        </Flex>
        <Typography.Paragraph type="secondary" style={{ marginTop: 12, marginBottom: 0 }}>
          {t('payments.create.help')}
        </Typography.Paragraph>
      </Card>
      {needs.length > 0 ? (
        <Alert type="info" showIcon title={t('payments.create.needs', { permissions: needs.map((permission) => t(`permissions.${permission}`)).join(', ') })} />
      ) : (
        <PaymentForm
          initialCustomer={customerId === null ? undefined : { id: customerId, name: customerName ?? '' }}
          preselected={invoiceId === null || invoiceNumber === null ? undefined : { id: invoiceId, number: invoiceNumber }}
        />
      )}
    </Space>
  );
}

/** An invoice chosen for the payment and the amount typed for it (text, validated before sending). */
interface Allocation {
  readonly invoice: OutstandingInvoice;
  readonly text: string;
}

interface PaymentHeader {
  method: PaymentMethod | '';
  paymentDate: string;
  reference: string;
  notes: string;
}

const pageSize = 10;
const datePattern = /^\d{4}-\d{2}-\d{2}$/;
const earliestPaymentDate = '2000-01-01';

/**
 * Selection of outstanding invoices kept across pages and searches (in memory), each with its own
 * amount; the payment amount is their exact sum (shown, sent, and checked again by the backend). The
 * first selected invoice fixes the customer and the currency: the list is then filtered to them on the
 * server, so invoices of another customer or currency can't be mixed. Nothing is ever allocated or
 * redistributed automatically: "pay in full" copies the outstanding amount last loaded into that one
 * allocation, and after a rejection the operator reviews the refreshed amounts.
 */
function PaymentForm({ initialCustomer, preselected }: { initialCustomer: PartyReference | undefined; preselected: { id: string; number: string } | undefined }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const navigate = useNavigate();
  const can = useCan();
  const canFilterCustomers = can('Customers.View');
  const record = useRecordPaymentMutation();
  const submission = useIdempotentSubmission(record);
  // Leaving the page while an attempt is unresolved asks first (the payment may already be recorded).
  const blocker = useBlocker(() => submission.isUnresolved());
  const [allocations, setAllocations] = useState<ReadonlyMap<string, Allocation>>(new Map());
  const [serverProblems, setServerProblems] = useState<ReadonlySet<string>>(new Set());
  const [customer, setCustomer] = useState<PartyReference | undefined>(initialCustomer);
  const [currency, setCurrency] = useState<Currency | undefined>(undefined);
  const [search, setSearch] = useState('');
  const [paging, setPaging] = useState({ page: 1, pageSize });
  const [submitted, setSubmitted] = useState(false);
  const [formError, setFormError] = useState<unknown>(undefined);
  const [changedWhileUnresolved, setChangedWhileUnresolved] = useState(false);
  const form = useForm<PaymentHeader>({ defaultValues: { method: '', paymentDate: businessToday(), reference: '', notes: '' } });

  const selected = [...allocations.values()];
  const anchor = selected[0]?.invoice;
  const outstanding = useOutstandingInvoicesQuery({
    ...paging,
    search,
    customerId: anchor?.customer.id ?? customer?.id,
    currency: anchor?.currency ?? currency,
  });
  const rows = outstanding.data?.items ?? [];

  // An invoice chosen on its details page is preselected once, if it still owes something.
  const preselectedQuery = useOutstandingInvoicesQuery(
    { page: 1, pageSize: 20, search: preselected?.number ?? '', customerId: undefined, currency: undefined },
    preselected !== undefined,
  );
  const preselectedRow = preselected === undefined ? undefined : preselectedQuery.data?.items.find((invoice) => invoice.id === preselected.id);
  const applied = useRef(false);
  useEffect(() => {
    if (applied.current || preselectedRow === undefined) {
      return;
    }

    applied.current = true;
    setAllocations(new Map([[preselectedRow.id, { invoice: preselectedRow, text: '' }]]));
  }, [preselectedRow]);
  const preselectedMissing = preselected !== undefined && preselectedQuery.data !== undefined && preselectedRow === undefined;

  /** The most recently loaded state of an invoice (the current page may be newer than the selection). */
  const latest = (invoice: OutstandingInvoice) => rows.find((row) => row.id === invoice.id) ?? invoice;
  const matchesAnchor = (invoice: OutstandingInvoice, first: OutstandingInvoice | undefined) =>
    first === undefined || (invoice.customer.id === first.customer.id && invoice.currency === first.currency);

  const update = (change: (next: Map<string, Allocation>) => void) => {
    setAllocations((current) => {
      const next = new Map(current);
      change(next);
      const before = current.values().next().value?.invoice;
      const after = next.values().next().value?.invoice;
      if (before?.id !== after?.id) {
        // The customer and currency filters follow the selection: back to the first page.
        setPaging((paged) => ({ ...paged, page: 1 }));
      }

      return next;
    });
    setServerProblems(new Set());
  };

  const toggle = (invoices: readonly OutstandingInvoice[], checked: boolean) =>
    update((next) => {
      for (const invoice of invoices) {
        if (!checked) {
          next.delete(invoice.id);
          continue;
        }

        const first = next.values().next().value?.invoice;
        if (!next.has(invoice.id) && next.size < maxPaymentAllocations && matchesAnchor(invoice, first)) {
          next.set(invoice.id, { invoice, text: '' });
        }
      }
    });

  const setText = (invoice: OutstandingInvoice, text: string) =>
    update((next) => {
      const current = next.get(invoice.id);
      if (current !== undefined) {
        next.set(invoice.id, { invoice: current.invoice, text });
      }
    });

  /** Copies the outstanding amount last loaded into this one allocation (selecting the invoice if needed). */
  const payInFull = (invoice: OutstandingInvoice) =>
    update((next) => {
      const fresh = latest(invoice);
      const first = next.values().next().value?.invoice;
      if (next.has(invoice.id) || (next.size < maxPaymentAllocations && matchesAnchor(fresh, first))) {
        next.set(invoice.id, { invoice: fresh, text: amountText(fresh.outstandingAmount, fresh.currency) });
      }
    });

  const problemMessage = (problem: AllocationProblem, invoice: OutstandingInvoice): string => {
    switch (problem) {
      case 'required':
        return t('payments.validation.amountRequired');
      case 'positive':
        return t('payments.validation.amountPositive');
      case 'exceeds':
        return t('payments.validation.exceeds', { amount: formatAmount(invoice.outstandingAmount, invoice.currency) });
      case 'scale':
        return t(invoice.currency === 'ALL' ? 'catalog.validation.amountScaleALL' : 'catalog.validation.amountScaleEUR');
      case 'tooLarge':
        return t('catalog.validation.amountTooLarge');
      case 'negative':
        return t('catalog.validation.amountNegative');
      default:
        return t('catalog.validation.amountFormat');
    }
  };

  const allocationError = (allocation: Allocation): string | undefined => {
    const fresh = latest(allocation.invoice);
    const problem = allocationProblem(allocation.text, fresh.currency, fresh.outstandingAmount);
    if (problem !== undefined && (submitted || allocation.text.trim().length > 0)) {
      return problemMessage(problem, fresh);
    }

    return serverProblems.has(allocation.invoice.id) ? t('payments.validation.allocation') : undefined;
  };

  const total = anchor === undefined ? undefined : paymentTotal(selected.map((allocation) => ({ text: allocation.text, outstanding: latest(allocation.invoice).outstandingAmount })), anchor.currency);

  const onSuccess = (payment: Payment) => {
    void message.success(t('payments.create.done'));
    void navigate(`/payments/${payment.id}`, { replace: true });
  };

  const onRejected = (error: unknown) => {
    let marked = applyServerErrors(error, form.setError, {
      method: t('payments.validation.method'),
      paymentDate: t('payments.validation.paymentDate'),
      reference: t('payments.validation.reference'),
      notes: t('orders.validation.notes'),
    });
    if (error instanceof ApiError && error.code === 'validation_failed') {
      // Allocation errors are keyed by position ("allocations[1].amount"): shown on that invoice.
      const order = [...allocations.keys()];
      const problems = new Set<string>();
      for (const key of Object.keys(error.errors)) {
        const match = /^allocations\[(\d+)\]/iu.exec(key);
        const invoiceId = match === null ? undefined : order[Number(match[1])];
        if (invoiceId !== undefined) {
          problems.add(invoiceId);
        }
      }

      if (problems.size > 0) {
        setServerProblems(problems);
        marked = true;
      }
    }

    if (!marked) {
      setFormError(error);
    }
  };

  const onSubmit = async () => {
    setFormError(undefined);
    setSubmitted(true);
    const valid = await form.trigger();
    const values = form.getValues();
    if (!valid || anchor === undefined || total === undefined || values.method === '') {
      return;
    }

    const request: RecordPaymentRequest = {
      customerId: anchor.customer.id,
      currency: anchor.currency,
      amount: total,
      method: values.method,
      paymentDate: values.paymentDate,
      reference: clean(values.reference),
      notes: clean(values.notes),
      allocations: selected.map((allocation) => ({ invoiceId: allocation.invoice.id, amount: amountOf(allocation.text, anchor.currency) ?? 0 })),
    };
    setChangedWhileUnresolved(submission.submit(request, onSuccess, onRejected) === 'blocked');
  };

  const retry = () => {
    setFormError(undefined);
    setChangedWhileUnresolved(false);
    submission.retry(onSuccess, onRejected);
  };

  const abandon = () => {
    submission.abandon();
    setChangedWhileUnresolved(false);
  };

  return (
    <Space orientation="vertical" size={16} style={{ width: '100%' }}>
      <Card title={t('payments.outstanding.title')}>
        {preselectedMissing && <Alert style={{ marginBottom: 16 }} type="warning" showIcon title={t('payments.create.preselectedNotPayable', { number: preselected.number })} />}
        <Flex wrap gap={12} style={{ marginBottom: 16 }}>
          <Input.Search
            aria-label={t('payments.outstanding.search')}
            placeholder={t('payments.outstanding.search')}
            allowClear
            style={{ maxWidth: 260 }}
            onSearch={(value) => {
              setSearch(value);
              setPaging((current) => ({ ...current, page: 1 }));
            }}
          />
          {canFilterCustomers && anchor === undefined && (
            <CustomerPicker
              ariaLabel={t('payments.filters.customer')}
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
            aria-label={t('payments.filters.currency')}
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
          <Typography.Paragraph type="secondary">{t('payments.create.locked', { customer: anchor.customer.name, currency: anchor.currency })}</Typography.Paragraph>
        )}
        {outstanding.isError && outstanding.data === undefined ? (
          <Alert type="error" showIcon role="alert" title={describePaymentError(outstanding.error, t)} />
        ) : (
          <OutstandingTable
            rows={rows}
            loading={outstanding.isFetching}
            total={outstanding.data?.totalCount ?? 0}
            paging={paging}
            onPage={(page, size) => setPaging((current) => ({ page: size === current.pageSize ? page : 1, pageSize: size }))}
            selection={{
              selectedKeys: [...allocations.keys()],
              isDisabled: (invoice) => !allocations.has(invoice.id) && (allocations.size >= maxPaymentAllocations || !matchesAnchor(invoice, anchor)),
              onToggle: toggle,
            }}
            onPayInFull={payInFull}
          />
        )}
      </Card>

      <Card title={t('payments.create.allocationsTitle', { count: allocations.size, max: maxPaymentAllocations })}>
        {submission.unresolved && (
          <Alert
            style={{ marginBottom: 16 }}
            type="warning"
            showIcon
            role="alert"
            title={t('payments.uncertain.title')}
            description={
              <Space orientation="vertical" size={4}>
                <span>{t('payments.uncertain.description')}</span>
                {submission.lastError !== undefined && <span>{describePaymentError(submission.lastError, t)}</span>}
                {changedWhileUnresolved && <Typography.Text strong>{t('payments.uncertain.changed')}</Typography.Text>}
              </Space>
            }
            action={
              <Space orientation="vertical" size={4}>
                <Button size="small" type="primary" loading={submission.pending} disabled={submission.pending} onClick={retry}>
                  {t('payments.uncertain.retry')}
                </Button>
                <Popconfirm
                  title={t('payments.uncertain.abandonTitle')}
                  description={t('payments.uncertain.abandonWarning')}
                  okText={t('payments.uncertain.abandonConfirm')}
                  cancelText={t('common.cancel')}
                  onConfirm={abandon}
                >
                  <Button size="small" disabled={submission.pending}>
                    {t('payments.uncertain.abandon')}
                  </Button>
                </Popconfirm>
              </Space>
            }
          />
        )}
        {blocker.state === 'blocked' && (
          <Modal
            open
            title={t('payments.uncertain.leaveTitle')}
            okText={t('payments.uncertain.leaveConfirm')}
            cancelText={t('common.cancel')}
            onOk={() => blocker.proceed()}
            onCancel={() => blocker.reset()}
          >
            {t('payments.uncertain.abandonWarning')}
          </Modal>
        )}
        {selected.length === 0 ? (
          <Typography.Paragraph type="secondary">{t('payments.create.noneSelected')}</Typography.Paragraph>
        ) : (
          <Table<Allocation>
            rowKey={(allocation) => allocation.invoice.id}
            size="small"
            pagination={false}
            scroll={{ x: true }}
            dataSource={selected}
            aria-label={t('payments.create.allocationsTitle', { count: allocations.size, max: maxPaymentAllocations })}
            columns={[
              { key: 'number', title: t('payments.fields.invoice'), render: (_, allocation) => allocation.invoice.number },
              { key: 'issueDate', title: t('invoices.fields.issueDate'), render: (_, allocation) => formatDate(allocation.invoice.issueDate) },
              {
                key: 'outstanding',
                title: t('payments.fields.outstanding'),
                align: 'right',
                render: (_, allocation) => <PriceValue value={latest(allocation.invoice).outstandingAmount} currency={allocation.invoice.currency} />,
              },
              {
                key: 'amount',
                title: t('payments.fields.allocation'),
                render: (_, allocation) => {
                  const error = allocationError(allocation);
                  return (
                    <Space orientation="vertical" size={2}>
                      <Space size={8}>
                        <Input
                          aria-label={t('payments.create.amountFor', { number: allocation.invoice.number })}
                          aria-invalid={error !== undefined}
                          status={error === undefined ? undefined : 'error'}
                          value={allocation.text}
                          inputMode="decimal"
                          autoComplete="off"
                          style={{ width: 140 }}
                          suffix={allocation.invoice.currency}
                          onChange={(event) => setText(allocation.invoice, event.target.value)}
                        />
                        <Button size="small" aria-label={t('payments.create.fillOutstandingFor', { number: allocation.invoice.number })} onClick={() => payInFull(allocation.invoice)}>
                          {t('payments.create.payInFull')}
                        </Button>
                      </Space>
                      {error !== undefined && <Typography.Text type="danger">{error}</Typography.Text>}
                    </Space>
                  );
                },
              },
              {
                key: 'remove',
                title: '',
                render: (_, allocation) => (
                  <Button
                    type="text"
                    icon={<DeleteOutlined />}
                    aria-label={t('payments.create.remove', { number: allocation.invoice.number })}
                    onClick={() => toggle([allocation.invoice], false)}
                  />
                ),
              },
            ]}
          />
        )}
        <div aria-live="polite" style={{ margin: '16px 0' }}>
          <Typography.Text strong>{t('payments.create.total')} </Typography.Text>
          {total === undefined || anchor === undefined ? (
            <Typography.Text type="secondary">—</Typography.Text>
          ) : (
            <Typography.Text strong data-testid="payment-total">
              {formatAmount(total, anchor.currency)}
            </Typography.Text>
          )}
          <div>
            <Typography.Text type="secondary" style={{ fontSize: 12 }}>
              {t('payments.create.totalNotice')}
            </Typography.Text>
          </div>
        </div>
        <Form layout="vertical" component={false}>
          <Row gutter={16}>
            <Col xs={24} md={6}>
              <FormField control={form.control} name="method" id="payment-method" label={t('payments.fields.method')} rules={{ validate: (value) => value !== '' || t('payments.validation.method') }}>
                {(field) => (
                  <Select<PaymentMethod | ''>
                    id={field.id}
                    status={field.status}
                    value={field.value === '' ? undefined : field.value}
                    placeholder={t('payments.create.choose')}
                    onChange={field.onChange}
                    options={paymentMethods.map((value) => ({ value, label: t(`payments.method.${value}`) }))}
                  />
                )}
              </FormField>
            </Col>
            <Col xs={24} md={6}>
              <FormField
                control={form.control}
                name="paymentDate"
                id="payment-date"
                label={t('payments.fields.paymentDate')}
                rules={{ validate: (value) => (datePattern.test(value) && value >= earliestPaymentDate && value <= businessToday()) || t('payments.validation.paymentDate') }}
              >
                {(field) => <Input {...field} type="date" />}
              </FormField>
            </Col>
            <Col xs={24} md={12}>
              <FormField
                control={form.control}
                name="reference"
                id="payment-reference"
                label={t('payments.fields.referenceOptional')}
                extra={t('payments.create.referenceHelp')}
                rules={{ maxLength: { value: maxReferenceLength, message: t('payments.validation.reference') } }}
              >
                {(field) => <Input {...field} maxLength={maxReferenceLength} autoComplete="off" />}
              </FormField>
            </Col>
            <Col xs={24}>
              <FormField control={form.control} name="notes" id="payment-notes" label={t('orders.fields.notesOptional')} rules={{ maxLength: { value: 2000, message: t('orders.validation.notes') } }}>
                {(field) => <Input.TextArea {...field} rows={2} maxLength={2000} />}
              </FormField>
            </Col>
          </Row>
        </Form>
        {formError !== undefined && (
          <Alert
            style={{ marginBottom: 16 }}
            type="error"
            showIcon
            role="alert"
            title={describePaymentError(formError, t)}
            description={isOutstandingChanged(formError) ? t('payments.create.outstandingChanged') : undefined}
          />
        )}
        <Space wrap>
          <Button type="primary" loading={submission.pending} disabled={submission.pending || selected.length === 0} onClick={() => void onSubmit()}>
            {t('payments.create.save')}
          </Button>
          <Link to="/payments">
            <Button>{t('common.cancel')}</Button>
          </Link>
        </Space>
      </Card>
    </Space>
  );
}

interface Selection {
  readonly selectedKeys: readonly string[];
  readonly isDisabled: (invoice: OutstandingInvoice) => boolean;
  readonly onToggle: (invoices: readonly OutstandingInvoice[], checked: boolean) => void;
}

/** One page of outstanding invoices (amounts from the backend), optionally selectable. */
export function OutstandingTable({
  rows,
  loading,
  total,
  paging,
  onPage,
  selection,
  onPayInFull,
  action,
}: {
  rows: readonly OutstandingInvoice[];
  loading: boolean;
  total: number;
  paging: { page: number; pageSize: number };
  onPage: (page: number, pageSize: number) => void;
  selection?: Selection;
  onPayInFull?: (invoice: OutstandingInvoice) => void;
  action?: (invoice: OutstandingInvoice) => ReactNode;
}) {
  const { t } = useTranslation();
  const canOpenInvoices = useCan()('Invoices.View');
  return (
    <Table<OutstandingInvoice>
      rowKey="id"
      size="small"
      loading={loading}
      dataSource={[...rows]}
      locale={{ emptyText: t('payments.outstanding.empty') }}
      scroll={{ x: true }}
      rowSelection={
        selection === undefined
          ? undefined
          : {
              selectedRowKeys: [...selection.selectedKeys],
              preserveSelectedRowKeys: true,
              getCheckboxProps: (invoice) => ({
                disabled: selection.isDisabled(invoice),
                'aria-label': t('payments.outstanding.select', { number: invoice.number }),
              }),
              onSelect: (invoice, checked) => selection.onToggle([invoice], checked),
              onSelectAll: (checked, _rows, changeRows) => selection.onToggle(changeRows, checked),
            }
      }
      pagination={{ current: paging.page, pageSize: paging.pageSize, total, showSizeChanger: true, onChange: onPage }}
      columns={[
        {
          key: 'number',
          title: t('payments.fields.invoice'),
          render: (_, invoice) => (canOpenInvoices ? <Link to={`/invoices/${invoice.id}`}>{invoice.number}</Link> : invoice.number),
        },
        { key: 'customer', title: t('invoices.fields.customer'), render: (_, invoice) => invoice.customer.name },
        { key: 'issueDate', title: t('invoices.fields.issueDate'), render: (_, invoice) => formatDate(invoice.issueDate) },
        { key: 'total', title: t('invoices.fields.total'), align: 'right', render: (_, invoice) => <PriceValue value={invoice.total} currency={invoice.currency} /> },
        { key: 'paid', title: t('payments.fields.paid'), align: 'right', render: (_, invoice) => <PriceValue value={invoice.paidAmount} currency={invoice.currency} /> },
        {
          key: 'outstanding',
          title: t('payments.fields.outstanding'),
          align: 'right',
          render: (_, invoice) => <PriceValue value={invoice.outstandingAmount} currency={invoice.currency} />,
        },
        { key: 'status', title: t('payments.invoiceStatus.title'), render: (_, invoice) => <InvoicePaymentStatusTag status={invoice.paymentStatus} /> },
        ...(onPayInFull === undefined && action === undefined
          ? []
          : [
              {
                key: 'action',
                title: '',
                render: (_: unknown, invoice: OutstandingInvoice) =>
                  action !== undefined ? (
                    action(invoice)
                  ) : (
                    <Button
                      size="small"
                      disabled={selection?.isDisabled(invoice) === true}
                      aria-label={t('payments.create.payInFullFor', { number: invoice.number })}
                      onClick={() => onPayInFull?.(invoice)}
                    >
                      {t('payments.create.payInFull')}
                    </Button>
                  ),
              },
            ]),
      ]}
    />
  );
}
