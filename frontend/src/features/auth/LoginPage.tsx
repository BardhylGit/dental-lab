import { Alert, Button, Card, Flex, Form, Input, Typography } from 'antd';
import { useForm } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { useLocation, useNavigate } from 'react-router';
import { useApiClient } from '../../shared/api/ApiClientProvider';
import { ApiError } from '../../shared/api/apiError';
import { FormField } from '../../shared/forms/FormField';
import { describeError } from '../../shared/ui/errorMessages';
import { useLoginMutation } from './authApi';
import { useAuth } from './AuthProvider';
import { safeReturnPath, type LoginLocationState } from './guards';

interface LoginForm {
  userName: string;
  password: string;
}

/**
 * Sign-in with user name and password. Every failure (wrong password, unknown, inactive,
 * login-disabled or locked-out user) gets the same message, as the API returns the same error.
 * The password lives only in the form state and is cleared after a failed attempt.
 */
export function LoginPage() {
  const { t } = useTranslation();
  const api = useApiClient();
  const navigate = useNavigate();
  const location = useLocation();
  const { notice, signedIn } = useAuth();
  const login = useLoginMutation();
  const { control, handleSubmit, resetField } = useForm<LoginForm>({ defaultValues: { userName: '', password: '' } });

  const onSubmit = (values: LoginForm) => {
    // Start from an anonymous antiforgery token: a token from an earlier session is no longer valid.
    api.resetAntiforgeryToken();
    login.mutate(
      { userName: values.userName.trim(), password: values.password },
      {
        onSuccess: (user) => {
          signedIn(user);
          void navigate(user.mustChangePassword ? '/change-password' : safeReturnPath((location.state as LoginLocationState | null)?.from), {
            replace: true,
          });
        },
        onError: () => resetField('password'),
      },
    );
  };

  const failure = login.error;
  const failureMessage =
    failure instanceof ApiError && failure.code === 'invalid_credentials' ? t('auth.login.invalidCredentials') : describeError(failure, t);

  return (
    <Flex justify="center" align="center" style={{ minHeight: '100vh', padding: 16 }}>
      <Card style={{ width: '100%', maxWidth: 400 }}>
        <main>
          <Typography.Title level={2} style={{ marginTop: 0 }}>
            {t('app.name')}
          </Typography.Title>
          <Typography.Paragraph type="secondary">{t('auth.login.description')}</Typography.Paragraph>
          {notice !== undefined && login.error === null && (
            <Alert style={{ marginBottom: 16 }} type="info" showIcon title={t(`auth.notice.${notice}`)} />
          )}
          {login.isError && <Alert style={{ marginBottom: 16 }} type="error" showIcon role="alert" title={failureMessage} />}
          <form noValidate onSubmit={(event) => void handleSubmit(onSubmit)(event)}>
            <Form layout="vertical" component={false}>
              <FormField
                control={control}
                name="userName"
                id="login-userName"
                label={t('auth.login.userName')}
                rules={{ validate: (value) => value.trim().length > 0 || t('auth.login.userNameRequired') }}
              >
                {(field) => <Input {...field} autoComplete="username" autoFocus />}
              </FormField>
              <FormField
                control={control}
                name="password"
                id="login-password"
                label={t('auth.login.password')}
                rules={{ required: t('auth.login.passwordRequired') }}
              >
                {(field) => <Input.Password {...field} autoComplete="current-password" />}
              </FormField>
              <Button type="primary" htmlType="submit" block loading={login.isPending}>
                {t('auth.login.submit')}
              </Button>
            </Form>
          </form>
        </main>
      </Card>
    </Flex>
  );
}
