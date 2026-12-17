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
import { OrderLinesEditor, lineFromItem, lineRequest, type LinesFormValues } from '../orders/OrderLinesEditor';
import { QuotationActions } from './QuotationActions';
import { describeQuotationError, isConflict, needsRefresh } from './quotationErrors';
import { canEditDetails, canEditLines, isConverted } from './quotationRules';
import { useQuotationQuery, useReplaceQuotationItemsMutation, useUpdateQuotationMutation, type Quotation, type QuotationItem } from './quotationsApi';
import { OrderReference } from './OrderReference';
import { QuotationStatusTag } from './QuotationStatusTag';
import { clean } from './useNonIdempotentCreate';
import { useQuotationLinePreview } from './useQuotationLinePreview';

/** Reloads the quotation and returns it (or undefined when the reload failed). */
type Reload = () => Promise<Quotation | undefined>;

const datePattern = /^\d{4}-\d{2}-\d{2}$/;

/**
 * `/quotations/:quotationId` (Quotations.View): the quotation with its stored snapshots (Prices.View),
 * its actions, its order references and, for drafts only, separate editors for details and lines.
 * Each editor keeps the version it started from: a conflict offers a reload that discards the input
 * after a warning and rebuilds the editor from the current quotation, never an overwrite or a replay.
 * Issued and cancelled quotations are read-only.
 */
export function QuotationDetailsPage() {
  const { quotationId } = useParams();
  const quotation = useQuotationQuery(quotationId);
  const reload: Reload = async () => (await quotation.refetch()).data;

  if (quotation.data === undefined) {
    return quotation.isError ? <ErrorState error={quotation.error} onRetry={() => void quotation.refetch()} /> : <LoadingState />;
  }

  return <QuotationView quotation={quotation.data} reload={reload} />;
}

type Editor = 'details' | 'lines' | undefined;

function QuotationView({ quotation, reload }: { quotation: Quotation; reload: Reload }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const can = useCan();
  const [editor, setEditor] = useState<Editor>(undefined);
  const editDetails = canEditDetails(quotation, can);
  const editLines = canEditLines(quotation, can);
  // After a conflict reload the open editor is rebuilt (new key) from exactly the reloaded quotation.
  const [restarted, setRestarted] = useState<{ generation: number; quotation: Quotation | undefined }>({ generation: 0, quotation: undefined });
  const restart: Reload = async () => {
    const fresh = await reload();
    if (fresh !== undefined) {
      setRestarted((current) => ({ generation: current.generation + 1, quotation: fresh }));
      void message.info(t('quotations.details.reloaded'));
    }

    return fresh;
  };
  const editorQuotation = restarted.quotation ?? quotation;
  const open = (next: Editor) => {
    setRestarted((current) => ({ ...current, quotation: undefined }));
    setEditor(next);
  };
  const close = () => open(undefined);

  return (
    <Space orientation="vertical" size={16} style={{ width: '100%' }}>
      <Card>
        <Flex justify="space-between" align="center" wrap gap={12} style={{ marginBottom: 16 }}>
          <Space size={12} wrap>
            <Typography.Title level={2} style={{ margin: 0 }}>
              {quotation.number === null ? t('quotations.details.draftTitle') : t('quotations.details.title', { number: quotation.number })}
            </Typography.Title>
            <QuotationStatusTag status={quotation.status} converted={isConverted(quotation)} />
          </Space>
          <Link to="/quotations">{t('quotations.back')}</Link>
        </Flex>
        {quotation.status !== 'Draft' && <Typography.Paragraph type="secondary">{t(quotation.status === 'Issued' ? 'quotations.details.issuedReadOnly' : 'quotations.details.cancelledReadOnly')}</Typography.Paragraph>}
        <QuotationActions quotation={quotation} onReload={reload} />
      </Card>

      <Card
        title={t('quotations.details.info')}
        extra={
          editDetails &&
          editor !== 'details' && (
            <Button icon={<EditOutlined />} onClick={() => open('details')}>
              {t('quotations.details.editDetails')}
            </Button>
          )
        }
      >
        {editor === 'details' && editDetails ? (
          <DetailsEditor key={restarted.generation} quotation={editorQuotation} reload={reload} restart={restart} onDone={close} />
        ) : (
          <Descriptions column={{ xs: 1, md: 2 }} size="small">
            <Descriptions.Item label={t('quotations.fields.customer')}>{quotation.customer.name}</Descriptions.Item>
            <Descriptions.Item label={t('orders.fields.dentist')}>{quotation.dentist?.name ?? t('orders.lookup.noDentist')}</Descriptions.Item>
            <Descriptions.Item label={t('orders.fields.patientReference')}>{quotation.patientReference ?? '—'}</Descriptions.Item>
            <Descriptions.Item label={t('quotations.fields.currency')}>{quotation.currency}</Descriptions.Item>
            <Descriptions.Item label={t('quotations.fields.issueDate')}>{quotation.issueDate === null ? '—' : formatDate(quotation.issueDate)}</Descriptions.Item>
            <Descriptions.Item label={t('quotations.fields.validUntil')}>{quotation.validUntil === null ? '—' : formatDate(quotation.validUntil)}</Descriptions.Item>
            {quotation.sourceOrder !== null && (
              <Descriptions.Item label={t('quotations.sourceOrder')}>
                <OrderReference order={quotation.sourceOrder} />
              </Descriptions.Item>
            )}
            {quotation.convertedOrder !== undefined && quotation.convertedOrder !== null && (
              <Descriptions.Item label={t('quotations.convertedOrder')}>
                <OrderReference order={quotation.convertedOrder} />
              </Descriptions.Item>
            )}
            <Descriptions.Item label={t('orders.fields.notes')} span={2}>
              <span style={{ whiteSpace: 'pre-wrap' }}>{quotation.notes ?? '—'}</span>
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
              {t('quotations.details.editLines')}
            </Button>
          )
        }
      >
        {editor === 'lines' && editLines ? (
          <LinesEditor key={restarted.generation} quotation={editorQuotation} reload={reload} restart={restart} onDone={close} />
        ) : (
          <ItemsTable quotation={quotation} />
        )}
      </Card>
    </Space>
  );
}

/** The stored lines; amounts are the backend's snapshots and total, shown only with Prices.View. */
function ItemsTable({ quotation }: { quotation: Quotation }) {
  const { t } = useTranslation();
  const canSeePrices = useCan()('Prices.View');
  return (
    <Table<QuotationItem>
      rowKey="id"
      size="small"
      pagination={false}
      scroll={{ x: true }}
      dataSource={[...quotation.items]}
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
                render: (_: unknown, item: QuotationItem) => (
                  <Space size={4}>
                    <PriceValue value={item.prices?.unitPrice} currency={quotation.currency} />
                    {item.prices !== undefined && <Tag color={item.prices.priceSource === 'Manual' ? 'purple' : undefined}>{t(`orders.source.${item.prices.priceSource}`)}</Tag>}
                  </Space>
                ),
              },
              {
                key: 'lineTotal',
                title: t('orders.lines.lineTotal'),
                align: 'right' as const,
                render: (_: unknown, item: QuotationItem) => <PriceValue value={item.prices?.lineTotal} currency={quotation.currency} />,
              },
            ]
          : []),
      ]}
      summary={() =>
        canSeePrices ? (
          <Table.Summary.Row>
            <Table.Summary.Cell index={0} colSpan={7}>
              <Typography.Text strong>{t('quotations.fields.total')}</Typography.Text>
            </Table.Summary.Cell>
            <Table.Summary.Cell index={1} align="right">
              <Typography.Text strong>
                <PriceValue value={quotation.total} currency={quotation.currency} />
              </Typography.Text>
            </Table.Summary.Cell>
          </Table.Summary.Row>
        ) : undefined
      }
    />
  );
}

/** The version an editor started from, and its conflict handling (as the order editors, T17). */
function useEditSession(quotation: Quotation, reload: Reload, restart: Reload) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const [baseVersion] = useState(quotation.version);
  const [error, setError] = useState<unknown>(undefined);
  return {
    baseVersion,
    error,
    clear: () => setError(undefined),
    fail: (failure: unknown) => {
      setError(failure);
      if (needsRefresh(failure)) {
        // The editor closes after the reload (no longer a draft), so the reason is also shown outside it.
        void message.warning(describeQuotationError(failure, t));
        void reload();
      }
    },
    /** Discards the editor's input and rebuilds it from the current quotation (never replays the change). */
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
      title={describeQuotationError(session.error, t)}
      action={
        isConflict(session.error) ? (
          <Popconfirm
            title={t('quotations.details.discardTitle')}
            description={t('quotations.details.discardWarning')}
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
  quotation: Quotation;
  reload: Reload;
  restart: Reload;
  onDone: () => void;
}

interface DetailsForm {
  dentistId: string;
  patientReference: string;
  validUntil: string;
  notes: string;
}

/** Dentist, patient reference, validity and notes of a draft (Quotations.Manage). */
function DetailsEditor({ quotation, reload, restart, onDone }: EditorProps) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const canChooseDentist = useCan()('Customers.View');
  const session = useEditSession(quotation, reload, restart);
  const update = useUpdateQuotationMutation(quotation.id);
  const form = useForm<DetailsForm>({
    defaultValues: {
      dentistId: quotation.dentist?.id ?? '',
      patientReference: quotation.patientReference ?? '',
      validUntil: quotation.validUntil ?? '',
      notes: quotation.notes ?? '',
    },
  });

  const save = form.handleSubmit((values) => {
    session.clear();
    update.mutate(
      {
        dentistId: values.dentistId === '' ? null : values.dentistId,
        patientReference: clean(values.patientReference),
        validUntil: values.validUntil === '' ? null : values.validUntil,
        notes: clean(values.notes),
        version: session.baseVersion,
      },
      {
        onSuccess: () => {
          void message.success(t('quotations.details.saved'));
          onDone();
        },
        onError: (error) => {
          const marked = applyServerErrors(error, form.setError, {
            dentistId: t('orders.validation.dentist'),
            patientReference: t('orders.validation.patientReference'),
            validUntil: t('quotations.validation.validUntil'),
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
            <FormField control={form.control} name="dentistId" id="quotation-details-dentist" label={t('orders.fields.dentistOptional')}>
              {(field) =>
                canChooseDentist ? (
                  <DentistField id={field.id} customerId={quotation.customer.id} current={quotation.dentist} value={field.value} onChange={field.onChange} status={field.status} />
                ) : (
                  <Typography.Text id={field.id}>{quotation.dentist?.name ?? t('orders.lookup.noDentist')}</Typography.Text>
                )
              }
            </FormField>
          </Col>
          <Col xs={24} md={8}>
            <FormField
              control={form.control}
              name="patientReference"
              id="quotation-details-patient"
              label={t('orders.fields.patientReferenceOptional')}
              extra={t('orders.patientHelp')}
              rules={{ maxLength: { value: 100, message: t('orders.validation.patientReference') } }}
            >
              {(field) => <Input {...field} maxLength={100} autoComplete="off" />}
            </FormField>
          </Col>
          <Col xs={24} md={8}>
            <FormField
              control={form.control}
              name="validUntil"
              id="quotation-details-valid-until"
              label={t('quotations.fields.validUntilOptional')}
              extra={t('quotations.validUntilHelp')}
              rules={{ validate: (value) => value === '' || datePattern.test(value) || t('quotations.validation.validUntil') }}
            >
              {(field) => <Input {...field} type="date" />}
            </FormField>
          </Col>
          <Col xs={24}>
            <FormField control={form.control} name="notes" id="quotation-details-notes" label={t('orders.fields.notesOptional')} rules={{ maxLength: { value: 2000, message: t('orders.validation.notes') } }}>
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
 * The lines of a draft (Quotations.Manage with Prices.View). Existing lines keep their id and stored
 * snapshot (never silently repriced); only an authorized manual price changes them. New lines get the
 * current price when saved.
 */
function LinesEditor({ quotation, reload, restart, onDone }: EditorProps) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const canOverride = useCan()('Prices.Override');
  const session = useEditSession(quotation, reload, restart);
  const replace = useReplaceQuotationItemsMutation(quotation.id);
  const form = useForm<LinesFormValues>({ defaultValues: { lines: quotation.items.map(lineFromItem) } });
  const lines = useWatch({ control: form.control, name: 'lines' });
  const preview = useQuotationLinePreview(quotation.customer.id, quotation.currency, lines);

  const save = async () => {
    session.clear();
    form.clearErrors('root');
    if (!(await form.trigger())) {
      return;
    }

    replace.mutate(
      { items: form.getValues('lines').map((line) => lineRequest(line, quotation.currency)), version: session.baseVersion },
      {
        onSuccess: () => {
          void message.success(t('quotations.details.saved'));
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
        <OrderLinesEditor form={form} currency={quotation.currency} preview={preview} canOverride={canOverride} missingPriceHint={t('quotations.missingNoOverride')} />
      </Form>
      <div style={{ marginTop: 16 }}>
        <EditorButtons pending={replace.isPending} onSave={() => void save()} onCancel={onDone} />
      </div>
    </>
  );
}
