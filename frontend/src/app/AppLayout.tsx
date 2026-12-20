import {
  AppstoreOutlined,
  AuditOutlined,
  ContactsOutlined,
  FileDoneOutlined,
  FileTextOutlined,
  HomeOutlined,
  InboxOutlined,
  LogoutOutlined,
  MenuFoldOutlined,
  MenuUnfoldOutlined,
  ProfileOutlined,
  SafetyOutlined,
  SettingOutlined,
  TeamOutlined,
  WalletOutlined,
} from '@ant-design/icons';
import { App, Button, Flex, Layout, Menu, Typography } from 'antd';
import type { ReactNode } from 'react';
import { lazy, Suspense, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, Outlet, useLocation, useNavigate } from 'react-router';
import { useLogoutMutation } from '../features/auth/authApi';
import { useAuth, useCan } from '../features/auth/AuthProvider';
import type { Permission } from '../features/auth/permissions';

// The administrators' backup/maintenance alert (T34): its own chunk, loaded only for Settings.Manage.
const OperationsStatusAlert = lazy(() => import('../features/settings/OperationsStatusAlert').then((m) => ({ default: m.OperationsStatusAlert })));
import { describeError } from '../shared/ui/errorMessages';

interface NavigationItem {
  readonly path: string;
  readonly label: ReactNode;
  readonly icon: ReactNode;
  /** Shown only with one of these permissions (the route checks the same ones). */
  readonly anyOf?: readonly Permission[];
}

/**
 * The application shell: a collapsible side menu (hidden on small screens until opened), a header
 * with the signed-in user, and the routed page. The menu lists only implemented areas, filtered by
 * the user's permissions from `me`.
 */
export function AppLayout() {
  const { t } = useTranslation();
  const location = useLocation();
  const navigate = useNavigate();
  const { message } = App.useApp();
  const { user, signedOut } = useAuth();
  const can = useCan();
  const logout = useLogoutMutation();
  const [collapsed, setCollapsed] = useState(false);
  const [smallScreen, setSmallScreen] = useState(false);

  const allItems: readonly NavigationItem[] = [
    { path: '/', label: t('nav.home'), icon: <HomeOutlined /> },
    { path: '/orders', label: t('nav.orders'), icon: <ProfileOutlined />, anyOf: ['Orders.View'] },
    { path: '/quotations', label: t('nav.quotations'), icon: <FileTextOutlined />, anyOf: ['Quotations.View'] },
    { path: '/invoices', label: t('nav.invoices'), icon: <FileDoneOutlined />, anyOf: ['Invoices.View'] },
    { path: '/payments', label: t('nav.payments'), icon: <WalletOutlined />, anyOf: ['Payments.View'] },
    { path: '/customers', label: t('nav.customers'), icon: <ContactsOutlined />, anyOf: ['Customers.View'] },
    { path: '/products', label: t('nav.catalog'), icon: <AppstoreOutlined />, anyOf: ['Products.View'] },
    // Either inventory permission opens the module; each section checks its own (InventoryShared).
    { path: '/inventory', label: t('nav.inventory'), icon: <InboxOutlined />, anyOf: ['Inventory.View', 'Materials.View'] },
    { path: '/users', label: t('nav.users'), icon: <TeamOutlined />, anyOf: ['Users.Manage'] },
    { path: '/roles', label: t('nav.roles'), icon: <SafetyOutlined />, anyOf: ['Roles.Manage'] },
    { path: '/settings', label: t('nav.settings'), icon: <SettingOutlined />, anyOf: ['Settings.Manage'] },
    { path: '/audit', label: t('nav.audit'), icon: <AuditOutlined />, anyOf: ['Audit.View'] },
  ];
  const navigation = allItems.filter((item) => item.anyOf === undefined || can(item.anyOf));

  const selectedKey =
    navigation.find((item) => item.path !== '/' && location.pathname.startsWith(item.path))?.path ??
    (location.pathname === '/' ? '/' : '');

  const onLogout = () => {
    logout.mutate(undefined, {
      onSuccess: () => {
        void navigate('/login', { replace: true });
        signedOut('loggedOut');
      },
      // The session is still valid on the server when logout didn't arrive: stay signed in.
      onError: (error) => void message.error(describeError(error, t)),
    });
  };

  return (
    <Layout style={{ minHeight: '100vh' }}>
      <Layout.Sider
        breakpoint="lg"
        collapsedWidth={smallScreen ? 0 : 64}
        collapsed={collapsed}
        trigger={null}
        width={220}
        onBreakpoint={(broken) => {
          setSmallScreen(broken);
          setCollapsed(broken);
        }}
      >
        <div style={{ padding: '16px', whiteSpace: 'nowrap', overflow: 'hidden' }}>
          <Typography.Text strong style={{ fontSize: 18 }}>
            {collapsed ? 'DL' : t('app.name')}
          </Typography.Text>
        </div>
        <nav aria-label={t('nav.label')}>
          <Menu
            mode="inline"
            selectedKeys={selectedKey === '' ? [] : [selectedKey]}
            items={navigation.map((item) => ({
              key: item.path,
              icon: item.icon,
              label: <Link to={item.path}>{item.label}</Link>,
            }))}
            onClick={() => {
              if (smallScreen) {
                setCollapsed(true);
              }
            }}
          />
        </nav>
      </Layout.Sider>
      <Layout>
        <Layout.Header style={{ display: 'flex', alignItems: 'center', gap: 12 }}>
          <Button
            type="text"
            aria-label={t('nav.toggle')}
            aria-expanded={!collapsed}
            icon={collapsed ? <MenuUnfoldOutlined /> : <MenuFoldOutlined />}
            onClick={() => setCollapsed((value) => !value)}
          />
          <Typography.Text type="secondary" style={{ flex: 1 }} ellipsis>
            {t('app.tagline')}
          </Typography.Text>
          <Flex align="center" gap={4} wrap={false}>
            <Typography.Text strong ellipsis style={{ maxWidth: 200 }}>
              {user?.fullName}
            </Typography.Text>
            <Link to="/change-password">
              <Button type="link">{t('auth.changePassword.link')}</Button>
            </Link>
            <Button type="text" icon={<LogoutOutlined />} loading={logout.isPending} onClick={onLogout}>
              {t('auth.logout')}
            </Button>
          </Flex>
        </Layout.Header>
        {/* Layout.Content renders the page's single <main> landmark. */}
        <Layout.Content style={{ margin: 16 }}>
          {can(['Settings.Manage']) && (
            <Suspense fallback={null}>
              <OperationsStatusAlert />
            </Suspense>
          )}
          <Outlet />
        </Layout.Content>
      </Layout>
    </Layout>
  );
}
