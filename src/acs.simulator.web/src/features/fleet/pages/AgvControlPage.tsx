import React, { useCallback, useEffect, useState } from 'react';
import { useParams, useNavigate, useSearchParams } from 'react-router-dom';
import { Badge, Button, Col, Flex, Row, Tabs, Typography, message } from 'antd';
import { ArrowLeftOutlined, PlayCircleOutlined, StopOutlined } from '@ant-design/icons';
import { useShallow } from 'zustand/react/shallow';
import { useFleetStore } from '../../../store/fleetStore';
import { useLayoutStore } from '../../../store/layoutStore';
import { useLanguage } from '../../../contexts/LanguageContext';
import { useFleetApi } from '../hooks/useFleetApi';
import { AgvMqttTracePanel } from '../components/AgvMqttTracePanel';
import { AgvOverviewPanel } from '../components/control/AgvOverviewPanel';
import { AgvMovementPanel } from '../components/control/AgvMovementPanel';
import { AgvLoadPanel } from '../components/control/AgvLoadPanel';
import { AgvConfigPanel } from '../components/control/AgvConfigPanel';
import { AgvErrorsPanel } from '../components/control/AgvErrorsPanel';
import { StatusBadge } from '../../../shared/ui/StatusBadge';
import { getApiErrorMessage } from '../../../infrastructure/api/errors';

const { Text } = Typography;

const HeaderStat: React.FC<{ label: string; value: React.ReactNode; color?: string }> = ({ label, value, color }) => (
  <div className="header-stat">
    <div className="header-stat-label">{label}</div>
    <div className="header-stat-value" style={{ color: color ?? 'var(--text-main)' }}>{value}</div>
  </div>
);

export const AgvControlPage: React.FC = () => {
  const { id } = useParams<{ id: string }>();
  const navigate = useNavigate();
  const [searchParams, setSearchParams] = useSearchParams();
  const agv = useFleetStore(useShallow((s) => (id ? s.agvs[id] : undefined)));
  const { fetchFleet, startAgv, stopAgv, fetchInboundMessages, fetchOutboundState } = useFleetApi();

  const [loading, setLoading] = useState<string | null>(null);

  const run = useCallback(async (key: string, fn: () => Promise<void>, successMsg?: string) => {
    setLoading(key);
    try {
      await fn();
      if (successMsg) message.success(successMsg);
    } catch (err) {
      message.error(getApiErrorMessage(err, 'Request failed'));
    } finally {
      setLoading(null);
    }
  }, []);

  useEffect(() => { fetchFleet(); }, [fetchFleet]);

  const isManual = agv ? (agv.operatingMode ?? 'AUTOMATIC').toUpperCase() === 'MANUAL' : false;

  const { t } = useLanguage();
  const setHeaderLeft = useLayoutStore((s) => s.setHeaderLeft);
  const setHeaderRight = useLayoutStore((s) => s.setHeaderRight);
  useEffect(() => {
    if (!agv || !id) { setHeaderLeft(null); setHeaderRight(null); return; }
    const batColor = (agv.batteryLevel ?? 0) > 50 ? 'var(--success-color)' : (agv.batteryLevel ?? 0) > 20 ? 'var(--warning-color)' : 'var(--error-color)';
    const notif = agv.activeNotification;
    const notifColor = notif?.type === 'ERROR' ? 'var(--error-color)' : notif?.type === 'WARNING' ? 'var(--warning-color)' : 'var(--info-color)';
    setHeaderLeft(
      <Flex align="center" gap={10} wrap="wrap" className="header-left-compact">
        <Button type="text" size="small" icon={<ArrowLeftOutlined />} onClick={() => navigate('/fleet')} aria-label={t('control.backToFleet')} />
        <Text strong style={{ fontSize: 14, whiteSpace: 'nowrap' }}>{agv.serialNumber}</Text>
        <Text type="secondary" className="header-subtitle">
          {agv.manufacturer || 'N/A'} · {agv.ipAddress} · map {agv.mapId || '—'} · pos {agv.posX?.toFixed(1)}, {agv.posY?.toFixed(1)}
        </Text>
        <StatusBadge variant={agv.isConnected ? 'success' : 'error'} text={agv.isConnected ? t('control.online') : t('control.offline')} />
        <StatusBadge status={agv.status} />
        <StatusBadge variant={isManual ? 'warning' : 'neutral'} text={agv.operatingMode ?? 'AUTOMATIC'} dot={false} />
        {agv.holdActions && <StatusBadge variant="warning" text="HOLD" dot={false} />}
        {notif && (
          <Text ellipsis className="header-notification" style={{ color: notifColor }} title={`SCREEN ${notif.type}: ${notif.message}`}>
            ⚠ {notif.message}
          </Text>
        )}
      </Flex>,
    );
    setHeaderRight(
      <Flex align="center" gap={14}>
        <HeaderStat label={t('control.battery')} value={`${Math.round(agv.batteryLevel ?? 0)}%${agv.isCharging ? ' ⚡' : ''}`} color={batColor} />
        <HeaderStat label={t('control.speed')} value={`${Math.hypot(agv.speedX ?? 0, agv.speedY ?? 0).toFixed(2)} m/s`} />
        <HeaderStat label={t('control.load')} value={agv.loadCount ?? 0} />
        <HeaderStat label={t('control.errors')} value={agv.errorCount ?? 0} color={agv.errorCount > 0 ? 'var(--error-color)' : undefined} />
        <Button
          size="small"
          type="primary"
          icon={<PlayCircleOutlined />}
          disabled={agv.isRunning}
          loading={loading === 'start'}
          onClick={() => run('start', () => startAgv(id))}
        >
          {t('common.start')}
        </Button>
        <Button
          size="small"
          danger
          icon={<StopOutlined />}
          disabled={!agv.isRunning}
          loading={loading === 'stop'}
          onClick={() => run('stop', () => stopAgv(id))}
        >
          {t('common.stop')}
        </Button>
      </Flex>,
    );
    return () => { setHeaderLeft(null); setHeaderRight(null); };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [agv, id, loading, isManual, navigate, setHeaderLeft, setHeaderRight, t]);

  if (!id) return <Text type="danger">{t('control.noId')}</Text>;
  if (!agv) {
    return (
      <Flex vertical align="flex-start" gap={12}>
        <Button icon={<ArrowLeftOutlined />} onClick={() => navigate('/fleet')}>{t('control.backToFleet')}</Button>
        <Flex align="center" gap={8}>
          <StatusBadge variant="warning" text={t('control.notFound')} dot={false} />
          <Text type="secondary">{t('control.notFoundMsg', { id })}</Text>
        </Flex>
      </Flex>
    );
  }

  const panelProps = { agv, id, loading, run };

  // Gộp gọn còn 3 tab: Tổng quan & Lỗi (kèm MQTT Monitor bên dưới) ·
  //Di chuyển · Tải & Cấu hình. Tab nằm trên URL để deep-link được;
  // destroyInactiveTabPane: panel không xem tới thì không mount.
  const tabParam = searchParams.get('tab');
  const validTabs = ['overview', 'movement', 'loadconfig'] as const;
  // Link cũ ?tab=load|config → loadconfig; ?tab=errors|mqtt → overview (đã gộp vào đó)
  const normalizedTab =
    tabParam === 'load' || tabParam === 'config' ? 'loadconfig' :
    tabParam === 'errors' || tabParam === 'mqtt' ? 'overview' : tabParam;
  const activeTab = (validTabs as readonly string[]).includes(normalizedTab ?? '')
    ? (normalizedTab as string)
    : 'overview';
  const setActiveTab = (key: string) => {
    const next = new URLSearchParams(searchParams);
    if (key === 'overview') next.delete('tab');
    else next.set('tab', key);
    setSearchParams(next, { replace: true });
  };

  return (
    <Tabs
      activeKey={activeTab}
      onChange={setActiveTab}
      destroyInactiveTabPane
      items={[
        {
          key: 'overview',
          label: (
            <span>
              {t('control.tabOverviewErrors')}{' '}
              {(agv.errorCount ?? 0) > 0 && (
                <Badge count={agv.errorCount} size="small" color="var(--error-color)" />
              )}
            </span>
          ),
          children: (
            <>
              <Row gutter={[16, 16]}>
                <Col xs={24} xl={15}>
                  <AgvOverviewPanel {...panelProps} />
                </Col>
                <Col xs={24} xl={9}>
                  <AgvErrorsPanel {...panelProps} />
                </Col>
              </Row>
              <AgvMqttTracePanel
                id={id}
                manufacturer={agv.manufacturer}
                serialNumber={agv.serialNumber}
                fetchInboundMessages={fetchInboundMessages}
                fetchOutboundState={fetchOutboundState}
              />
            </>
          ),
        },
        {
          key: 'movement',
          label: t('panel.movement'),
          children: <AgvMovementPanel {...panelProps} />,
        },
        {
          key: 'loadconfig',
          label: t('control.tabLoadConfig'),
          children: (
            <Row gutter={[16, 16]}>
              <Col xs={24} xl={12}>
                <AgvLoadPanel {...panelProps} />
              </Col>
              <Col xs={24} xl={12}>
                <AgvConfigPanel {...panelProps} />
              </Col>
            </Row>
          ),
        },
      ]}
    />
  );
};
