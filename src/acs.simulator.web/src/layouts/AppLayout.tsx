import React, { useState } from 'react';
import { Layout, Menu, Typography, Flex, Button, Tooltip } from 'antd';
import { Link, useLocation } from 'react-router-dom';
import {
  DashboardOutlined,
  RobotOutlined,
  SettingOutlined,
  MenuFoldOutlined,
  MenuUnfoldOutlined,
  MoonOutlined,
  SunOutlined,
  SyncOutlined,
  GlobalOutlined,
  CheckOutlined,
  SafetyCertificateOutlined,
} from '@ant-design/icons';
import { useFleetStore } from '../store/fleetStore';
import { useLayoutStore } from '../store/layoutStore';
import { useSimulatorSignalR } from '../infrastructure/signalr/useSimulatorSignalR';
import { useTheme } from '../contexts/ThemeContext';
import { useLanguage } from '../contexts/LanguageContext';
import { APP_LANGS } from '../i18n/translations';
import { Dropdown } from 'antd';
import { SystemStatusStrip } from '../shared/ui/SystemStatusStrip';
import { ErrorBoundary } from '../shared/ui/ErrorBoundary';

const { Sider, Content, Header } = Layout;
const { Text } = Typography;

const MENU_KEYS = [
  { key: '/', icon: <DashboardOutlined />, labelKey: 'nav.dashboard', titleKey: 'nav.dashboard.title' },
  { key: '/fleet', icon: <RobotOutlined />, labelKey: 'nav.fleet', titleKey: 'nav.fleet.title' },
  { key: '/conformance', icon: <SafetyCertificateOutlined />, labelKey: 'nav.conformance', titleKey: 'nav.conformance.title' },
  { key: '/pump', icon: <SyncOutlined />, labelKey: 'nav.pump', titleKey: 'nav.pump.title' },
  { key: '/settings', icon: <SettingOutlined />, labelKey: 'nav.settings', titleKey: 'nav.settings.title' },
] as const;

interface Props { children: React.ReactNode; }

export const AppLayout: React.FC<Props> = ({ children }) => {
  const location = useLocation();
  const [collapsed, setCollapsed] = useState(() => localStorage.getItem('siderCollapsed') === '1');
  const toggleCollapsed = (value: boolean) => {
    setCollapsed(value);
    localStorage.setItem('siderCollapsed', value ? '1' : '0');
  };
  const setFleet = useFleetStore((s) => s.setFleet);
  const addEvent = useFleetStore((s) => s.addEvent);
  const headerLeft = useLayoutStore((s) => s.headerLeft);
  const headerRight = useLayoutStore((s) => s.headerRight);
  const { isDarkMode, toggleTheme } = useTheme();
  const { lang, setLang, t } = useLanguage();

  useSimulatorSignalR(['fleet'], {
    onFleetUpdated: (updatedAgvs) => setFleet(updatedAgvs),
    onFleetEvent: (event) => addEvent(event),
  });

  const selectedKey = location.pathname.startsWith('/fleet') ? '/fleet' : location.pathname;

  return (
    <Layout style={{ height: '100vh', overflow: 'hidden' }}>
      <Sider
        collapsible
        collapsed={collapsed}
        trigger={null}
        breakpoint="lg"
        onBreakpoint={(broken) => { if (broken) toggleCollapsed(true); }}
        width={220}
        collapsedWidth={64}
        className="app-sider"
        style={{
          background: 'var(--bg-container)',
          borderRight: '1px solid var(--border-color)',
          position: 'sticky',
          top: 0,
          height: '100vh',
        }}
      >
        <Flex align="center" gap={10} style={{ height: 56, padding: collapsed ? '0 16px' : '0 20px', borderBottom: '1px solid var(--border-subtle)' }}>
          <img src="/logo.png" alt="STI" style={{ width: 32, height: 32, objectFit: 'contain', flexShrink: 0 }} />
          {!collapsed && (
            <div style={{ lineHeight: 1.15, overflow: 'hidden' }}>
              <div style={{ fontWeight: 700, fontSize: 14, color: 'var(--text-main)', whiteSpace: 'nowrap' }}>ACS Simulator</div>
              <div style={{ fontSize: 10, color: 'var(--text-quaternary)', letterSpacing: '0.05em', whiteSpace: 'nowrap' }}>{t('shell.subtitle')}</div>
            </div>
          )}
        </Flex>

        <div style={{ flex: 1, overflowY: 'auto', paddingTop: 8 }}>
          <Menu
            selectedKeys={[selectedKey]}
            mode="inline"
            style={{ background: 'transparent', borderRight: 0, padding: '0 8px' }}
            items={MENU_KEYS.map((item) => ({
              key: item.key,
              icon: item.icon,
              title: t(item.titleKey),
              label: <Link to={item.key} aria-label={t(item.titleKey)}>{t(item.labelKey)}</Link>,
            }))}
          />
        </div>

        <div style={{ padding: '12px 8px', borderTop: '1px solid var(--border-subtle)', flexShrink: 0, textAlign: 'center' }}>
          <Text style={{ fontSize: 10, color: 'var(--text-quaternary)', letterSpacing: '0.05em' }}>
            {collapsed ? `v${__APP_VERSION__}` : `ACS Simulator v${__APP_VERSION__}`}
          </Text>
        </div>
      </Sider>

      <Layout style={{ background: 'var(--bg-layout)', height: '100vh', minHeight: 0 }}>
        <Header style={{
          background: 'var(--bg-container)',
          padding: '6px 16px',
          display: 'flex',
          alignItems: 'center',
          justifyContent: 'space-between',
          borderBottom: '1px solid var(--border-color)',
          position: 'sticky',
          top: 0,
          zIndex: 100,
          height: 'auto',
          minHeight: 56,
          flexWrap: 'wrap',
          gap: 8,
          lineHeight: 'normal',
          flexShrink: 0,
        }}>
          <Flex align="center" gap={12} style={{ flex: 1, minWidth: 0 }}>
            <Button
              type="text"
              aria-label={collapsed ? t('shell.expand') : t('shell.collapse')}
              icon={collapsed ? <MenuUnfoldOutlined /> : <MenuFoldOutlined />}
              onClick={() => toggleCollapsed(!collapsed)}
              style={{ color: 'var(--text-tertiary)' }}
            />
            {headerLeft}
          </Flex>
          <Flex align="center" gap={8} wrap="wrap" justify="flex-end" style={{ minWidth: 0 }}>
            {headerRight}
            <Dropdown
              trigger={['click']}
              menu={{
                selectable: true,
                selectedKeys: [lang],
                items: APP_LANGS.map((l) => ({
                  key: l.code,
                  label: l.label,
                  icon: l.code === lang ? <CheckOutlined /> : <span style={{ display: 'inline-block', width: 14 }} />,
                  onClick: () => setLang(l.code),
                })),
              }}
            >
              <Tooltip title={t('shell.language')}>
                <Button type="text" aria-label={t('shell.language')} icon={<GlobalOutlined />} style={{ color: 'var(--text-tertiary)' }}>
                  {APP_LANGS.find((l) => l.code === lang)?.short}
                </Button>
              </Tooltip>
            </Dropdown>
            <Tooltip title={isDarkMode ? t('shell.light') : t('shell.dark')}>
              <Button
                type="text"
                aria-label={isDarkMode ? t('shell.light') : t('shell.dark')}
                icon={isDarkMode ? <SunOutlined /> : <MoonOutlined />}
                onClick={toggleTheme}
                style={{ color: 'var(--text-tertiary)' }}
              />
            </Tooltip>
          </Flex>
        </Header>

        <SystemStatusStrip />
        <Content style={{ padding: '12px 16px 16px', overflow: 'auto', flex: 1, minHeight: 0, boxSizing: 'border-box' }}>
          <ErrorBoundary key={location.pathname}>{children}</ErrorBoundary>
        </Content>
      </Layout>
    </Layout>
  );
};
