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
import { allowsEdits, allowsLineEdits } from './lifecycle';
import { businessToday, formatDate, isOverdue } from './orderDates';
import { applyLineErrors, describeOrderError, isConflict, needsRefresh } from './orderErrors';
import { OrderAttachments } from './OrderAttachments';
import { OrderLifecycleActions } from './OrderLifecycleActions';
import { OrderLinesEditor, lineFromItem, lineRequest, type LinesFormValues } from './OrderLinesEditor';
import { AssigneePicker, DentistField } from './OrderLookups';
import {
  useOrderQuery,
  useReplaceOrderItemsMutation,
  useUpdateOrderAssignmentsMutation,
  useUpdateOrderDetailsMutation,
  type Order,
  type OrderItem,
  type PartyReference,
} from './ordersApi';
import { OrderStatusTag } from './OrderStatusTag';
import { useLinePreview } from './useLinePreview';

/** Reloads the order and returns it (or undefined when the reload failed). */
type Reload = () => Promise<Order | undefined>;

const datePattern = /^\d{4}-\d{2}-\d{2}$/;

const clean = (value: string) => (value.trim().length === 0 ? null : value.trim());

/**
 * `/orders/:orderId` (Orders.View): the order with its stored price snapshots (Prices.View), its
 * lifecycle actions and separate editors for details, lines and assignments. Each editor keeps the
 * version it started from: a conflict offers a reload that discards the input after a warning and
 * rebuilds the editor from the current order, never an overwrite or a replay.
 */
export function OrderDetailsPage() {
  const { orderId } = useParams();
  const order = useOrderQuery(orderId);
  const reload: Reload = async () => (await order.refetch()).data;

  if (order.data === undefined) {
    return order.isError ? <ErrorState error={order.error} onRetry={() => void order.refetch()} /> : <LoadingState />;
  }

  return <OrderView order={order.data} reload={reload} />;
}

type Editor = 'details' | 'lines' | 'assignments' | undefined;

function OrderView({ order, reload }: { order: Order; reload: Reload }) {
  const { t } = useTranslation();
  const can = useCan();
  const [editor, setEditor] = useState<Editor>(undefined);
  const canSeePrices = can('Prices.View');
  // Editors are offered only when the status and the permissions allow them; when a status change
  // removes that, the open editor disappears with the next order data.
  const canEditDetails = can('Orders.Edit') && allowsEdits(order.status);
  // An order on an active issued invoice keeps its lines and amounts until the invoice is cancelled (T23).
  const invoiced = order.invoiced === true;
  const canEditLines = can('Orders.Edit') && canSeePrices && can('Products.View') && allowsLineEdits(order.status) && !invoiced;
  const canInvoice = can('Invoices.Create') && canSeePrices && (order.status === 'Ready' || order.status === 'Delivered') && !invoiced;
  const canAssign = can('Orders.Assign') && allowsEdits(order.status);
  const { message } = App.useApp();
  // After a conflict reload the open editor is rebuilt (new key) from exactly the order the reload
  // returned (the query may pass it down a moment later), so stale input is never sent with the new
  // version and the editor never starts from the old one.
  const [restarted, setRestarted] = useState<{ generation: number; order: Order | undefined }>({ generation: 0, order: undefined });
  const restart: Reload = async () => {
    const fresh = await reload();
    if (fresh !== undefined) {
      setRestarted((current) => ({ generation: current.generation + 1, order: fresh }));
      void message.info(t('orders.details.reloaded'));
    }

    return fresh;
  };
  const generation = restarted.generation;
  const editorOrder = restarted.order ?? order;
  const open = (next: Editor) => {
    setRestarted((current) => ({ ...current, order: undefined }));
    setEditor(next);
  };
  const close = () => open(undefined);

  return (
    <Space orientation="vertical" size={16} style={{ width: '100%' }}>
      <Card>
        <Flex justify="space-between" align="center" wrap gap={12} style={{ marginBottom: 16 }}>
          <Space size={12} wrap>
            <Typography.Title level={2} style={{ margin: 0 }}>
              {t('orders.details.title', { number: order.number })}
            </Typography.Title>
            <OrderStatusTag status={order.status} overdue={isOverdue(order, businessToday())} />
          </Space>
          <Link to="/orders">{t('orders.back')}</Link>
        </Flex>
        {can('Quotations.View') && order.sourceQuotation !== undefined && order.sourceQuotation !== null && (
          <Typography.Paragraph>
            {t('quotations.sourceQuotation')}: <Link to={`/quotations/${order.sourceQuotation.id}`}>{order.sourceQuotation.number}</Link>
          </Typography.Paragraph>
        )}
        {invoiced && (
          <Alert
            style={{ marginBottom: 16 }}
            type="info"
            showIcon
            title={t('orders.invoiced.title')}
            description={
              <Space orientation="vertical" size={4}>
                <span>{t('orders.invoiced.explain')}</span>
                {can('Invoices.View') && order.activeInvoice !== undefined && order.activeInvoice !== null && (
                  <span>
                    {t('orders.invoiced.activeInvoice')}: <Link to={`/invoices/${order.activeInvoice.id}`}>{order.activeInvoice.number}</Link>
                  </span>
                )}
              </Space>
            }
          />
        )}
        <Space wrap align="start">
          <OrderLifecycleActions order={order} onReload={() => void reload()} />
          {can('Quotations.Manage') && canSeePrices && order.status !== 'Cancelled' && (
            <Link to={`/quotations/from-order/${order.id}`}>
              <Button>{t('quotations.createFromOrder')}</Button>
            </Link>
          )}
          {canInvoice && (
            <Link to={`/invoices/new?mode=orders&orderId=${encodeURIComponent(order.id)}`}>
              <Button>{t('orders.invoiced.createInvoice')}</Button>
            </Link>
          )}
        </Space>
      </Card>

      <Card
        title={t('orders.details.info')}
        extra={
          canEditDetails &&
          editor !== 'details' && (
            <Button icon={<EditOutlined />} onClick={() => open('details')}>
              {t('orders.details.editDetails')}
            </Button>
          )
        }
      >
        {editor === 'details' && canEditDetails ? (
          <DetailsEditor key={generation} order={editorOrder} reload={reload} restart={restart} onDone={close} />
        ) : (
          <Descriptions column={{ xs: 1, md: 2 }} size="small">
            <Descriptions.Item label={t('orders.fields.customer')}>{order.customer.name}</Descriptions.Item>
            <Descriptions.Item label={t('orders.fields.dentist')}>{order.dentist?.name ?? t('orders.lookup.noDentist')}</Descriptions.Item>
            <Descriptions.Item label={t('orders.fields.patientReference')}>{order.patientReference ?? '—'}</Descriptions.Item>
            <Descriptions.Item label={t('orders.fields.currency')}>{order.currency}</Descriptions.Item>
            <Descriptions.Item label={t('orders.fields.receivedDate')}>{formatDate(order.receivedDate)}</Descriptions.Item>
            <Descriptions.Item label={t('orders.fields.dueDate')}>{order.dueDate === null ? '—' : formatDate(order.dueDate)}</Descriptions.Item>
            <Descriptions.Item label={t('orders.fields.notes')} span={2}>
              <span style={{ whiteSpace: 'pre-wrap' }}>{order.notes ?? '—'}</span>
            </Descriptions.Item>
          </Descriptions>
        )}
      </Card>

      <Card
        title={t('orders.fields.assignees')}
        extra={
          canAssign &&
          editor !== 'assignments' && (
            <Button icon={<EditOutlined />} onClick={() => open('assignments')}>
              {t('orders.details.editAssignments')}
            </Button>
          )
        }
      >
        {editor === 'assignments' && canAssign ? (
          <AssignmentsEditor key={generation} order={editorOrder} reload={reload} restart={restart} onDone={close} />
        ) : order.assignees.length === 0 ? (
          <Typography.Text type="secondary">{t('orders.details.noAssignees')}</Typography.Text>
        ) : (
          <Space wrap>
            {order.assignees.map((user) => (
              <Tag key={user.id}>{user.name}</Tag>
            ))}
          </Space>
        )}
      </Card>

      <Card
        title={t('orders.lines.title')}
        extra={
          canEditLines &&
          editor !== 'lines' && (
            <Button icon={<EditOutlined />} onClick={() => open('lines')}>
              {t('orders.details.editLines')}
            </Button>
          )
        }
      >
        {editor === 'lines' && canEditLines ? <LinesEditor key={generation} order={editorOrder} reload={reload} restart={restart} onDone={close} /> : <ItemsTable order={order} />}
      </Card>

      {can('Attachments.View') && <OrderAttachments order={order} onOrderChanged={() => void reload()} />}
    </Space>
  );
}

/** The stored lines; amounts are the backend's snapshots and total, shown only with Prices.View. */
function ItemsTable({ order }: { order: Order }) {
  const { t } = useTranslation();
  const canSeePrices = useCan()('Prices.View');
  return (
    <Table<OrderItem>
      rowKey="id"
      size="small"
      pagination={false}
      scroll={{ x: true }}
      dataSource={[...order.items]}
      columns={[
        { key: 'line', title: '#', render: (_, item) => item.lineNumber },
        { key: 'product', title: t('orders.lines.product'), render: (_, item) => `${item.productCode} · ${item.productName}` },
        { key: 'quantity', title: t('orders.lines.quantity'), align: 'right', render: (_, item) => `${item.quantity} ${item.productUnit}` },
        { key: 'teeth', title: t('orders.lines.teeth'), render: (_, item) => item.teeth.join(', ') },
        { key: 'arch', title: t('orders.lines.arch'), render: (_, item) => (item.arch === null ? '' : t(`orders.arch.${item.arch}`)) },
        { key: 'shade', title: t('orders.lines.shade'), render: (_, item) => item.shade ?? '' },
        ...(canSeePrices
          ? [
              {
                key: 'unitPrice',
                title: t('orders.lines.unitPrice'),
                align: 'right' as const,
                render: (_: unknown, item: OrderItem) => (
                  <Space size={4}>
                    <PriceValue value={item.prices?.unitPrice} currency={order.currency} />
                    {item.prices !== undefined && <Tag color={item.prices.priceSource === 'Manual' ? 'purple' : undefined}>{t(`orders.source.${item.prices.priceSource}`)}</Tag>}
                  </Space>
                ),
              },
              {
                key: 'lineTotal',
                title: t('orders.lines.lineTotal'),
                align: 'right' as const,
                render: (_: unknown, item: OrderItem) => <PriceValue value={item.prices?.lineTotal} currency={order.currency} />,
              },
            ]
          : []),
      ]}
      summary={() =>
        canSeePrices ? (
          <Table.Summary.Row>
            <Table.Summary.Cell index={0} colSpan={7}>
              <Typography.Text strong>{t('orders.fields.total')}</Typography.Text>
            </Table.Summary.Cell>
            <Table.Summary.Cell index={1} align="right">
              <Typography.Text strong>
                <PriceValue value={order.total} currency={order.currency} />
              </Typography.Text>
            </Table.Summary.Cell>
          </Table.Summary.Row>
        ) : undefined
      }
    />
  );
}

/**
 * The version an editor started from, and its conflict handling: a conflict explains that another
 * operation changed the order and offers a reload that, after a warning, discards the input and
 * rebuilds the editor from the current order and version (a stale payload is never sent with a
 * fresh version, and nothing is replayed); a status that no longer allows the edit reloads the
 * order (the editor then closes if it is no longer offered).
 */
function useEditSession(order: Order, reload: Reload, restart: Reload) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  // The version the editor was built from; a reload after a conflict rebuilds the editor (and this).
  const [baseVersion] = useState(order.version);
  const [error, setError] = useState<unknown>(undefined);
  return {
    baseVersion,
    error,
    clear: () => setError(undefined),
    fail: (failure: unknown) => {
      setError(failure);
      if (needsRefresh(failure)) {
        // The editor may close after the reload, so the reason is also shown outside it.
        void message.warning(describeOrderError(failure, t));
        void reload();
      }
    },
    /** Discards the editor's input and rebuilds it from the current order (never replays the change). */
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
      title={describeOrderError(session.error, t)}
      action={
        isConflict(session.error) ? (
          <Popconfirm
            title={t('orders.details.discardTitle')}
            description={t('orders.details.discardWarning')}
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
  order: Order;
  /** Reloads the order (status changes). */
  reload: Reload;
  /** Reloads the order and rebuilds the open editor from it (after a conflict). */
  restart: Reload;
  onDone: () => void;
}

interface DetailsForm {
  dentistId: string;
  patientReference: string;
  receivedDate: string;
  dueDate: string;
  notes: string;
}

/** Dentist, patient reference, dates and notes (Orders.Edit; every status except Cancelled). */
function DetailsEditor({ order, reload, restart, onDone }: EditorProps) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  // The dentist list needs Customers.View; without it the current dentist is kept as it is.
  const canChooseDentist = useCan()('Customers.View');
  const session = useEditSession(order, reload, restart);
  const update = useUpdateOrderDetailsMutation(order.id);
  const form = useForm<DetailsForm>({
    defaultValues: {
      dentistId: order.dentist?.id ?? '',
      patientReference: order.patientReference ?? '',
      receivedDate: order.receivedDate,
      dueDate: order.dueDate ?? '',
      notes: order.notes ?? '',
    },
  });

  const save = form.handleSubmit((values) => {
    session.clear();
    update.mutate(
      {
        dentistId: values.dentistId === '' ? null : values.dentistId,
        patientReference: clean(values.patientReference),
        receivedDate: values.receivedDate,
        dueDate: values.dueDate === '' ? null : values.dueDate,
        notes: clean(values.notes),
        version: session.baseVersion,
      },
      {
        onSuccess: () => {
          void message.success(t('orders.details.saved'));
          onDone();
        },
        onError: (error) => {
          const marked = applyServerErrors(error, form.setError, {
            dentistId: t('orders.validation.dentist'),
            patientReference: t('orders.validation.patientReference'),
            receivedDate: t('orders.validation.receivedDate'),
            dueDate: t('orders.validation.dueDate'),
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
          <Col xs={24} md={8}>
            <FormField control={form.control} name="dentistId" id="details-dentist" label={t('orders.fields.dentistOptional')}>
              {(field) =>
                canChooseDentist ? (
                  <DentistField id={field.id} customerId={order.customer.id} current={order.dentist} value={field.value} onChange={field.onChange} status={field.status} />
                ) : (
                  <Typography.Text id={field.id}>{order.dentist?.name ?? t('orders.lookup.noDentist')}</Typography.Text>
                )
              }
            </FormField>
          </Col>
          <Col xs={24} md={8}>
            <FormField
              control={form.control}
              name="patientReference"
              id="details-patient"
              label={t('orders.fields.patientReferenceOptional')}
              extra={t('orders.patientHelp')}
              rules={{ maxLength: { value: 100, message: t('orders.validation.patientReference') } }}
            >
              {(field) => <Input {...field} maxLength={100} autoComplete="off" />}
            </FormField>
          </Col>
          <Col xs={12} md={4}>
            <FormField control={form.control} name="receivedDate" id="details-received" label={t('orders.fields.receivedDate')} rules={{ validate: (value) => datePattern.test(value) || t('orders.validation.receivedDate') }}>
              {(field) => <Input {...field} type="date" />}
            </FormField>
          </Col>
          <Col xs={12} md={4}>
            <FormField
              control={form.control}
              name="dueDate"
              id="details-due"
              label={t('orders.fields.dueDateOptional')}
              rules={{ validate: (value, values) => value === '' || (datePattern.test(value) && value >= values.receivedDate) || t('orders.validation.dueDate') }}
            >
              {(field) => <Input {...field} type="date" />}
            </FormField>
          </Col>
          <Col xs={24}>
            <FormField control={form.control} name="notes" id="details-notes" label={t('orders.fields.notesOptional')} rules={{ maxLength: { value: 2000, message: t('orders.validation.notes') } }}>
              {(field) => <Input.TextArea {...field} rows={3} maxLength={2000} />}
            </FormField>
          </Col>
        </Row>
      </Form>
      <EditorButtons pending={update.isPending} onSave={() => void save()} onCancel={onDone} />
    </>
  );
}

/** The complete list of assigned employees (Orders.Assign; every status except Cancelled). */
function AssignmentsEditor({ order, reload, restart, onDone }: EditorProps) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const session = useEditSession(order, reload, restart);
  const update = useUpdateOrderAssignmentsMutation(order.id);
  const [assignees, setAssignees] = useState<PartyReference[]>([...order.assignees]);

  const save = () => {
    session.clear();
    update.mutate(
      { assigneeIds: assignees.map((user) => user.id), version: session.baseVersion },
      {
        onSuccess: () => {
          void message.success(t('orders.details.saved'));
          onDone();
        },
        onError: session.fail,
      },
    );
  };

  return (
    <>
      <EditError session={session} />
      <Form layout="vertical" component={false}>
        <Form.Item label={t('orders.fields.assignees')} htmlFor="details-assignees" extra={t('orders.assigneesHelp')}>
          <AssigneePicker id="details-assignees" value={assignees} onChange={setAssignees} style={{ width: '100%' }} />
        </Form.Item>
      </Form>
      <EditorButtons pending={update.isPending} onSave={save} onCancel={onDone} />
    </>
  );
}

/**
 * The lines (Orders.Edit with Prices.View; only Pending, InProgress, Ready). Existing lines keep their
 * id and stored snapshot (never silently repriced); only an authorized manual price changes them.
 * New lines get the current price when saved.
 */
function LinesEditor({ order, reload, restart, onDone }: EditorProps) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const canOverride = useCan()('Prices.Override');
  const session = useEditSession(order, reload, restart);
  const replace = useReplaceOrderItemsMutation(order.id);
  const form = useForm<LinesFormValues>({ defaultValues: { lines: order.items.map(lineFromItem) } });
  const lines = useWatch({ control: form.control, name: 'lines' });
  const preview = useLinePreview(order.customer.id, order.currency, lines);

  const save = async () => {
    session.clear();
    form.clearErrors('root');
    if (!(await form.trigger())) {
      return;
    }

    replace.mutate(
      { items: form.getValues('lines').map((line) => lineRequest(line, order.currency)), version: session.baseVersion },
      {
        onSuccess: () => {
          void message.success(t('orders.details.saved'));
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
        <OrderLinesEditor form={form} currency={order.currency} preview={preview} canOverride={canOverride} />
      </Form>
      <div style={{ marginTop: 16 }}>
        <EditorButtons pending={replace.isPending} onSave={() => void save()} onCancel={onDone} />
      </div>
    </>
  );
}
