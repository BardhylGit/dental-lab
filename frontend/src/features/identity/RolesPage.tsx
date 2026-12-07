import { PlusOutlined } from '@ant-design/icons';
import { Alert, App, Button, Card, Flex, Popconfirm, Space, Table, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { Link, useNavigate } from 'react-router';
import { describeError } from '../../shared/ui/errorMessages';
import { ErrorState } from '../../shared/ui/States';
import { useDeleteRoleMutation, useRolesQuery, type RoleSummary } from './identityApi';

/** Roles with their number of permissions and users. Requires Roles.Manage. */
export function RolesPage() {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const navigate = useNavigate();
  const roles = useRolesQuery();
  const deleteRole = useDeleteRoleMutation();

  const onDelete = (role: RoleSummary) => {
    deleteRole.mutate(role.id, { onSuccess: () => void message.success(t('identity.roles.deleted')) });
  };

  return (
    <Card>
      <Flex justify="space-between" align="center" wrap gap={12} style={{ marginBottom: 16 }}>
        <Typography.Title level={2} style={{ margin: 0 }}>
          {t('identity.roles.title')}
        </Typography.Title>
        <Link to="/roles/new">
          <Button type="primary" icon={<PlusOutlined />}>
            {t('identity.roles.create')}
          </Button>
        </Link>
      </Flex>
      {deleteRole.isError && (
        <Alert style={{ marginBottom: 16 }} type="error" showIcon role="alert" closable title={describeError(deleteRole.error, t)} />
      )}
      {roles.isError && roles.data === undefined ? (
        <ErrorState error={roles.error} onRetry={() => void roles.refetch()} />
      ) : (
        <Table<RoleSummary>
          rowKey="id"
          size="middle"
          loading={roles.isFetching}
          dataSource={roles.data ?? []}
          pagination={false}
          locale={{ emptyText: t('identity.roles.empty') }}
          scroll={{ x: true }}
          columns={[
            { key: 'name', title: t('identity.roles.fields.name'), dataIndex: 'name' },
            { key: 'description', title: t('identity.roles.fields.description'), render: (_, role) => role.description ?? '' },
            { key: 'permissionCount', title: t('identity.roles.permissionCount'), dataIndex: 'permissionCount' },
            { key: 'userCount', title: t('identity.roles.userCount'), dataIndex: 'userCount' },
            {
              key: 'actions',
              title: t('common.actions'),
              render: (_, role) => (
                <Space size={0} wrap>
                  <Button type="link" onClick={() => void navigate(`/roles/${role.id}`)} aria-label={t('identity.roles.editFor', { name: role.name })}>
                    {t('common.edit')}
                  </Button>
                  <Popconfirm
                    title={t('identity.roles.deleteConfirm', { name: role.name })}
                    okText={t('common.delete')}
                    cancelText={t('common.cancel')}
                    okButtonProps={{ danger: true }}
                    onConfirm={() => onDelete(role)}
                    disabled={role.userCount > 0}
                  >
                    <Button
                      type="link"
                      danger
                      disabled={role.userCount > 0}
                      title={role.userCount > 0 ? t('identity.roles.inUse') : undefined}
                      aria-label={t('identity.roles.deleteFor', { name: role.name })}
                    >
                      {t('common.delete')}
                    </Button>
                  </Popconfirm>
                </Space>
              ),
            },
          ]}
        />
      )}
    </Card>
  );
}
