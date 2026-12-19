import { EditOutlined } from '@ant-design/icons';
import { Alert, App, Button, Card, Col, Descriptions, Flex, Form, Input, Popconfirm, Row, Space, Table, Tag, Typography } from 'antd';
import { useState } from 'react';
import { useForm, useWatch } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { Link, useParams } from 'react-router';
import { FormField } from '../../shared/forms/FormField';
import { applyServerErrors } from '../../shared/forms/serverErrors';
import { ErrorState, LoadingState } from '../../shared/ui/States';
import { useCan } from '../auth/AuthProvider';
import { PriceValue } from '../catalog/PriceValue';
import { formatDate } from '../orders/orderDates';
import { applyLineErrors } from '../orders/orderErrors';
import { DentistField } from '../orders/OrderLookups';
import { InvoicePaymentCard } from '../payments/InvoicePaymentCard';
import { OrderLinesEditor, type LinesFormValues } from '../orders/OrderLinesEditor';
import { OrderReference } from '../quotations/OrderReference';
import { clean } from '../quotations/useNonIdempotentCreate';
import { InvoiceActions } from './InvoiceActions';
import { describeInvoiceError, isConflict, needsRefresh } from './invoiceErrors';
import { canEditDetails, canEditLines, invoiceLineRequest, lineFromInvoiceItem } from './invoiceRules';
import { useInvoiceQuery, useReplaceInvoiceItemsMutation, useUpdateInvoiceMutation, type Invoice, type InvoiceItem } from './invoicesApi';
import { InvoiceKindLabel, InvoiceStatusTag } from './InvoiceStatusTag';
import { useInvoiceLinePreview } from './useInvoiceLinePreview';

/** Reloads the invoice and returns it (or undefined when the reload failed). */
type Reload = () => Promise<Invoice | undefined>;

/**
 * `/invoices/:invoiceId` (Invoices.View): the invoice with its stored snapshots (amounts with Prices.View),
 * its orders, its actions and, for drafts only, editors for details and (direct invoices) lines. Order
 * lines are copies of the orders' snapshots and are never edited here (D010): they change only through
 * the explicit "refresh the orders" action. Each editor keeps the version it started from; a conflict
 * offers a reload that discards the input after a warning, never an overwrite or a replay. Issued and
 * cancelled invoices are read-only; the PDF is a non-fiscal document.
 */
export function InvoiceDetailsPage() {
  const { invoiceId } = useParams();
  const invoice = useInvoiceQuery(invoiceId);
  const reload: Reload = async () => (await invoice.refetch()).data;

  if (invoice.data === undefined) {
    return invoice.isError ? <ErrorState error={invoice.error} onRetry={() => void invoice.refetch()} /> : <LoadingState />;
  }

  return <InvoiceView invoice={invoice.data} reload={reload} />;
}

type Editor = 'details' | 'lines' | undefined;

function InvoiceView({ invoice, reload }: { invoice: Invoice; reload: Reload }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const can = useCan();
  const [editor, setEditor] = useState<Editor>(undefined);
  const editDetails = canEditDetails(invoice, can);
  const editLines = canEditLines(invoice, can);
  const direct = invoice.kind === 'Direct';
  // After a conflict reload the open editor is rebuilt (new key) from exactly the reloaded invoice.
  const [restarted, setRestarted] = useState<{ generation: number; invoice: Invoice | undefined }>({ generation: 0, invoice: undefined });
  const restart: Reload = async () => {
    const fresh = await reload();
    if (fresh !== undefined) {
      setRestarted((current) => ({ generation: current.generation + 1, invoice: fresh }));
      void message.info(t('invoices.details.reloaded'));
    }

    return fresh;
  };
  const editorInvoice = restarted.invoice ?? invoice;
  const open = (next: Editor) => {
    setRestarted((current) => ({ ...current, invoice: undefined }));
    setEditor(next);
  };
  const close = () => open(undefined);

  return (
    <Space orientation="vertical" size={16} style={{ width: '100%' }}>
      <Card>
        <Flex justify="space-between" align="center" wrap gap={12} style={{ marginBottom: 16 }}>
          <Space size={12} wrap>
            <Typography.Title level={2} style={{ margin: 0 }}>
              {invoice.number === null ? t('invoices.details.draftTitle') : t('invoices.details.title', { number: invoice.number })}
            </Typography.Title>
            <InvoiceStatusTag status={invoice.status} />
          </Space>
          <Link to="/invoices">{t('invoices.back')}</Link>
        </Flex>
        <Typography.Paragraph type="secondary">{t('invoices.nonFiscal')}</Typography.Paragraph>
        {invoice.status !== 'Draft' && (
          <Typography.Paragraph type="secondary">{t(invoice.status === 'Issued' ? 'invoices.details.issuedReadOnly' : 'invoices.details.cancelledReadOnly')}</Typography.Paragraph>
        )}
        <InvoiceActions invoice={invoice} onReload={reload} />
      </Card>

      <InvoicePaymentCard invoice={invoice} onReload={() => void reload()} />

      <Card
        title={t('invoices.details.info')}
        extra={
          editDetails &&
          editor !== 'details' && (
            <Button icon={<EditOutlined />} onClick={() => open('details')}>
              {t('invoices.details.editDetails')}
            </Button>
          )
        }
      >
        {editor === 'details' && editDetails ? (
          <DetailsEditor key={restarted.generation} invoice={editorInvoice} reload={reload} restart={restart} onDone={close} />
        ) : (
          <Descriptions column={{ xs: 1, md: 2 }} size="small">
            <Descriptions.Item label={t('invoices.fields.customer')}>{invoice.customer.name}</Descriptions.Item>
            <Descriptions.Item label={t('invoices.fields.kind')}>
              <InvoiceKindLabel kind={invoice.kind} orderCount={invoice.orders.length} />
            </Descriptions.Item>
            <Descriptions.Item label={t('invoices.fields.currency')}>{invoice.currency}</Descriptions.Item>
            <Descriptions.Item label={t('invoices.fields.issueDate')}>{invoice.issueDate === null ? '—' : formatDate(invoice.issueDate)}</Descriptions.Item>
            {direct && <Descriptions.Item label={t('orders.fields.dentist')}>{invoice.dentist?.name ?? t('orders.lookup.noDentist')}</Descriptions.Item>}
            {direct && <Descriptions.Item label={t('orders.fields.patientReference')}>{invoice.patientReference ?? '—'}</Descriptions.Item>}
            {!direct && (
              <Descriptions.Item label={t('invoices.fields.orders')} span={2}>
                <Space size={[8, 4]} wrap>
                  {invoice.orders.map((order) => (
                    <OrderReference key={order.id} order={order} />
                  ))}
                </Space>
              </Descriptions.Item>
            )}
            <Descriptions.Item label={t('orders.fields.notes')} span={2}>
              <span style={{ whiteSpace: 'pre-wrap' }}>{invoice.notes ?? '—'}</span>
            </Descriptions.Item>
          </Descriptions>
        )}
      </Card>

      <Card
        title={t('orders.lines.title')}
        extra={
          editLines &&
          editor !== 'lines' && (
            <Button icon={<EditOutlined />} onClick={() => open('lines')}>
              {t('invoices.details.editLines')}
            </Button>
          )
        }
      >
        {!direct && invoice.status === 'Draft' && <Typography.Paragraph type="secondary">{t('invoices.details.orderLinesHelp')}</Typography.Paragraph>}
        {editor === 'lines' && editLines ? (
          <LinesEditor key={restarted.generation} invoice={editorInvoice} reload={reload} restart={restart} onDone={close} />
        ) : (
          <ItemsTable invoice={invoice} />
        )}
      </Card>
    </Space>
  );
}

/** The stored lines; amounts are the backend's snapshots and total, shown only with Prices.View. */
function ItemsTable({ invoice }: { invoice: Invoice }) {
  const { t } = useTranslation();
  const canSeePrices = useCan()('Prices.View');
  const fromOrders = invoice.kind === 'Orders';
  return (
    <Table<InvoiceItem>
      rowKey="id"
      size="small"
      pagination={false}
      scroll={{ x: true }}
      dataSource={[...invoice.items]}
      columns={[
        { key: 'line', title: '#', render: (_, item) => item.lineNumber },
        ...(fromOrders
          ? [
              {
                key: 'order',
                title: t('invoices.fields.sourceOrder'),
                render: (_: unknown, item: InvoiceItem) => (item.sourceOrder === null ? '' : <OrderReference order={item.sourceOrder} />),
              },
            ]
          : []),
        { key: 'product', title: t('orders.lines.product'), render: (_, item) => `${item.productCode} · ${item.productName}` },
        { key: 'quantity', title: t('orders.lines.quantity'), align: 'right', render: (_, item) => `${item.quantity} ${item.productUnit}` },
        ...(canSeePrices
          ? [
              {
                key: 'unitPrice',
                title: t('orders.lines.unitPrice'),
                align: 'right' as const,
                render: (_: unknown, item: InvoiceItem) => (
                  <Space size={4}>
                    <PriceValue value={item.prices?.unitPrice} currency={invoice.currency} />
                    {item.prices !== undefined && <Tag color={item.prices.priceSource === 'Manual' ? 'purple' : undefined}>{t(`orders.source.${item.prices.priceSource}`)}</Tag>}
                  </Space>
                ),
              },
              {
                key: 'lineTotal',
                title: t('orders.lines.lineTotal'),
                align: 'right' as const,
                render: (_: unknown, item: InvoiceItem) => <PriceValue value={item.prices?.lineTotal} currency={invoice.currency} />,
              },
            ]
          : []),
      ]}
      summary={() =>
        canSeePrices ? (
          <Table.Summary.Row>
            <Table.Summary.Cell index={0} colSpan={fromOrders ? 5 : 4}>
              <Typography.Text strong>{t('invoices.fields.total')}</Typography.Text>
            </Table.Summary.Cell>
            <Table.Summary.Cell index={1} align="right">
              <Typography.Text strong>
                <PriceValue value={invoice.total} currency={invoice.currency} />
              </Typography.Text>
            </Table.Summary.Cell>
          </Table.Summary.Row>
        ) : undefined
      }
    />
  );
}

/** The version an editor started from, and its conflict handling (as the quotation editors, T22). */
function useEditSession(invoice: Invoice, reload: Reload, restart: Reload) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const [baseVersion] = useState(invoice.version);
  const [error, setError] = useState<unknown>(undefined);
  return {
    baseVersion,
    error,
    clear: () => setError(undefined),
    fail: (failure: unknown) => {
      setError(failure);
      if (needsRefresh(failure)) {
        // The editor closes after the reload (no longer a draft), so the reason is also shown outside it.
        void message.warning(describeInvoiceError(failure, t));
        void reload();
      }
    },
    /** Discards the editor's input and rebuilds it from the current invoice (never replays the change). */
    discardAndReload: async () => {
      await restart();
    },
  };
}

function EditError({ session }: { session: ReturnType<typeof useEditSession> }) {
  const { t } = useTranslation();
  if (session.error === undefined) {
    return null;
  }

  return (
    <Alert
      style={{ marginBottom: 16 }}
      type="error"
      showIcon
      role="alert"
      title={describeInvoiceError(session.error, t)}
      action={
        isConflict(session.error) ? (
          <Popconfirm
            title={t('invoices.details.discardTitle')}
            description={t('invoices.details.discardWarning')}
            okText={t('common.reload')}
            cancelText={t('common.cancel')}
            onConfirm={() => void session.discardAndReload()}
          >
            <Button size="small">{t('common.reload')}</Button>
          </Popconfirm>
        ) : undefined
      }
    />
  );
}

function EditorButtons({ pending, onSave, onCancel }: { pending: boolean; onSave: () => void; onCancel: () => void }) {
  const { t } = useTranslation();
  return (
    <Space wrap>
      <Button type="primary" loading={pending} disabled={pending} onClick={onSave}>
        {t('common.save')}
      </Button>
      <Button disabled={pending} onClick={onCancel}>
        {t('common.cancel')}
      </Button>
    </Space>
  );
}

interface EditorProps {
  invoice: Invoice;
  reload: Reload;
  restart: Reload;
  onDone: () => void;
}

interface DetailsForm {
  dentistId: string;
  patientReference: string;
  notes: string;
}

/** Notes of a draft; on direct invoices also dentist and patient reference (Invoices.Create). */
function DetailsEditor({ invoice, reload, restart, onDone }: EditorProps) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const canChooseDentist = useCan()('Customers.View');
  const direct = invoice.kind === 'Direct';
  const session = useEditSession(invoice, reload, restart);
  const update = useUpdateInvoiceMutation(invoice.id);
  const form = useForm<DetailsForm>({
    defaultValues: {
      dentistId: invoice.dentist?.id ?? '',
      patientReference: invoice.patientReference ?? '',
      notes: invoice.notes ?? '',
    },
  });

  const save = form.handleSubmit((values) => {
    session.clear();
    update.mutate(
      {
        dentistId: direct && values.dentistId !== '' ? values.dentistId : null,
        patientReference: direct ? clean(values.patientReference) : null,
        notes: clean(values.notes),
        version: session.baseVersion,
      },
      {
        onSuccess: () => {
          void message.success(t('invoices.details.saved'));
          onDone();
        },
        onError: (error) => {
          const marked = applyServerErrors(error, form.setError, {
            dentistId: t('orders.validation.dentist'),
            patientReference: t('orders.validation.patientReference'),
            notes: t('orders.validation.notes'),
          });
          if (!marked) {
            session.fail(error);
          }
        },
      },
    );
  });

  return (
    <>
      <EditError session={session} />
      <Form layout="vertical" component={false}>
        <Row gutter={16}>
          {direct && (
            <Col xs={24} md={12}>
              <FormField control={form.control} name="dentistId" id="invoice-details-dentist" label={t('orders.fields.dentistOptional')}>
                {(field) =>
                  canChooseDentist ? (
                    <DentistField id={field.id} customerId={invoice.customer.id} current={invoice.dentist} value={field.value} onChange={field.onChange} status={field.status} />
                  ) : (
                    <Typography.Text id={field.id}>{invoice.dentist?.name ?? t('orders.lookup.noDentist')}</Typography.Text>
                  )
                }
              </FormField>
            </Col>
          )}
          {direct && (
            <Col xs={24} md={12}>
              <FormField
                control={form.control}
                name="patientReference"
                id="invoice-details-patient"
                label={t('orders.fields.patientReferenceOptional')}
                extra={t('orders.patientHelp')}
                rules={{ maxLength: { value: 100, message: t('orders.validation.patientReference') } }}
              >
                {(field) => <Input {...field} maxLength={100} autoComplete="off" />}
              </FormField>
            </Col>
          )}
          <Col xs={24}>
            <FormField control={form.control} name="notes" id="invoice-details-notes" label={t('orders.fields.notesOptional')} rules={{ maxLength: { value: 2000, message: t('orders.validation.notes') } }}>
              {(field) => <Input.TextArea {...field} rows={3} maxLength={2000} />}
            </FormField>
          </Col>
        </Row>
      </Form>
      <EditorButtons pending={update.isPending} onSave={() => void save()} onCancel={onDone} />
    </>
  );
}

/**
 * The lines of a direct draft (Invoices.Create with Prices.View and Products.View). Existing lines keep
 * their id and stored snapshot (never silently repriced); only an authorized manual price changes them.
 * New lines get the current price when saved. No teeth, arch or shade on invoices.
 */
function LinesEditor({ invoice, reload, restart, onDone }: EditorProps) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const canOverride = useCan()('Prices.Override');
  const session = useEditSession(invoice, reload, restart);
  const replace = useReplaceInvoiceItemsMutation(invoice.id);
  const form = useForm<LinesFormValues>({ defaultValues: { lines: invoice.items.map(lineFromInvoiceItem) } });
  const lines = useWatch({ control: form.control, name: 'lines' });
  const preview = useInvoiceLinePreview(invoice.customer.id, invoice.currency, lines);

  const save = async () => {
    session.clear();
    form.clearErrors('root');
    if (!(await form.trigger())) {
      return;
    }

    replace.mutate(
      { items: form.getValues('lines').map((line) => invoiceLineRequest(line, invoice.currency)), version: session.baseVersion },
      {
        onSuccess: () => {
          void message.success(t('invoices.details.saved'));
          onDone();
        },
        onError: (error) => {
          if (!applyLineErrors(error, form.setError, t)) {
            session.fail(error);
          }
        },
      },
    );
  };

  return (
    <>
      <EditError session={session} />
      <Form layout="vertical" component={false}>
        <OrderLinesEditor form={form} currency={invoice.currency} preview={preview} canOverride={canOverride} missingPriceHint={t('invoices.missingNoOverride')} clinical={false} />
      </Form>
      <div style={{ marginTop: 16 }}>
        <EditorButtons pending={replace.isPending} onSave={() => void save()} onCancel={onDone} />
      </div>
    </>
  );
}
