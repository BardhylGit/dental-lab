import { Alert, App, Button, Card, Col, Flex, Form, Input, Popconfirm, Row, Select, Space, Switch, Typography } from 'antd';
import { useEffect, useState } from 'react';
import { useForm, useWatch } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { Link, useNavigate, useParams } from 'react-router';
import { FormField } from '../../shared/forms/FormField';
import { applyServerErrors } from '../../shared/forms/serverErrors';
import { ErrorState, LoadingState } from '../../shared/ui/States';
import { useCan } from '../auth/AuthProvider';
import { amountOf, amountRule, amountText, formatAmount } from '../catalog/money';
import { currencies, type Currency } from '../customers/customersApi';
import {
  useDeleteMaterialMutation,
  useMaterialCategoriesQuery,
  useMaterialQuery,
  useSaveMaterialMutation,
  useSetMaterialCostMutation,
  type Material,
  type SaveMaterialRequest,
} from './inventoryApi';
import { describeInventoryError, errorCode } from './inventoryErrors';
import { ActiveTag } from './InventoryShared';
import { MaterialBatchesCard } from './MaterialBatchesCard';
import { maxQuantityDecimals, parseQuantity, quantityText } from './quantities';
import { SupplierPicker, type SupplierChoice } from './SupplierPicker';

interface MaterialForm {
  code: string;
  name: string;
  unit: string;
  quantityDecimals: number;
  minimumQuantity: string;
  categoryId: string;
  supplierId: string;
  tracksBatches: boolean;
  isActive: boolean;
}

const none = '';
const codePattern = /^[A-Za-z0-9][A-Za-z0-9._-]*$/u;

const emptyForm: MaterialForm = { code: '', name: '', unit: '', quantityDecimals: 0, minimumQuantity: '', categoryId: none, supplierId: none, tracksBatches: false, isActive: true };

const toForm = (material: Material): MaterialForm => ({
  code: material.code,
  name: material.name,
  unit: material.unit,
  quantityDecimals: material.quantityDecimals,
  minimumQuantity: quantityText(material.minimumQuantity, material.quantityDecimals),
  categoryId: material.category?.id ?? none,
  supplierId: material.supplier?.id ?? none,
  tracksBatches: material.tracksBatches,
  isActive: material.isActive,
});

/**
 * `/inventory/materials/new` (Materials.Manage) and `/inventory/materials/:materialId` (Materials.View;
 * read-only without Materials.Manage). The informational cost is a separate card and operation
 * (Materials.ViewCost to see; also Materials.Manage to change); batches are listed for batch-tracked
 * materials. Stock is never shown or changed here: it is the ledger (stock section).
 */
export function MaterialEditorPage() {
  const { materialId } = useParams();
  const material = useMaterialQuery(materialId);
  const canViewCost = useCan()('Materials.ViewCost');

  if (materialId === undefined) {
    return <MaterialFormCard material={undefined} onReload={() => undefined} />;
  }

  if (material.data === undefined) {
    return material.isError ? (
      <Card>
        <ErrorState error={material.error} onRetry={() => void material.refetch()} />
      </Card>
    ) : (
      <LoadingState />
    );
  }

  return (
    <Space orientation="vertical" size={16} style={{ width: '100%' }}>
      <MaterialFormCard material={material.data} onReload={() => void material.refetch()} />
      {canViewCost && <MaterialCostCard material={material.data} onReload={() => void material.refetch()} />}
      <MaterialBatchesCard material={material.data} />
    </Space>
  );
}

function MaterialFormCard({ material, onReload }: { material: Material | undefined; onReload: () => void }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const navigate = useNavigate();
  const can = useCan();
  const canManage = can('Materials.Manage');
  const categories = useMaterialCategoriesQuery();
  // The supplier chosen in this form (its name is shown; the form keeps only the id).
  const [chosenSupplier, setChosenSupplier] = useState<SupplierChoice | undefined>(undefined);
  const save = useSaveMaterialMutation();
  const remove = useDeleteMaterialMutation();
  const [formError, setFormError] = useState<unknown>(undefined);
  const { control, handleSubmit, reset, setError } = useForm<MaterialForm>({ defaultValues: material === undefined ? emptyForm : toForm(material) });
  const decimals = useWatch({ control, name: 'quantityDecimals' });
  const readOnly = !canManage;

  useEffect(() => {
    if (material !== undefined) {
      reset(toForm(material));
    }
  }, [reset, material]);

  const onSubmit = (values: MaterialForm) => {
    setFormError(undefined);
    const minimum = values.minimumQuantity.trim().length === 0 ? null : parseQuantity(values.minimumQuantity, values.quantityDecimals, true);
    const request: SaveMaterialRequest = {
      code: values.code.trim(),
      name: values.name.trim(),
      unit: values.unit.trim(),
      quantityDecimals: values.quantityDecimals,
      minimumQuantity: minimum !== null && minimum.ok ? minimum.value : null,
      categoryId: values.categoryId === none ? null : values.categoryId,
      supplierId: values.supplierId === none ? null : values.supplierId,
      tracksBatches: values.tracksBatches,
      ...(material === undefined ? {} : { isActive: values.isActive, version: material.version }),
    };

    save.mutate(
      { id: material?.id, request },
      {
        onSuccess: (saved) => {
          if (material === undefined) {
            void message.success(t('inventory.materials.editor.created'));
            void navigate(`/inventory/materials/${saved.id}`, { replace: true });
          } else {
            void message.success(t('inventory.materials.editor.saved'));
          }
        },
        onError: (error) => {
          const code = errorCode(error);
          if (code === 'material_code_taken') {
            setError('code', { type: 'server', message: t('inventory.errors.materialCodeTaken') }, { shouldFocus: true });
            return;
          }

          if (code === 'material_quantity_decimals_incompatible') {
            setError('quantityDecimals', { type: 'server', message: t('inventory.errors.decimalsIncompatible') }, { shouldFocus: true });
            return;
          }

          if (code === 'supplier_inactive') {
            setError('supplierId', { type: 'server', message: t('inventory.errors.supplierInactive') }, { shouldFocus: true });
            return;
          }

          const marked = applyServerErrors(error, setError, {
            code: t('inventory.validation.code'),
            name: t('inventory.validation.name'),
            unit: t('inventory.validation.unit'),
            minimumQuantity: t('inventory.validation.minimumQuantity'),
            categoryId: t('inventory.validation.category'),
            supplierId: t('inventory.validation.supplier'),
          });
          if (!marked) {
            setFormError(error);
          }
        },
      },
    );
  };

  const onDelete = () => {
    if (material === undefined) {
      return;
    }

    setFormError(undefined);
    remove.mutate(material.id, {
      onSuccess: () => {
        void message.success(t('inventory.materials.editor.deleted'));
        void navigate('/inventory/materials', { replace: true });
      },
      onError: (error) => setFormError(error),
    });
  };

  const conflict = errorCode(formError) === 'concurrency_conflict';
  // The current category and supplier stay selectable even when not in the loaded lists (e.g. an inactive supplier).
  const categoryOptions = [
    { value: none, label: t('inventory.materials.none') },
    ...(material?.category !== null && material?.category !== undefined && !(categories.data ?? []).some((category) => category.id === material.category?.id)
      ? [{ value: material.category.id, label: material.category.name }]
      : []),
    ...(categories.data ?? []).map((category) => ({ value: category.id, label: category.name })),
  ];
  // The current supplier stays shown even when it isn't on the searched page (e.g. now inactive).
  const supplierOf = (supplierId: string): SupplierChoice | undefined => {
    if (supplierId === none) {
      return undefined;
    }

    if (chosenSupplier?.id === supplierId) {
      return chosenSupplier;
    }

    return material?.supplier?.id === supplierId ? material.supplier : undefined;
  };

  return (
    <Card>
      <Flex justify="space-between" align="center" wrap gap={12} style={{ marginBottom: 16 }}>
        <Space wrap align="center">
          <Typography.Title level={2} style={{ margin: 0 }}>
            {material === undefined ? t('inventory.materials.editor.createTitle') : `${material.code} · ${material.name}`}
          </Typography.Title>
          {material !== undefined && <ActiveTag active={material.isActive} />}
        </Space>
        <Space wrap>
          {material !== undefined && can('Inventory.View') && <Link to={`/inventory/stock/${material.id}`}>{t('inventory.materials.editor.openStock')}</Link>}
          <Link to="/inventory/materials">{t('inventory.materials.editor.back')}</Link>
        </Space>
      </Flex>
      {material !== undefined && <Alert style={{ marginBottom: 16 }} type="info" showIcon title={t('inventory.materials.editor.historyNote')} />}
      {formError !== undefined && (
        <Alert
          style={{ marginBottom: 16 }}
          type="error"
          showIcon
          role="alert"
          title={describeInventoryError(formError, t)}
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
      <form noValidate onSubmit={(event) => void handleSubmit(onSubmit)(event)}>
        <Form layout="vertical" component={false}>
          <Row gutter={16}>
            <Col xs={24} md={8}>
              <FormField control={control} name="code" id="material-code" label={t('inventory.materials.fields.code')} rules={{ validate: (value) => (codePattern.test(value.trim()) && value.trim().length <= 30) || t('inventory.validation.code') }}>
                {(field) => <Input {...field} maxLength={30} autoComplete="off" disabled={readOnly} />}
              </FormField>
            </Col>
            <Col xs={24} md={16}>
              <FormField control={control} name="name" id="material-name" label={t('inventory.materials.fields.name')} rules={{ validate: (value) => value.trim().length > 0 || t('inventory.validation.name') }}>
                {(field) => <Input {...field} maxLength={200} autoComplete="off" disabled={readOnly} />}
              </FormField>
            </Col>
            <Col xs={24} md={8}>
              <FormField control={control} name="unit" id="material-unit" label={t('inventory.materials.fields.unit')} rules={{ validate: (value) => value.trim().length > 0 || t('inventory.validation.unit') }}>
                {(field) => <Input {...field} maxLength={20} autoComplete="off" disabled={readOnly} />}
              </FormField>
            </Col>
            <Col xs={24} md={8}>
              <FormField control={control} name="quantityDecimals" id="material-decimals" label={t('inventory.materials.fields.quantityDecimals')} extra={t('inventory.materials.editor.decimalsHelp')}>
                {(field) => (
                  <Select<number>
                    id={field.id}
                    value={field.value}
                    onChange={field.onChange}
                    onBlur={field.onBlur}
                    status={field.status}
                    disabled={readOnly}
                    options={Array.from({ length: maxQuantityDecimals + 1 }, (_, value) => ({ value, label: t(`inventory.materials.decimals.${value as 0 | 1 | 2 | 3}`) }))}
                  />
                )}
              </FormField>
            </Col>
            <Col xs={24} md={8}>
              <FormField
                control={control}
                name="minimumQuantity"
                id="material-minimum"
                label={t('inventory.materials.fields.minimumQuantity')}
                rules={{ validate: (value) => value.trim().length === 0 || parseQuantity(value, decimals, true).ok || t('inventory.validation.minimumQuantity') }}
              >
                {(field) => <Input {...field} inputMode="decimal" autoComplete="off" disabled={readOnly} />}
              </FormField>
            </Col>
            <Col xs={24} md={8}>
              <FormField control={control} name="categoryId" id="material-category" label={t('inventory.materials.fields.category')}>
                {(field) => (
                  <Select<string> id={field.id} value={field.value} onChange={field.onChange} onBlur={field.onBlur} status={field.status} disabled={readOnly} loading={categories.isFetching} options={categoryOptions} />
                )}
              </FormField>
            </Col>
            <Col xs={24} md={8}>
              <FormField control={control} name="supplierId" id="material-supplier" label={t('inventory.materials.fields.supplier')}>
                {(field) => (
                  <SupplierPicker
                    id={field.id}
                    value={supplierOf(field.value)}
                    activeOnly
                    emptyLabel={t('inventory.materials.none')}
                    disabled={readOnly}
                    status={field.status}
                    onChange={(supplier) => {
                      setChosenSupplier(supplier);
                      field.onChange(supplier?.id ?? none);
                    }}
                  />
                )}
              </FormField>
            </Col>
            <Col xs={24} md={8}>
              <FormField control={control} name="tracksBatches" id="material-tracksBatches" label={t('inventory.materials.fields.tracksBatches')} extra={t('inventory.materials.editor.tracksBatchesHelp')}>
                {(field) => <Switch id={field.id} checked={field.value} onChange={field.onChange} disabled={readOnly} />}
              </FormField>
            </Col>
            {material !== undefined && (
              <Col xs={24} md={8}>
                <FormField control={control} name="isActive" id="material-isActive" label={t('inventory.materials.fields.isActive')}>
                  {(field) => <Switch id={field.id} checked={field.value} onChange={field.onChange} disabled={readOnly} />}
                </FormField>
              </Col>
            )}
          </Row>
        </Form>
        {canManage && (
          <Space wrap>
            <Button type="primary" htmlType="submit" loading={save.isPending}>
              {t('common.save')}
            </Button>
            {material === undefined ? (
              <Link to="/inventory/materials">
                <Button>{t('common.cancel')}</Button>
              </Link>
            ) : (
              <Popconfirm
                title={t('inventory.materials.editor.deleteConfirm', { code: material.code })}
                okText={t('common.delete')}
                cancelText={t('common.cancel')}
                okButtonProps={{ danger: true }}
                onConfirm={onDelete}
              >
                <Button danger loading={remove.isPending}>
                  {t('inventory.materials.editor.delete')}
                </Button>
              </Popconfirm>
            )}
          </Space>
        )}
      </form>
    </Card>
  );
}

interface CostForm {
  amount: string;
  currency: Currency;
}

function toCostForm(material: Material): CostForm {
  const currency: Currency = material.cost?.currency ?? 'ALL';
  return { amount: amountText(material.cost?.amount, currency), currency };
}

/**
 * The informational cost (Materials.ViewCost; changed with Materials.Manage too). Amount and currency are
 * both set or both removed; the amount follows the currency's scale. Never used for stock valuation.
 */
function MaterialCostCard({ material, onReload }: { material: Material; onReload: () => void }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const canChange = useCan()('Materials.Manage');
  const setCost = useSetMaterialCostMutation(material.id);
  const [formError, setFormError] = useState<unknown>(undefined);
  const { control, handleSubmit, reset, setError } = useForm<CostForm>({ defaultValues: toCostForm(material) });
  const currency = useWatch({ control, name: 'currency' });

  useEffect(() => {
    reset(toCostForm(material));
  }, [reset, material]);

  const send = (amount: number | null, costCurrency: Currency | null, done: 'inventory.cost.saved' | 'inventory.cost.removed') => {
    setFormError(undefined);
    setCost.mutate(
      { amount, currency: costCurrency, version: material.version },
      {
        onSuccess: () => void message.success(t(done)),
        onError: (error) => {
          if (!applyServerErrors(error, setError, { amount: t('inventory.validation.costAmount'), currency: t('inventory.validation.costCurrency') })) {
            setFormError(error);
          }
        },
      },
    );
  };

  const onSubmit = (values: CostForm) => {
    send(amountOf(values.amount, values.currency), values.currency, 'inventory.cost.saved');
  };

  const costAmount = material.cost?.amount ?? null;
  const costCurrency = material.cost?.currency ?? null;
  const hasCost = costAmount !== null && costCurrency !== null;

  return (
    <Card title={t('inventory.cost.title')}>
      <Typography.Paragraph type="secondary">{t('inventory.cost.help')}</Typography.Paragraph>
      <Typography.Paragraph data-testid="material-cost">
        {costAmount !== null && costCurrency !== null ? formatAmount(costAmount, costCurrency) : t('inventory.cost.none')}
      </Typography.Paragraph>
      {formError !== undefined && (
        <Alert
          style={{ marginBottom: 16 }}
          type="error"
          showIcon
          role="alert"
          title={describeInventoryError(formError, t)}
          action={
            errorCode(formError) === 'concurrency_conflict' ? (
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
      {canChange ? (
        <form noValidate onSubmit={(event) => void handleSubmit(onSubmit)(event)}>
          <Form layout="vertical" component={false}>
            <Row gutter={16}>
              <Col xs={24} md={8}>
                <FormField control={control} name="amount" id="material-cost-amount" label={t('inventory.cost.amount')} rules={{ validate: amountRule(currency, t, true) }}>
                  {(field) => <Input {...field} inputMode="decimal" autoComplete="off" suffix={currency} />}
                </FormField>
              </Col>
              <Col xs={24} md={8}>
                <FormField control={control} name="currency" id="material-cost-currency" label={t('inventory.cost.currency')}>
                  {(field) => (
                    <Select<Currency>
                      id={field.id}
                      value={field.value}
                      onChange={field.onChange}
                      onBlur={field.onBlur}
                      status={field.status}
                      options={currencies.map((value) => ({ value, label: value }))}
                    />
                  )}
                </FormField>
              </Col>
            </Row>
          </Form>
          <Space wrap>
            <Button type="primary" htmlType="submit" loading={setCost.isPending}>
              {t('inventory.cost.save')}
            </Button>
            {hasCost && (
              <Button disabled={setCost.isPending} onClick={() => send(null, null, 'inventory.cost.removed')}>
                {t('inventory.cost.remove')}
              </Button>
            )}
          </Space>
        </form>
      ) : (
        <Typography.Text type="secondary">{t('inventory.cost.readOnly')}</Typography.Text>
      )}
    </Card>
  );
}
