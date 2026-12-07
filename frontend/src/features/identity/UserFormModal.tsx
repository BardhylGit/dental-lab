import { Alert, App, Button, Form, Input, Modal, Select, Switch } from 'antd';
import { useEffect, useState } from 'react';
import { useForm, useWatch } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../shared/api/apiError';
import { FormField } from '../../shared/forms/FormField';
import { applyServerErrors } from '../../shared/forms/serverErrors';
import { describeError } from '../../shared/ui/errorMessages';
import { ErrorState, LoadingState } from '../../shared/ui/States';
import { useCreateUserMutation, useRolesQuery, useUpdateUserMutation, useUserQuery, type UserDetails } from './identityApi';

interface UserForm {
  userName: string;
  fullName: string;
  email: string;
  roleId: string;
  isActive: boolean;
  canLogin: boolean;
  password: string;
}

const emptyForm: UserForm = { userName: '', fullName: '', email: '', roleId: '', isActive: true, canLogin: true, password: '' };

function toForm(user: UserDetails): UserForm {
  return {
    userName: user.userName,
    fullName: user.fullName,
    email: user.email ?? '',
    roleId: user.role.id,
    isActive: user.isActive,
    canLogin: user.canLogin,
    password: '',
  };
}

/**
 * Creates a user (employee) or edits one: name, email, the single role, active status and
 * application access. An employee without application access has no password and can't sign in,
 * but stays assignable to work (D003). Editing always starts from the latest version.
 */
export function UserFormModal({ userId, onClose }: { userId: string | undefined; onClose: () => void }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const editing = userId !== undefined;
  const user = useUserQuery(userId);
  const roles = useRolesQuery();
  const create = useCreateUserMutation();
  const update = useUpdateUserMutation();
  const [formError, setFormError] = useState<unknown>(undefined);
  const { control, handleSubmit, reset, setError } = useForm<UserForm>({ defaultValues: emptyForm });
  const canLogin = useWatch({ control, name: 'canLogin' });

  useEffect(() => {
    if (user.data !== undefined) {
      reset(toForm(user.data));
    }
  }, [reset, user.data]);

  const onSubmit = (values: UserForm) => {
    setFormError(undefined);
    const email = values.email.trim().length > 0 ? values.email.trim() : null;
    const onError = (error: Error) => {
      if (error instanceof ApiError && error.code === 'user_name_taken') {
        setError('userName', { type: 'server', message: t('identity.users.errors.userNameTaken') });
        return;
      }

      const marked = applyServerErrors(error, setError, {
        userName: t('validation.userName'),
        fullName: t('validation.fullName'),
        email: t('validation.email'),
        roleId: t('validation.role'),
        password: t('validation.passwordPolicy'),
      });
      if (!marked) {
        setFormError(error);
      }
    };
    const onSuccess = () => {
      void message.success(t(editing ? 'identity.users.updated' : 'identity.users.created'));
      onClose();
    };

    if (editing) {
      if (user.data === undefined) {
        return;
      }

      update.mutate(
        {
          id: userId,
          request: {
            fullName: values.fullName.trim(),
            email,
            roleId: values.roleId,
            isActive: values.isActive,
            canLogin: values.canLogin,
            version: user.data.version,
          },
        },
        { onSuccess, onError },
      );
    } else {
      create.mutate(
        {
          userName: values.userName.trim(),
          fullName: values.fullName.trim(),
          email,
          roleId: values.roleId,
          canLogin: values.canLogin,
          password: values.canLogin ? values.password : null,
        },
        { onSuccess, onError },
      );
    }
  };

  const reload = () => {
    setFormError(undefined);
    void user.refetch();
  };

  const conflict = formError instanceof ApiError && formError.code === 'concurrency_conflict';
  const saving = create.isPending || update.isPending;
  const loadFailed = editing && user.data === undefined && user.isError;

  return (
    <Modal
      open
      title={t(editing ? 'identity.users.editTitle' : 'identity.users.createTitle')}
      onCancel={onClose}
      footer={[
        <Button key="cancel" onClick={onClose}>
          {t('common.cancel')}
        </Button>,
        <Button key="save" type="primary" htmlType="submit" form="user-form" loading={saving} disabled={editing && user.data === undefined}>
          {t('common.save')}
        </Button>,
      ]}
    >
      {loadFailed ? (
        <ErrorState error={user.error} onRetry={reload} />
      ) : editing && user.data === undefined ? (
        <LoadingState />
      ) : (
        <form id="user-form" noValidate onSubmit={(event) => void handleSubmit(onSubmit)(event)}>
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
          <Form layout="vertical" component={false}>
            <FormField
              control={control}
              name="userName"
              id="user-userName"
              label={t('identity.users.fields.userName')}
              rules={editing ? {} : { validate: (value) => value.trim().length > 0 || t('validation.required') }}
              extra={editing ? t('identity.users.userNameFixed') : undefined}
            >
              {(field) => <Input {...field} disabled={editing} autoComplete="off" />}
            </FormField>
            <FormField
              control={control}
              name="fullName"
              id="user-fullName"
              label={t('identity.users.fields.fullName')}
              rules={{ validate: (value) => value.trim().length > 0 || t('validation.required') }}
            >
              {(field) => <Input {...field} autoComplete="off" />}
            </FormField>
            <FormField control={control} name="email" id="user-email" label={t('identity.users.fields.email')}>
              {(field) => <Input {...field} type="email" autoComplete="off" />}
            </FormField>
            <FormField control={control} name="roleId" id="user-roleId" label={t('identity.users.fields.role')} rules={{ required: t('validation.role') }}>
              {(field) => (
                <Select
                  id={field.id}
                  value={field.value === '' ? undefined : field.value}
                  onChange={field.onChange}
                  onBlur={field.onBlur}
                  status={field.status}
                  loading={roles.isPending}
                  placeholder={t('identity.users.selectRole')}
                  options={(roles.data ?? []).map((role) => ({ value: role.id, label: role.name }))}
                />
              )}
            </FormField>
            {editing && (
              <FormField control={control} name="isActive" id="user-isActive" label={t('identity.users.fields.isActive')} extra={t('identity.users.isActiveHelp')}>
                {(field) => <Switch id={field.id} checked={field.value} onChange={field.onChange} />}
              </FormField>
            )}
            <FormField
              control={control}
              name="canLogin"
              id="user-canLogin"
              label={t('identity.users.fields.canLogin')}
              extra={t(editing ? 'identity.users.canLoginEditHelp' : 'identity.users.canLoginHelp')}
            >
              {(field) => <Switch id={field.id} checked={field.value} onChange={field.onChange} />}
            </FormField>
            {!editing && canLogin && (
              <FormField
                control={control}
                name="password"
                id="user-password"
                label={t('identity.users.fields.initialPassword')}
                rules={{ required: t('validation.required'), minLength: { value: 6, message: t('validation.passwordPolicy') } }}
                extra={t('identity.users.initialPasswordHelp')}
              >
                {(field) => <Input.Password {...field} autoComplete="new-password" />}
              </FormField>
            )}
          </Form>
        </form>
      )}
    </Modal>
  );
}
