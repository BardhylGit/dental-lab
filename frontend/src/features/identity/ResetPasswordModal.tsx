import { Alert, App, Button, Form, Input, Modal, Typography } from 'antd';
import { useState } from 'react';
import { useForm } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { FormField } from '../../shared/forms/FormField';
import { applyServerErrors } from '../../shared/forms/serverErrors';
import { describeError } from '../../shared/ui/errorMessages';
import { useResetPasswordMutation, type UserSummary } from './identityApi';

interface ResetForm {
  newPassword: string;
  confirmPassword: string;
}

/**
 * An administrator sets a new password. The user must change it at the next sign-in, and the
 * user's open sessions end (T07).
 */
export function ResetPasswordModal({ user, onClose }: { user: UserSummary; onClose: () => void }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const resetPassword = useResetPasswordMutation();
  const [formError, setFormError] = useState<unknown>(undefined);
  const { control, handleSubmit, setError, getValues } = useForm<ResetForm>({ defaultValues: { newPassword: '', confirmPassword: '' } });

  const onSubmit = (values: ResetForm) => {
    setFormError(undefined);
    resetPassword.mutate(
      { id: user.id, newPassword: values.newPassword },
      {
        onSuccess: () => {
          void message.success(t('identity.users.passwordReset'));
          onClose();
        },
        onError: (error) => {
          if (!applyServerErrors(error, setError, { newPassword: t('validation.passwordPolicy') })) {
            setFormError(error);
          }
        },
      },
    );
  };

  return (
    <Modal
      open
      title={t('identity.users.resetTitle', { name: user.fullName })}
      onCancel={onClose}
      footer={[
        <Button key="cancel" onClick={onClose}>
          {t('common.cancel')}
        </Button>,
        <Button key="save" type="primary" htmlType="submit" form="reset-password-form" loading={resetPassword.isPending}>
          {t('identity.users.resetSubmit')}
        </Button>,
      ]}
    >
      <Typography.Paragraph type="secondary">{t('identity.users.resetDescription')}</Typography.Paragraph>
      {formError !== undefined && <Alert style={{ marginBottom: 16 }} type="error" showIcon role="alert" title={describeError(formError, t)} />}
      <form id="reset-password-form" noValidate onSubmit={(event) => void handleSubmit(onSubmit)(event)}>
        <Form layout="vertical" component={false}>
          <FormField
            control={control}
            name="newPassword"
            id="reset-newPassword"
            label={t('auth.changePassword.newPassword')}
            rules={{ required: t('validation.required'), minLength: { value: 6, message: t('validation.passwordPolicy') } }}
            extra={t('validation.passwordHint')}
          >
            {(field) => <Input.Password {...field} autoComplete="new-password" />}
          </FormField>
          <FormField
            control={control}
            name="confirmPassword"
            id="reset-confirmPassword"
            label={t('auth.changePassword.confirmPassword')}
            rules={{
              required: t('validation.required'),
              validate: (value) => value === getValues('newPassword') || t('validation.passwordMismatch'),
            }}
          >
            {(field) => <Input.Password {...field} autoComplete="new-password" />}
          </FormField>
        </Form>
      </form>
    </Modal>
  );
}
