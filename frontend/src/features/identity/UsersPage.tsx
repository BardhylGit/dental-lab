import { PlusOutlined } from '@ant-design/icons';
import { Button, Card, Flex, Input, Select, Space, Table, Tag, Typography } from 'antd';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { ErrorState } from '../../shared/ui/States';
import { ResetPasswordModal } from './ResetPasswordModal';
import { UserFormModal } from './UserFormModal';
import { useUsersQuery, type UserListParams, type UserSummary } from './identityApi';

type StatusFilter = 'all' | 'active' | 'inactive';

const defaultPageSize = 20;

/** Users (employees), with server-side search, status filter and paging. Requires Users.Manage. */
export function UsersPage() {
  const { t } = useTranslation();
  const [params, setParams] = useState<UserListParams>({ page: 1, pageSize: defaultPageSize, search: '', isActive: undefined });
  const [editing, setEditing] = useState<{ id: string | undefined } | undefined>(undefined);
  const [resetting, setResetting] = useState<UserSummary | undefined>(undefined);
  const users = useUsersQuery(params);

  const status: StatusFilter = params.isActive === undefined ? 'all' : params.isActive ? 'active' : 'inactive';

  return (
    <Card>
      <Flex justify="space-between" align="center" wrap gap={12} style={{ marginBottom: 16 }}>
        <Typography.Title level={2} style={{ margin: 0 }}>
          {t('identity.users.title')}
        </Typography.Title>
        <Button type="primary" icon={<PlusOutlined />} onClick={() => setEditing({ id: undefined })}>
          {t('identity.users.create')}
        </Button>
      </Flex>
      <Flex wrap gap={12} style={{ marginBottom: 16 }}>
        <Input.Search
          aria-label={t('identity.users.search')}
          placeholder={t('identity.users.search')}
          allowClear
          style={{ maxWidth: 320 }}
          onSearch={(search) => setParams((current) => ({ ...current, page: 1, search }))}
        />
        <Select<StatusFilter>
          aria-label={t('identity.users.statusFilter')}
          value={status}
          style={{ width: 180 }}
          onChange={(value) => setParams((current) => ({ ...current, page: 1, isActive: value === 'all' ? undefined : value === 'active' }))}
          options={[
            { value: 'all', label: t('identity.users.filter.all') },
            { value: 'active', label: t('identity.users.filter.active') },
            { value: 'inactive', label: t('identity.users.filter.inactive') },
          ]}
        />
      </Flex>
      {users.isError && users.data === undefined ? (
        <ErrorState error={users.error} onRetry={() => void users.refetch()} />
      ) : (
        <Table<UserSummary>
          rowKey="id"
          size="middle"
          loading={users.isFetching}
          dataSource={users.data?.items ?? []}
          locale={{ emptyText: t('identity.users.empty') }}
          scroll={{ x: true }}
          pagination={{
            current: params.page,
            pageSize: params.pageSize,
            total: users.data?.totalCount ?? 0,
            showSizeChanger: true,
            onChange: (page, pageSize) => setParams((current) => ({ ...current, page: pageSize === current.pageSize ? page : 1, pageSize })),
          }}
          columns={[
            { key: 'fullName', title: t('identity.users.fields.fullName'), dataIndex: 'fullName' },
            { key: 'userName', title: t('identity.users.fields.userName'), dataIndex: 'userName' },
            { key: 'role', title: t('identity.users.fields.role'), render: (_, user) => user.role.name },
            {
              key: 'status',
              title: t('identity.users.fields.status'),
              render: (_, user) => (
                <Space size={4} wrap>
                  <Tag color={user.isActive ? 'green' : 'default'}>{t(user.isActive ? 'identity.users.active' : 'identity.users.inactive')}</Tag>
                  {!user.canLogin && <Tag>{t('identity.users.noAppAccess')}</Tag>}
                  {user.canLogin && user.mustChangePassword && <Tag color="orange">{t('identity.users.mustChangePassword')}</Tag>}
                </Space>
              ),
            },
            {
              key: 'actions',
              title: t('common.actions'),
              render: (_, user) => (
                <Space size={0} wrap>
                  <Button type="link" onClick={() => setEditing({ id: user.id })} aria-label={t('identity.users.editFor', { name: user.fullName })}>
                    {t('common.edit')}
                  </Button>
                  {user.canLogin && (
                    <Button type="link" onClick={() => setResetting(user)} aria-label={t('identity.users.resetFor', { name: user.fullName })}>
                      {t('identity.users.reset')}
                    </Button>
                  )}
                </Space>
              ),
            },
          ]}
        />
      )}
      {editing !== undefined && <UserFormModal userId={editing.id} onClose={() => setEditing(undefined)} />}
      {resetting !== undefined && <ResetPasswordModal user={resetting} onClose={() => setResetting(undefined)} />}
    </Card>
  );
}
