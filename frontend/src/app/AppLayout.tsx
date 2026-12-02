import { HomeOutlined, MenuFoldOutlined, MenuUnfoldOutlined } from '@ant-design/icons';
import { Button, Layout, Menu, Typography } from 'antd';
import type { ReactNode } from 'react';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, Outlet, useLocation } from 'react-router';

interface NavigationItem {
  readonly path: string;
  readonly label: ReactNode;
  readonly icon: ReactNode;
}

/**
 * The application shell: a collapsible side menu (hidden on small screens until opened), a header
 * and the routed page. The menu lists only implemented areas; modules add their entries when their
 * UI exists, and T08 filters them by permission.
 */
export function AppLayout() {
  const { t } = useTranslation();
  const location = useLocation();
  const [collapsed, setCollapsed] = useState(false);
  const [smallScreen, setSmallScreen] = useState(false);

  const navigation: readonly NavigationItem[] = [{ path: '/', label: t('nav.home'), icon: <HomeOutlined /> }];

  const selectedKey =
    navigation.find((item) => item.path !== '/' && location.pathname.startsWith(item.path))?.path ??
    (location.pathname === '/' ? '/' : '');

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
          <Typography.Text type="secondary">{t('app.tagline')}</Typography.Text>
        </Layout.Header>
        {/* Layout.Content renders the page's single <main> landmark. */}
        <Layout.Content style={{ margin: 16 }}>
          <Outlet />
        </Layout.Content>
      </Layout>
    </Layout>
  );
}
