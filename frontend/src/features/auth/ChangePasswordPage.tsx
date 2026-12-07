import { Alert, Button, Card, Flex, Form, Input, Space, Typography } from 'antd';
import { useState } from 'react';
import { useForm } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { useNavigate } from 'react-router';
import { applyServerErrors } from '../../shared/forms/serverErrors';
import { FormField } from '../../shared/forms/FormField';
import { describeError } from '../../shared/ui/errorMessages';
import { useChangePasswordMutation, useLogoutMutation } from './authApi';
import { useAuth } from './AuthProvider';

interface ChangePasswordForm {
  currentPassword: string;
  newPassword: string;
  confirmPassword: string;
}

/**
 * Changing the own password. Mandatory after the bootstrap or an administrator's reset: until it's
 * done every other page redirects here (and the API answers 403 `password_change_required`).
 */
export function ChangePasswordPage() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const { user, signedOut } = useAuth();
  const change = useChangePasswordMutation();
  const logout = useLogoutMutation();
  const mandatory = user?.mustChangePassword === true;
  const { control, handleSubmit, setError, getValues, reset } = useForm<ChangePasswordForm>({
    defaultValues: { currentPassword: '', newPassword: '', confirmPassword: '' },
  });

  const [formError, setFormError] = useState<unknown>(undefined);

  const onSubmit = (values: ChangePasswordForm) => {
    setFormError(undefined);
    change.mutate(
      { currentPassword: values.currentPassword, newPassword: values.newPassword },
      {
        onSuccess: () => {
          reset();
          void navigate('/', { replace: true });
        },
        onError: (error) => {
          const marked = applyServerErrors(error, setError, {
            currentPassword: t('auth.changePassword.currentPasswordInvalid'),
            newPassword: t('validation.passwordPolicy'),
          });
          if (!marked) {
            setFormError(error);
          }
        },
      },
    );
  };

  const onLogout = () => {
    logout.mutate(undefined, {
      onSuccess: () => {
        void navigate('/login', { replace: true });
        signedOut('loggedOut');
      },
    });
  };

  return (
    <Flex justify="center" align="center" style={{ minHeight: '100vh', padding: 16 }}>
      <Card style={{ width: '100%', maxWidth: 440 }}>
        <main>
          <Typography.Title level={2} style={{ marginTop: 0 }}>
            {t('auth.changePassword.title')}
          </Typography.Title>
          {mandatory && <Alert style={{ marginBottom: 16 }} type="warning" showIcon title={t('auth.changePassword.mandatory')} />}
          {formError !== undefined && <Alert style={{ marginBottom: 16 }} type="error" showIcon role="alert" title={describeError(formError, t)} />}
          {logout.isError && <Alert style={{ marginBottom: 16 }} type="error" showIcon role="alert" title={describeError(logout.error, t)} />}
          <form noValidate onSubmit={(event) => void handleSubmit(onSubmit)(event)}>
            <Form layout="vertical" component={false}>
              <FormField
                control={control}
                name="currentPassword"
                id="change-currentPassword"
                label={t('auth.changePassword.currentPassword')}
                rules={{ required: t('validation.required') }}
              >
                {(field) => <Input.Password {...field} autoComplete="current-password" />}
              </FormField>
              <FormField
                control={control}
                name="newPassword"
                id="change-newPassword"
                label={t('auth.changePassword.newPassword')}
                rules={{ required: t('validation.required'), minLength: { value: 6, message: t('validation.passwordPolicy') } }}
                extra={t('validation.passwordHint')}
              >
                {(field) => <Input.Password {...field} autoComplete="new-password" />}
              </FormField>
              <FormField
                control={control}
                name="confirmPassword"
                id="change-confirmPassword"
                label={t('auth.changePassword.confirmPassword')}
                rules={{
                  required: t('validation.required'),
                  validate: (value) => value === getValues('newPassword') || t('validation.passwordMismatch'),
                }}
              >
                {(field) => <Input.Password {...field} autoComplete="new-password" />}
              </FormField>
              <Space wrap>
                <Button type="primary" htmlType="submit" loading={change.isPending}>
                  {t('auth.changePassword.submit')}
                </Button>
                {mandatory ? (
                  <Button onClick={onLogout} loading={logout.isPending}>
                    {t('auth.logout')}
                  </Button>
                ) : (
                  <Button onClick={() => void navigate(-1)}>{t('common.cancel')}</Button>
                )}
              </Space>
            </Form>
          </form>
        </main>
      </Card>
    </Flex>
  );
}
