import { DeleteOutlined, UploadOutlined } from '@ant-design/icons';
import { Alert, App, Button, Card, Checkbox, Col, Divider, Flex, Form, Input, Row, Space, Typography, Upload } from 'antd';
import { useEffect, useMemo, useState } from 'react';
import { useForm } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../shared/api/apiError';
import { FormField } from '../../shared/forms/FormField';
import { applyServerErrors } from '../../shared/forms/serverErrors';
import { describeError } from '../../shared/ui/errorMessages';
import { ErrorState, LoadingState } from '../../shared/ui/States';
import {
  maxLogoBytes,
  useLogoQuery,
  useRemoveLogoMutation,
  useSettingsQuery,
  useUpdateSettingsMutation,
  useUploadLogoMutation,
  type LaboratorySettings,
  type UpdateSettingsRequest,
} from './settingsApi';

interface BankForm {
  bankName: string;
  iban: string;
  swift: string;
}

interface SettingsForm {
  name: string;
  address: string;
  phone: string;
  email: string;
  website: string;
  businessIdentifier: string;
  allBankAccount: BankForm;
  eurBankAccount: BankForm;
  printPatientReferenceOnQuotations: boolean;
  printPatientReferenceOnInvoices: boolean;
}

function toForm(settings: LaboratorySettings): SettingsForm {
  const bank = (account: LaboratorySettings['allBankAccount']): BankForm => ({
    bankName: account.bankName ?? '',
    iban: account.iban ?? '',
    swift: account.swift ?? '',
  });
  return {
    name: settings.name,
    address: settings.address ?? '',
    phone: settings.phone ?? '',
    email: settings.email ?? '',
    website: settings.website ?? '',
    businessIdentifier: settings.businessIdentifier ?? '',
    allBankAccount: bank(settings.allBankAccount),
    eurBankAccount: bank(settings.eurBankAccount),
    printPatientReferenceOnQuotations: settings.printPatientReferenceOnQuotations,
    printPatientReferenceOnInvoices: settings.printPatientReferenceOnInvoices,
  };
}

const optional = (value: string): string | null => (value.trim().length > 0 ? value.trim() : null);

function toRequest(values: SettingsForm, version: number): UpdateSettingsRequest {
  const bank = (account: BankForm) => ({ bankName: optional(account.bankName), iban: optional(account.iban), swift: optional(account.swift) });
  return {
    name: values.name.trim(),
    address: optional(values.address),
    phone: optional(values.phone),
    email: optional(values.email),
    website: optional(values.website),
    businessIdentifier: optional(values.businessIdentifier),
    allBankAccount: bank(values.allBankAccount),
    eurBankAccount: bank(values.eurBankAccount),
    printPatientReferenceOnQuotations: values.printPatientReferenceOnQuotations,
    printPatientReferenceOnInvoices: values.printPatientReferenceOnInvoices,
    version,
  };
}

/**
 * Laboratory settings (T09): identification and contacts, optional ALL/EUR bank accounts, the two
 * patient-reference print settings and the logo. The backend validates and is authoritative; a
 * concurrent change by someone else is reported with a reload option and never overwritten.
 */
export function SettingsPage() {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const settings = useSettingsQuery();
  const update = useUpdateSettingsMutation();
  const [formError, setFormError] = useState<unknown>(undefined);
  // The settings the form was loaded from (values and version). Background refetches don't replace
  // it, so the user's edits are kept and a concurrent change is detected by the version on save.
  const [loaded, setLoaded] = useState<LaboratorySettings | undefined>(undefined);
  if (loaded === undefined && settings.data !== undefined) {
    setLoaded(settings.data);
  }

  const values = useMemo(() => (loaded === undefined ? undefined : toForm(loaded)), [loaded]);
  const {
    control,
    handleSubmit,
    setError,
    formState: { isDirty },
  } = useForm<SettingsForm>(values === undefined ? {} : { values });

  const reload = () => {
    setFormError(undefined);
    void settings.refetch().then((result) => {
      if (result.data !== undefined) {
        setLoaded(result.data);
      }
    });
  };

  const onSubmit = (form: SettingsForm) => {
    if (loaded === undefined) {
      return;
    }

    setFormError(undefined);
    update.mutate(toRequest(form, loaded.version), {
      onSuccess: (saved) => {
        setLoaded(saved);
        void message.success(t('settings.saved'));
      },
      onError: (error) => {
        const marked = applyServerErrors(error, setError, {
          name: t('settings.validation.name'),
          address: t('settings.validation.tooLong'),
          phone: t('settings.validation.tooLong'),
          email: t('validation.email'),
          website: t('settings.validation.tooLong'),
          businessIdentifier: t('settings.validation.businessIdentifier'),
          'allBankAccount.bankName': t('settings.validation.tooLong'),
          'allBankAccount.iban': t('settings.validation.iban'),
          'allBankAccount.swift': t('settings.validation.swift'),
          'eurBankAccount.bankName': t('settings.validation.tooLong'),
          'eurBankAccount.iban': t('settings.validation.iban'),
          'eurBankAccount.swift': t('settings.validation.swift'),
        });
        if (!marked) {
          setFormError(error);
        }
      },
    });
  };

  if (settings.data === undefined) {
    return settings.isPending ? (
      <LoadingState />
    ) : (
      <Card>
        <ErrorState error={settings.error} onRetry={() => void settings.refetch()} />
      </Card>
    );
  }

  const conflict = formError instanceof ApiError && formError.code === 'concurrency_conflict';

  const bankFields = (prefix: 'allBankAccount' | 'eurBankAccount', title: string) => (
    <Col xs={24} lg={12}>
      <Typography.Title level={4}>{title}</Typography.Title>
      <FormField control={control} name={`${prefix}.bankName`} id={`${prefix}-bank`} label={t('settings.fields.bankName')}>
        {(field) => <Input {...field} maxLength={100} autoComplete="off" />}
      </FormField>
      <Row gutter={12}>
        <Col xs={24} sm={15}>
          <FormField
            control={control}
            name={`${prefix}.iban`}
            id={`${prefix}-iban`}
            label={t('settings.fields.iban')}
            rules={{
              validate: (value, values) =>
                value.trim().length > 0 ||
                (values[prefix].bankName.trim().length === 0 && values[prefix].swift.trim().length === 0) ||
                t('settings.validation.ibanRequired'),
            }}
          >
            {(field) => <Input {...field} maxLength={42} autoComplete="off" />}
          </FormField>
        </Col>
        <Col xs={24} sm={9}>
          <FormField control={control} name={`${prefix}.swift`} id={`${prefix}-swift`} label={t('settings.fields.swift')}>
            {(field) => <Input {...field} maxLength={11} autoComplete="off" />}
          </FormField>
        </Col>
      </Row>
    </Col>
  );

  return (
    <Space direction="vertical" size={16} style={{ width: '100%' }}>
      <Card>
        <Typography.Title level={2} style={{ marginTop: 0 }}>
          {t('settings.title')}
        </Typography.Title>
        {formError !== undefined && (
          <Alert
            style={{ marginBottom: 16 }}
            type="error"
            showIcon
            role="alert"
            title={describeError(formError, t)}
            action={
              conflict ? (
                <Button size="small" onClick={reload}>
                  {t('common.reload')}
                </Button>
              ) : undefined
            }
          />
        )}
        <form noValidate onSubmit={(event) => void handleSubmit(onSubmit)(event)}>
          <Form layout="vertical" component={false}>
            <Typography.Title level={3}>{t('settings.identity')}</Typography.Title>
            <Row gutter={16}>
              <Col xs={24} lg={12}>
                <FormField
                  control={control}
                  name="name"
                  id="settings-name"
                  label={t('settings.fields.name')}
                  rules={{ required: true, validate: (value) => value.trim().length > 0 || t('validation.required') }}
                >
                  {(field) => <Input {...field} maxLength={200} autoComplete="off" />}
                </FormField>
              </Col>
              <Col xs={24} lg={12}>
                <FormField control={control} name="businessIdentifier" id="settings-nipt" label={t('settings.fields.businessIdentifier')}>
                  {(field) => <Input {...field} maxLength={20} autoComplete="off" />}
                </FormField>
              </Col>
              <Col xs={24}>
                <FormField control={control} name="address" id="settings-address" label={t('settings.fields.address')}>
                  {(field) => <Input.TextArea {...field} maxLength={500} autoSize={{ minRows: 1, maxRows: 3 }} />}
                </FormField>
              </Col>
              <Col xs={24} md={8}>
                <FormField control={control} name="phone" id="settings-phone" label={t('settings.fields.phone')}>
                  {(field) => <Input {...field} maxLength={50} autoComplete="off" />}
                </FormField>
              </Col>
              <Col xs={24} md={8}>
                <FormField control={control} name="email" id="settings-email" label={t('settings.fields.email')}>
                  {(field) => <Input {...field} maxLength={256} type="email" autoComplete="off" />}
                </FormField>
              </Col>
              <Col xs={24} md={8}>
                <FormField control={control} name="website" id="settings-website" label={t('settings.fields.website')}>
                  {(field) => <Input {...field} maxLength={200} autoComplete="off" />}
                </FormField>
              </Col>
            </Row>

            <Divider />
            <Typography.Title level={3}>{t('settings.banking')}</Typography.Title>
            <Row gutter={24}>
              {bankFields('allBankAccount', t('settings.allAccount'))}
              {bankFields('eurBankAccount', t('settings.eurAccount'))}
            </Row>

            <Divider />
            <Typography.Title level={3}>{t('settings.printing')}</Typography.Title>
            <Typography.Paragraph type="secondary">{t('settings.printingHelp')}</Typography.Paragraph>
            <FormField control={control} name="printPatientReferenceOnQuotations" id="settings-print-quotations" label={null}>
              {({ value, onChange, id }) => (
                <Checkbox id={id} checked={value} onChange={(event) => onChange(event.target.checked)}>
                  {t('settings.fields.printOnQuotations')}
                </Checkbox>
              )}
            </FormField>
            <FormField control={control} name="printPatientReferenceOnInvoices" id="settings-print-invoices" label={null}>
              {({ value, onChange, id }) => (
                <Checkbox id={id} checked={value} onChange={(event) => onChange(event.target.checked)}>
                  {t('settings.fields.printOnInvoices')}
                </Checkbox>
              )}
            </FormField>

            <Button type="primary" htmlType="submit" loading={update.isPending}>
              {t('common.save')}
            </Button>
          </Form>
        </form>
      </Card>
      {/* A logo change also changes the row version. Without unsaved edits the form takes the new
          values; with edits it keeps its version, so saving can't overwrite anyone else's change. */}
      <LogoCard
        settings={settings.data}
        onSaved={(saved) => {
          if (!isDirty) {
            setLoaded(saved);
          }
        }}
      />
    </Space>
  );
}

/** Logo preview, upload (PNG/JPEG up to 1 MB, checked again by the API) and removal. */
function LogoCard({ settings, onSaved }: { settings: LaboratorySettings; onSaved: (saved: LaboratorySettings) => void }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const upload = useUploadLogoMutation();
  const remove = useRemoveLogoMutation();
  const logo = useLogoQuery(settings.logo?.sha256);
  const [error, setError] = useState<string | undefined>(undefined);
  const hasLogo = settings.logo !== null;
  const preview = useMemo(() => (logo.data === undefined || !hasLogo ? undefined : URL.createObjectURL(logo.data)), [logo.data, hasLogo]);
  useEffect(
    () => () => {
      if (preview !== undefined) {
        URL.revokeObjectURL(preview);
      }
    },
    [preview],
  );

  const onFile = (file: File) => {
    setError(undefined);
    if (file.type !== 'image/png' && file.type !== 'image/jpeg') {
      setError(t('settings.logo.invalid'));
      return;
    }

    if (file.size > maxLogoBytes) {
      setError(t('settings.logo.tooLarge'));
      return;
    }

    upload.mutate(file, {
      onSuccess: (saved) => {
        onSaved(saved);
        void message.success(t('settings.logo.uploaded'));
      },
      onError: (failure) =>
        setError(failure instanceof ApiError && failure.code === 'validation_failed' ? t('settings.logo.invalid') : describeError(failure, t)),
    });
  };

  return (
    <Card title={t('settings.logo.title')}>
      <Flex gap={24} align="center" wrap>
        <div
          style={{
            width: 160,
            height: 96,
            border: '1px dashed #d9d9d9',
            borderRadius: 8,
            display: 'flex',
            alignItems: 'center',
            justifyContent: 'center',
          }}
        >
          {preview === undefined ? (
            <Typography.Text type="secondary">{t('settings.logo.none')}</Typography.Text>
          ) : (
            <img src={preview} alt={t('settings.logo.alt')} style={{ maxWidth: 150, maxHeight: 86 }} />
          )}
        </div>
        <Space direction="vertical">
          <Typography.Text type="secondary">{t('settings.logo.help')}</Typography.Text>
          <Space wrap>
            <Upload
              accept="image/png,image/jpeg"
              showUploadList={false}
              maxCount={1}
              beforeUpload={(file) => {
                onFile(file);
                return false;
              }}
            >
              <Button icon={<UploadOutlined />} loading={upload.isPending}>
                {t(settings.logo === null ? 'settings.logo.upload' : 'settings.logo.replace')}
              </Button>
            </Upload>
            {settings.logo !== null && (
              <Button
                danger
                icon={<DeleteOutlined />}
                loading={remove.isPending}
                onClick={() =>
                  remove.mutate(undefined, {
                    onSuccess: (saved) => {
                      onSaved(saved);
                      void message.success(t('settings.logo.removed'));
                    },
                    onError: (failure) => setError(describeError(failure, t)),
                  })
                }
              >
                {t('settings.logo.remove')}
              </Button>
            )}
          </Space>
          {error !== undefined && <Alert type="error" showIcon role="alert" title={error} />}
        </Space>
      </Flex>
    </Card>
  );
}
