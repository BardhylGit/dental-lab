import { Alert, App, Button, Card, Col, Flex, Form, Input, Modal, Popconfirm, Radio, Row, Select, Space, Typography } from 'antd';
import { useState } from 'react';
import { useForm, useWatch } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { Link, useBlocker, useNavigate, useSearchParams } from 'react-router';
import { FormField } from '../../shared/forms/FormField';
import { applyServerErrors } from '../../shared/forms/serverErrors';
import { useCan } from '../auth/AuthProvider';
import { businessToday, formatDate } from '../orders/orderDates';
import { useIdempotentSubmission } from '../orders/useIdempotentCreate';
import { clean } from '../quotations/useNonIdempotentCreate';
import {
  maxMovementReasonLength,
  movementTypes,
  useMaterialStockQuery,
  useRecordMovementMutation,
  type BatchStock,
  type Movement,
  type MovementType,
  type RecordMovementRequest,
  type StockLine,
} from './inventoryApi';
import { describeInventoryError, isStockShortage } from './inventoryErrors';
import { InventoryPage } from './InventoryShared';
import { MaterialPicker } from './MaterialPicker';
import { OrderPicker, type OrderChoice } from './OrderPicker';
import { isExpired, parseQuantity, quantityWithUnit, type QuantityProblem } from './quantities';

type Direction = 'increase' | 'decrease';

interface MovementForm {
  type: MovementType | '';
  materialId: string;
  batchId: string;
  direction: Direction;
  quantity: string;
  movementDate: string;
  reason: string;
}

const datePattern = /^\d{4}-\d{2}-\d{2}$/u;
const earliestMovementDate = '2000-01-01';

/**
 * `/inventory/movements/new` (Inventory.Manage): records one StockIn, StockOut or Adjustment. Choosing
 * the material and its batches uses the stock (Inventory.View). `?materialId=` preselects a material.
 */
export function MovementCreatePage() {
  const { t } = useTranslation();
  const can = useCan();
  const [searchParams] = useSearchParams();
  const needs = (['Inventory.View'] as const).filter((permission) => !can(permission));

  return (
    <InventoryPage title={t('inventory.create.title')} help={t('inventory.create.help')} actions={<Link to="/inventory/movements">{t('inventory.create.back')}</Link>}>
      {needs.length > 0 ? (
        <Alert type="info" showIcon title={t('inventory.create.needs', { permissions: needs.map((permission) => t(`permissions.${permission}`)).join(', ') })} />
      ) : (
        <MovementFormCard initialMaterialId={searchParams.get('materialId') ?? undefined} />
      )}
    </InventoryPage>
  );
}

/**
 * The movement form. The quantity is typed as text and checked exactly against the material's unit
 * decimals (never rounded); an adjustment's direction is chosen separately and the signed quantity is
 * sent. The backend checks everything again under its locks: stock never becomes negative, for the
 * material or the batch, also against concurrent movements. A backdated movement is checked against the
 * current stock, not a reconstructed balance at its date.
 *
 * Recording uses the shared Idempotency-Key submission: one key per attempt; after an uncertain outcome
 * the same request can be retried with the same key, or the attempt abandoned after a warning; nothing
 * is resent automatically.
 */
function MovementFormCard({ initialMaterialId }: { initialMaterialId: string | undefined }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const navigate = useNavigate();
  const canPickOrders = useCan()('Orders.View');
  const record = useRecordMovementMutation();
  const submission = useIdempotentSubmission(record);
  // Leaving the page while an attempt is unresolved asks first (the movement may already be recorded).
  const blocker = useBlocker(() => submission.isUnresolved());
  // `undefined` until the user picks or clears a material: the preselected one (once loaded) is shown.
  const [chosen, setChosen] = useState<StockLine | null | undefined>(undefined);
  const [order, setOrder] = useState<OrderChoice | undefined>(undefined);
  const [formError, setFormError] = useState<unknown>(undefined);
  const [changedWhileUnresolved, setChangedWhileUnresolved] = useState(false);
  const today = businessToday();
  const form = useForm<MovementForm>({
    defaultValues: { type: '', materialId: initialMaterialId ?? '', batchId: '', direction: 'increase', quantity: '', movementDate: today, reason: '' },
  });
  const [type, materialId, batchId, direction, movementDate] = useWatch({ control: form.control, name: ['type', 'materialId', 'batchId', 'direction', 'movementDate'] });

  // The chosen material's current stock and batches (fetched again after every movement attempt).
  const materialStock = useMaterialStockQuery(materialId === '' ? undefined : materialId);
  const material = chosen === undefined ? materialStock.data?.stock : (chosen ?? undefined);
  const line = materialId === '' ? undefined : (materialStock.data?.stock ?? material);
  const batches = materialStock.data?.batches ?? [];
  const batch = batches.find((candidate) => candidate.batchId === batchId);

  const increases = type === 'StockIn' || (type === 'Adjustment' && direction === 'increase');
  const decimals = line?.quantityDecimals ?? 3;

  const quantityMessage = (problem: QuantityProblem): string => {
    switch (problem) {
      case 'required':
        return t('inventory.validation.quantityRequired');
      case 'positive':
        return t('inventory.validation.quantityPositive');
      case 'whole':
        return t('inventory.validation.quantityWhole');
      case 'scale':
        return t('inventory.validation.quantityScale', { count: decimals });
      case 'tooLarge':
        return t('inventory.validation.quantityTooLarge');
      default:
        return t('inventory.validation.quantityFormat');
    }
  };

  const onSuccess = (movement: Movement) => {
    void message.success(t('inventory.create.done'));
    void navigate(`/inventory/stock/${movement.material.id}`, { replace: true });
  };

  const onRejected = (error: unknown) => {
    const marked = applyServerErrors(error, form.setError, {
      type: t('inventory.validation.type'),
      materialId: t('inventory.validation.material'),
      batchId: t('inventory.validation.batch'),
      quantity: t('inventory.validation.quantityScale', { count: decimals }),
      movementDate: t('inventory.validation.movementDate'),
      reason: t('inventory.validation.reason'),
    });
    if (!marked) {
      setFormError(error);
    }
  };

  const onSubmit = async () => {
    setFormError(undefined);
    const valid = await form.trigger();
    const values = form.getValues();
    const parsed = parseQuantity(values.quantity, decimals);
    if (!valid || values.type === '' || line === undefined || !parsed.ok) {
      return;
    }

    const request: RecordMovementRequest = {
      type: values.type,
      materialId: line.material.id,
      batchId: line.tracksBatches ? values.batchId : null,
      quantity: values.type === 'Adjustment' && values.direction === 'decrease' ? -parsed.value : parsed.value,
      movementDate: values.movementDate,
      orderId: values.type === 'StockOut' ? (order?.id ?? null) : null,
      reason: clean(values.reason),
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

  const batchLabel = (candidate: BatchStock) => {
    const parts = [
      candidate.lotNumber,
      candidate.expiryDate === null ? t('inventory.batch.noExpiry') : isExpired(candidate.expiryDate, today) ? t('inventory.batch.expiredOn', { date: formatDate(candidate.expiryDate) }) : formatDate(candidate.expiryDate),
      line === undefined ? '' : quantityWithUnit(candidate.quantity, line.quantityDecimals, line.material.unit),
    ];
    return `${parts.filter((part) => part.length > 0).join(' · ')}${candidate.isActive ? '' : ` (${t('inventory.create.inactiveBatch')})`}`;
  };

  return (
    <Card>
      {submission.unresolved && (
        <Alert
          style={{ marginBottom: 16 }}
          type="warning"
          showIcon
          role="alert"
          title={t('inventory.uncertain.title')}
          description={
            <Space orientation="vertical" size={4}>
              <span>{t('inventory.uncertain.description')}</span>
              {submission.lastError !== undefined && <span>{describeInventoryError(submission.lastError, t)}</span>}
              {changedWhileUnresolved && <Typography.Text strong>{t('inventory.create.changedWhileUnresolved')}</Typography.Text>}
            </Space>
          }
          action={
            <Space orientation="vertical" size={4}>
              <Button size="small" type="primary" loading={submission.pending} disabled={submission.pending} onClick={retry}>
                {t('inventory.uncertain.retry')}
              </Button>
              <Popconfirm
                title={t('inventory.uncertain.abandonTitle')}
                description={t('inventory.uncertain.abandonWarning')}
                okText={t('inventory.uncertain.abandonConfirm')}
                cancelText={t('common.cancel')}
                onConfirm={abandon}
              >
                <Button size="small" disabled={submission.pending}>
                  {t('inventory.uncertain.abandon')}
                </Button>
              </Popconfirm>
            </Space>
          }
        />
      )}
      {blocker.state === 'blocked' && (
        <Modal
          open
          title={t('inventory.uncertain.leaveTitle')}
          okText={t('inventory.uncertain.leaveConfirm')}
          cancelText={t('common.cancel')}
          onOk={() => blocker.proceed()}
          onCancel={() => blocker.reset()}
        >
          {t('inventory.uncertain.abandonWarning')}
        </Modal>
      )}
      <Form layout="vertical" component={false}>
        <FormField control={form.control} name="type" id="movement-type" label={t('inventory.create.fields.type')} rules={{ validate: (value) => value !== '' || t('inventory.validation.type') }}>
          {(field) => (
            <Radio.Group
              id={field.id}
              value={field.value}
              optionType="button"
              buttonStyle="solid"
              onChange={(event) => field.onChange(event.target.value as MovementType)}
              options={movementTypes.map((value) => ({ value, label: t(`inventory.type.${value}`) }))}
            />
          )}
        </FormField>
        <Row gutter={16}>
          <Col xs={24} md={12}>
            <FormField control={form.control} name="materialId" id="movement-material" label={t('inventory.create.fields.material')} rules={{ validate: (value) => value !== '' || t('inventory.validation.material') }}>
              {(field) => (
                <MaterialPicker
                  id={field.id}
                  status={field.status}
                  placeholder={t('inventory.create.materialPlaceholder')}
                  value={material}
                  onChange={(choice) => {
                    setChosen(choice ?? null);
                    field.onChange(choice?.material.id ?? '');
                    form.setValue('batchId', '');
                    form.clearErrors(['batchId', 'quantity']);
                  }}
                />
              )}
            </FormField>
          </Col>
          {line?.tracksBatches === true && (
            <Col xs={24} md={12}>
              <FormField
                control={form.control}
                name="batchId"
                id="movement-batch"
                label={t('inventory.create.fields.batch')}
                rules={{ validate: (value) => value !== '' || t('inventory.validation.batch') }}
              >
                {(field) => (
                  <Select<string>
                    id={field.id}
                    status={field.status}
                    value={field.value === '' ? undefined : field.value}
                    placeholder={t('inventory.create.batchPlaceholder')}
                    loading={materialStock.isFetching}
                    onChange={field.onChange}
                    options={batches.map((candidate) => ({
                      value: candidate.batchId,
                      label: batchLabel(candidate),
                      // An inactive batch only gives out what is left (the backend refuses anything else).
                      disabled: !candidate.isActive && increases,
                    }))}
                  />
                )}
              </FormField>
            </Col>
          )}
        </Row>
        {line !== undefined && (
          <Space orientation="vertical" size={8} style={{ width: '100%', marginBottom: 16 }}>
            <Typography.Text data-testid="movement-current-stock">
              {t('inventory.create.currentStock', { quantity: quantityWithUnit(line.quantity, line.quantityDecimals, line.material.unit) })}
            </Typography.Text>
            {batch !== undefined && (
              <Typography.Text>{t('inventory.create.currentBatchStock', { quantity: quantityWithUnit(batch.quantity, line.quantityDecimals, line.material.unit) })}</Typography.Text>
            )}
            {!line.isActive && <Alert type="info" showIcon title={t('inventory.create.inactiveMaterial')} />}
            {line.tracksBatches && materialStock.data !== undefined && batches.length === 0 && <Alert type="warning" showIcon title={t('inventory.create.noBatches')} />}
            {batch?.expiryDate !== undefined && batch.expiryDate !== null && isExpired(batch.expiryDate, today) && (
              <Alert type="warning" showIcon title={t('inventory.create.expiredBatch', { date: formatDate(batch.expiryDate) })} />
            )}
          </Space>
        )}
        <Row gutter={16}>
          {type === 'Adjustment' && (
            <Col xs={24} md={8}>
              <FormField control={form.control} name="direction" id="movement-direction" label={t('inventory.direction.label')}>
                {(field) => (
                  <Radio.Group
                    id={field.id}
                    value={field.value}
                    optionType="button"
                    onChange={(event) => field.onChange(event.target.value as Direction)}
                    options={[
                      { value: 'increase', label: t('inventory.direction.increase') },
                      { value: 'decrease', label: t('inventory.direction.decrease') },
                    ]}
                  />
                )}
              </FormField>
            </Col>
          )}
          <Col xs={24} md={8}>
            <FormField
              control={form.control}
              name="quantity"
              id="movement-quantity"
              label={t('inventory.create.fields.quantity')}
              extra={
                line === undefined
                  ? undefined
                  : line.quantityDecimals === 0
                    ? t('inventory.create.quantityHelpWhole', { unit: line.material.unit })
                    : t('inventory.create.quantityHelpDecimals', { unit: line.material.unit, count: line.quantityDecimals })
              }
              rules={{
                validate: (value) => {
                  const parsed = parseQuantity(value, decimals);
                  return parsed.ok || quantityMessage(parsed.reason);
                },
              }}
            >
              {(field) => <Input {...field} inputMode="decimal" autoComplete="off" suffix={line?.material.unit} />}
            </FormField>
          </Col>
          <Col xs={24} md={8}>
            <FormField
              control={form.control}
              name="movementDate"
              id="movement-date"
              label={t('inventory.create.fields.movementDate')}
              extra={datePattern.test(movementDate) && movementDate < today ? t('inventory.create.backdatedNote') : undefined}
              rules={{ validate: (value) => (datePattern.test(value) && value >= earliestMovementDate && value <= businessToday()) || t('inventory.validation.movementDate') }}
            >
              {(field) => <Input {...field} type="date" max={today} min={earliestMovementDate} />}
            </FormField>
          </Col>
        </Row>
        {type === 'StockOut' && canPickOrders && (
          <Form.Item label={t('inventory.create.fields.order')} htmlFor="movement-order">
            <OrderPicker id="movement-order" value={order} onChange={setOrder} placeholder={t('inventory.create.orderPlaceholder')} />
          </Form.Item>
        )}
        <FormField
          control={form.control}
          name="reason"
          id="movement-reason"
          label={t(type === 'Adjustment' ? 'inventory.create.fields.reason' : 'inventory.create.fields.reasonOptional')}
          rules={{
            validate: (value) => {
              if (type === 'Adjustment' && value.trim().length === 0) {
                return t('inventory.validation.reasonRequired');
              }

              return value.length <= maxMovementReasonLength || t('inventory.validation.reason');
            },
          }}
        >
          {(field) => <Input.TextArea {...field} rows={2} maxLength={maxMovementReasonLength} />}
        </FormField>
      </Form>
      {formError !== undefined && (
        // After a stock shortage the material's stock is fetched again (the mutation invalidates it), so
        // the current stock shown above is the one the backend checked against.
        <Alert style={{ marginBottom: 16 }} type="error" showIcon role="alert" title={describeInventoryError(formError, t)} data-shortage={isStockShortage(formError) ? 'true' : undefined} />
      )}
      <Flex wrap gap={8}>
        <Button type="primary" loading={submission.pending} disabled={submission.pending} onClick={() => void onSubmit()}>
          {t('inventory.create.save')}
        </Button>
        <Link to="/inventory/movements">
          <Button>{t('common.cancel')}</Button>
        </Link>
      </Flex>
    </Card>
  );
}
