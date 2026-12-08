import { Alert, App, Button, Card, Checkbox, Col, Form, Input, Row, Space, Typography } from 'antd';
import { useEffect, useMemo, useState } from 'react';
import { Controller, useForm } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { Link, useNavigate, useParams } from 'react-router';
import { ApiError } from '../../shared/api/apiError';
import { FormField } from '../../shared/forms/FormField';
import { applyServerErrors } from '../../shared/forms/serverErrors';
import { describeError } from '../../shared/ui/errorMessages';
import { ErrorState, LoadingState } from '../../shared/ui/States';
import { useAuth } from '../auth/AuthProvider';
import { isPermission, permissionCatalog, type Permission, type PermissionGroup, groupOf } from '../auth/permissions';
import { usePermissionCatalogQuery, useRoleQuery, useSaveRoleMutation, type CatalogPermission } from './identityApi';

interface RoleForm {
  name: string;
  description: string;
  permissions: string[];
}

/** The catalog grouped by functional module, in catalog order. Unknown codes are ignored. */
function groupCatalog(catalog: readonly CatalogPermission[]): [PermissionGroup, Permission[]][] {
  const groups = new Map<PermissionGroup, Permission[]>();
  const offered = new Set(catalog.map((entry) => entry.code));
  for (const permission of permissionCatalog) {
    if (offered.has(permission)) {
      const group = groupOf(permission);
      groups.set(group, [...(groups.get(group) ?? []), permission]);
    }
  }

  return [...groups.entries()];
}

/**
 * Creates or edits a role: name, description and its permissions, grouped by module with Albanian
 * labels (the identifiers themselves aren't shown). Saving replaces the whole permission set and
 * applies to the role's users on their next request.
 */
export function RoleEditorPage() {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const navigate = useNavigate();
  const { roleId } = useParams();
  const editing = roleId !== undefined;
  const catalog = usePermissionCatalogQuery();
  const role = useRoleQuery(roleId);
  const save = useSaveRoleMutation();
  const [formError, setFormError] = useState<unknown>(undefined);
  const { control, handleSubmit, reset, setError } = useForm<RoleForm>({ defaultValues: { name: '', description: '', permissions: [] } });
  const groups = useMemo(() => groupCatalog(catalog.data ?? []), [catalog.data]);
  // Mirrors the backend's permission-subset rule (the API stays authoritative): only permissions the
  // signed-in user holds can be granted, and a role holding more than that can't be edited.
  const { permissions: own } = useAuth();
  const beyondOwn = role.data?.permissions.some((permission) => !own.has(permission)) ?? false;

  useEffect(() => {
    if (role.data !== undefined) {
      reset({ name: role.data.name, description: role.data.description ?? '', permissions: [...role.data.permissions] });
    }
  }, [reset, role.data]);

  const onSubmit = (values: RoleForm) => {
    setFormError(undefined);
    save.mutate(
      {
        id: roleId,
        version: role.data?.version,
        request: {
          name: values.name.trim(),
          description: values.description.trim().length > 0 ? values.description.trim() : null,
          permissions: values.permissions.filter(isPermission),
        },
      },
      {
        onSuccess: () => {
          void message.success(t(editing ? 'identity.roles.updated' : 'identity.roles.created'));
          void navigate('/roles');
        },
        onError: (error) => {
          if (error instanceof ApiError && error.code === 'role_name_taken') {
            setError('name', { type: 'server', message: t('identity.roles.errors.nameTaken') });
            return;
          }

          const marked = applyServerErrors(error, setError, {
            name: t('validation.roleName'),
            description: t('validation.description'),
            permissions: t('validation.permissions'),
          });
          if (!marked) {
            setFormError(error);
          }
        },
      },
    );
  };

  const reload = () => {
    setFormError(undefined);
    void role.refetch();
  };

  const loadError = catalog.data === undefined ? catalog.error : editing && role.data === undefined ? role.error : null;
  if (loadError !== null) {
    return (
      <Card>
        <ErrorState
          error={loadError}
          onRetry={() => {
            void catalog.refetch();
            if (editing) {
              void role.refetch();
            }
          }}
        />
      </Card>
    );
  }

  if (catalog.data === undefined || (editing && role.data === undefined)) {
    return <LoadingState />;
  }

  const conflict = formError instanceof ApiError && formError.code === 'concurrency_conflict';

  return (
    <Card>
      <Typography.Title level={2} style={{ marginTop: 0 }}>
        {t(editing ? 'identity.roles.editTitle' : 'identity.roles.createTitle')}
      </Typography.Title>
      {beyondOwn && <Alert style={{ marginBottom: 16 }} type="info" showIcon title={t('identity.roles.beyondOwn')} />}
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
          <Row gutter={16}>
            <Col xs={24} md={10}>
              <FormField
                control={control}
                name="name"
                id="role-name"
                label={t('identity.roles.fields.name')}
                rules={{ validate: (value) => value.trim().length > 0 || t('validation.required') }}
              >
                {(field) => <Input {...field} maxLength={100} autoComplete="off" />}
              </FormField>
            </Col>
            <Col xs={24} md={14}>
              <FormField control={control} name="description" id="role-description" label={t('identity.roles.fields.description')}>
                {(field) => <Input {...field} maxLength={500} autoComplete="off" />}
              </FormField>
            </Col>
          </Row>
          <Typography.Title level={3}>{t('identity.roles.permissionsTitle')}</Typography.Title>
          <Typography.Paragraph type="secondary">{t('identity.roles.permissionsHelp')}</Typography.Paragraph>
          <Controller
            control={control}
            name="permissions"
            render={({ field, fieldState }) => (
              <Form.Item validateStatus={fieldState.error === undefined ? undefined : 'error'} help={fieldState.error?.message}>
                <Checkbox.Group value={field.value} onChange={(values) => field.onChange(values)} style={{ width: '100%' }}>
                  <Row gutter={[16, 16]} style={{ width: '100%' }}>
                    {groups.map(([group, permissions]) => (
                      <Col key={group} xs={24} md={12} xl={8}>
                        <fieldset style={{ border: '1px solid #f0f0f0', borderRadius: 8, padding: '8px 12px', margin: 0, height: '100%' }}>
                          <legend style={{ fontWeight: 600, fontSize: 14, width: 'auto', padding: '0 4px', margin: 0, border: 0 }}>
                            {t(`permissionGroups.${group}`)}
                          </legend>
                          <Space direction="vertical" size={4}>
                            {permissions.map((permission) => (
                              <Checkbox key={permission} value={permission} disabled={beyondOwn || !own.has(permission)}>
                                {t(`permissions.${permission}`)}
                              </Checkbox>
                            ))}
                          </Space>
                        </fieldset>
                      </Col>
                    ))}
                  </Row>
                </Checkbox.Group>
              </Form.Item>
            )}
          />
          <Space wrap>
            <Button type="primary" htmlType="submit" loading={save.isPending} disabled={beyondOwn}>
              {t('common.save')}
            </Button>
            <Link to="/roles">
              <Button>{t('common.cancel')}</Button>
            </Link>
          </Space>
        </Form>
      </form>
    </Card>
  );
}
