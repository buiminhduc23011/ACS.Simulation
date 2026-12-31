import React, { useCallback, useEffect, useState } from 'react';
import { useParams, useNavigate } from 'react-router-dom';
import { Button, Col, Flex, Row, Typography, message } from 'antd';
import { ArrowLeftOutlined, PlayCircleOutlined, StopOutlined } from '@ant-design/icons';
import { useShallow } from 'zustand/react/shallow';
import { useFleetStore } from '../../../store/fleetStore';
import { useLayoutStore } from '../../../store/layoutStore';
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
  const agv = useFleetStore(useShallow((s) => (id ? s.agvs[id] : undefined)));
  const { fetchFleet, startAgv, stopAgv, fetchInboundMessages, fetchOutboundState } = useFleetApi();

  const [loading, setLoading] = useState<string | null>(null);

  const run = useCallback(async (key: string, fn: () => Promise<void>) => {
    setLoading(key);
    try {
      await fn();
    } catch (err) {
      message.error(getApiErrorMessage(err, 'Request failed'));
    } finally {
      setLoading(null);
    }
  }, []);

  useEffect(() => { fetchFleet(); }, [fetchFleet]);

  const isManual = agv ? (agv.operatingMode ?? 'AUTOMATIC').toUpperCase() === 'MANUAL' : false;

  const setHeaderLeft = useLayoutStore((s) => s.setHeaderLeft);
  const setHeaderRight = useLayoutStore((s) => s.setHeaderRight);
  useEffect(() => {
    if (!agv || !id) { setHeaderLeft(null); setHeaderRight(null); return; }
    const batColor = (agv.batteryLevel ?? 0) > 50 ? 'var(--success-color)' : (agv.batteryLevel ?? 0) > 20 ? 'var(--warning-color)' : 'var(--error-color)';
    const notif = agv.activeNotification;
    const notifColor = notif?.type === 'ERROR' ? 'var(--error-color)' : notif?.type === 'WARNING' ? 'var(--warning-color)' : 'var(--info-color)';
    setHeaderLeft(
      <Flex align="center" gap={10} wrap="wrap" className="header-left-compact">
        <Button type="text" size="small" icon={<ArrowLeftOutlined />} onClick={() => navigate('/fleet')} aria-label="Back to Fleet" />
        <Text strong style={{ fontSize: 14, whiteSpace: 'nowrap' }}>{agv.serialNumber}</Text>
        <Text type="secondary" className="header-subtitle">
          {agv.manufacturer || 'N/A'} · {agv.ipAddress} · map {agv.mapId || '—'} · pos {agv.posX?.toFixed(1)}, {agv.posY?.toFixed(1)}
        </Text>
        <StatusBadge variant={agv.isConnected ? 'success' : 'error'} text={agv.isConnected ? 'ONLINE' : 'OFFLINE'} />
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
        <HeaderStat label="Battery" value={`${Math.round(agv.batteryLevel ?? 0)}%${agv.isCharging ? ' ⚡' : ''}`} color={batColor} />
        <HeaderStat label="Speed" value={`${Math.hypot(agv.speedX ?? 0, agv.speedY ?? 0).toFixed(2)} m/s`} />
        <HeaderStat label="Load" value={agv.loadCount ?? 0} />
        <HeaderStat label="Errors" value={agv.errorCount ?? 0} color={agv.errorCount > 0 ? 'var(--error-color)' : undefined} />
        <Button
          size="small"
          type="primary"
          icon={<PlayCircleOutlined />}
          disabled={agv.isRunning}
          loading={loading === 'start'}
          onClick={() => run('start', () => startAgv(id))}
        >
          Start
        </Button>
        <Button
          size="small"
          danger
          icon={<StopOutlined />}
          disabled={!agv.isRunning}
          loading={loading === 'stop'}
          onClick={() => run('stop', () => stopAgv(id))}
        >
          Stop
        </Button>
      </Flex>,
    );
    return () => { setHeaderLeft(null); setHeaderRight(null); };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [agv, id, loading, isManual, navigate, setHeaderLeft, setHeaderRight]);

  if (!id) return <Text type="danger">No AGV ID specified</Text>;
  if (!agv) {
    return (
      <Flex vertical align="flex-start" gap={12}>
        <Button icon={<ArrowLeftOutlined />} onClick={() => navigate('/fleet')}>Back to Fleet</Button>
        <Flex align="center" gap={8}>
          <StatusBadge variant="warning" text="Not found" dot={false} />
          <Text type="secondary">AGV &quot;{id}&quot; not found. It may not have been created yet.</Text>
        </Flex>
      </Flex>
    );
  }

  const panelProps = { agv, id, loading, run };

  return (
    <Row gutter={[16, 16]}>
      <Col xs={24} xl={8}>
        <AgvOverviewPanel {...panelProps} />
        <AgvLoadPanel {...panelProps} />
      </Col>
      <Col xs={24} xl={8}>
        <AgvMovementPanel {...panelProps} />
        <AgvConfigPanel {...panelProps} />
      </Col>
      <Col xs={24} xl={8}>
        <AgvErrorsPanel {...panelProps} />
        <AgvMqttTracePanel
          id={id}
          manufacturer={agv.manufacturer}
          serialNumber={agv.serialNumber}
          fetchInboundMessages={fetchInboundMessages}
          fetchOutboundState={fetchOutboundState}
        />
      </Col>
    </Row>
  );
};
