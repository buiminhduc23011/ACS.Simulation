import React, { useEffect, useState } from 'react';
import { Button, Divider, Flex, InputNumber, Popconfirm, Space, Switch, Tooltip, Typography } from 'antd';
import { DeleteOutlined, DisconnectOutlined, ThunderboltOutlined } from '@ant-design/icons';
import { SectionCard } from '../../../../shared/ui/SectionCard';
import { StatusBadge } from '../../../../shared/ui/StatusBadge';
import { useFleetApi } from '../../hooks/useFleetApi';
import { useLanguage } from '../../../../contexts/LanguageContext';
import type { ISimAgv } from '../../../../types/agv';
import type { AgvPanelProps } from './types';

const { Text } = Typography;

function formatAge(timestamp?: string | null, nowMs = Date.now()): string {
  if (!timestamp) return '—';
  const t = new Date(timestamp).getTime();
  if (!Number.isFinite(t)) return '—';
  const ageSec = Math.max(0, Math.round((nowMs - t) / 1000));
  if (ageSec < 60) return `${ageSec}s ago`;
  const ageMin = Math.floor(ageSec / 60);
  return `${ageMin}m ${ageSec % 60}s ago`;
}

function describeActivity(agv: ISimAgv): string {
  if (!agv.isConnected) return 'Offline from MQTT broker';
  if (agv.status === 'ERROR') return 'Error state — movement blocked';
  if (agv.currentActionType) return `${agv.currentActionType} (${agv.currentActionStatus ?? 'ACTIVE'})`;
  if (agv.status === 'DRIVING') return `Driving to ${agv.currentNodeId || 'next node'}`;
  if (agv.operatingMode?.toUpperCase() === 'MANUAL') return 'Manual control';
  if (agv.orderId) return `Order ${agv.orderId} at ${agv.currentNodeId || 'start'}`;
  return 'Idle — waiting for order';
}

/** Overview/Status panel: what the AGV is doing now + mode/hold/debug controls. */
export const AgvOverviewPanel: React.FC<AgvPanelProps> = ({ agv, id, loading, run }) => {
  const { t } = useLanguage();
  const { setOperatingMode, clearOrderState, setActionHold, setOrderEchoDelay, disconnect } = useFleetApi();
  const [echoDelaySec, setEchoDelaySec] = useState<number>(agv.orderEchoDelaySeconds && agv.orderEchoDelaySeconds > 0 ? agv.orderEchoDelaySeconds : 5);
  const [, setNowTick] = useState(0);
  useEffect(() => {
    const timer = setInterval(() => setNowTick((t) => t + 1), 1000);
    return () => clearInterval(timer);
  }, []);

  const isManual = (agv.operatingMode ?? 'AUTOMATIC').toUpperCase() === 'MANUAL';
  const planarSpeed = Math.hypot(agv.speedX ?? 0, agv.speedY ?? 0);
  const orders = agv.orderId ? `${agv.orderId} · u${agv.orderUpdateId ?? 0}` : 'None';
  const echoDelayActive = (agv.orderEchoDelaySeconds ?? 0) > 0;

  return (
    <SectionCard
      title={t('panel.overview')}
      style={{ marginBottom: 16 }}
      extra={<StatusBadge status={agv.status} />}
    >
      <Flex vertical gap={12}>
        <Flex align="center" gap={8} wrap>
          <StatusBadge
            variant={agv.status === 'ERROR' ? 'error' : agv.isConnected ? 'info' : 'warning'}
            text={agv.status === 'ERROR' ? 'Blocked' : agv.isConnected ? 'Activity' : 'Offline'}
            dot={false}
          />
          <Text strong style={{ fontSize: 13 }}>{describeActivity(agv)}</Text>
        </Flex>
        {agv.activeNotification && (
          <Flex align="center" gap={8}>
            <StatusBadge
              variant={agv.activeNotification.type === 'ERROR' ? 'error' : agv.activeNotification.type === 'WARNING' ? 'warning' : 'info'}
              text={`Screen ${agv.activeNotification.type}`}
              dot={false}
            />
            <Text style={{ fontSize: 12 }}>{agv.activeNotification.message}</Text>
          </Flex>
        )}

        <div className="metric-grid">
          <div className="metric-tile">
            <div className="stat-title">{t('panel.order')}</div>
            <Text className="metric-value metric-value-sm" ellipsis={{ tooltip: orders }}>{orders}</Text>
          </div>
          <div className="metric-tile">
            <div className="stat-title">{t('panel.node')}</div>
            <Text className="metric-value metric-value-sm">{agv.currentNodeId || agv.mapId || '—'}</Text>
          </div>
          <div className="metric-tile">
            <div className="stat-title">{t('panel.action')}</div>
            <Text className="metric-value metric-value-sm">
              {agv.currentActionType ? `${agv.currentActionType} · ${agv.currentActionStatus ?? '—'}` : 'None'}
            </Text>
          </div>
          <div className="metric-tile">
            <div className="stat-title">{t('panel.speed')}</div>
            <Text className="metric-value">{planarSpeed.toFixed(2)} <span className="metric-unit">m/s</span></Text>
          </div>
          <div className="metric-tile">
            <div className="stat-title">{t('control.battery')}</div>
            <Text className="metric-value">{Math.round(agv.batteryLevel ?? 0)}<span className="metric-unit">%{agv.isCharging ? ' ⚡' : ''}</span></Text>
          </div>
          <div className="metric-tile">
            <div className="stat-title">{t('panel.stateAge')}</div>
            <Text className="metric-value metric-value-sm">{formatAge(agv.stateUpdatedAtUtc)}</Text>
          </div>
        </div>

        <Divider style={{ margin: '2px 0' }} />

        <Flex align="center" justify="space-between" gap={8} wrap>
          <Flex align="center" gap={8}>
            <Text className="stat-title" style={{ width: 52 }}>{t('panel.mode')}</Text>
            <StatusBadge variant={isManual ? 'warning' : 'info'} text={agv.operatingMode ?? 'AUTOMATIC'} />
          </Flex>
          <Space size={6}>
            <Text type="secondary" style={{ fontSize: 11 }}>AUTO</Text>
            <Switch
              size="small"
              checked={isManual}
              loading={loading === 'mode'}
              onChange={(checked) => run('mode', () => setOperatingMode(id, checked ? 'MANUAL' : 'AUTOMATIC'), checked ? t('control.modeManual') : t('control.modeAuto'))}
            />
            <Text type="secondary" style={{ fontSize: 11 }}>MANUAL</Text>
          </Space>
        </Flex>

        <Flex align="center" justify="space-between" gap={8}>
          <div>
            <Text className="stat-title">{t('panel.actionHold')}</Text>
            <div><Text type="secondary" style={{ fontSize: 11 }}>{t('panel.actionHoldNote')}</Text></div>
          </div>
          <Switch
            size="small"
            checked={agv.holdActions === true}
            loading={loading === 'action-hold'}
            onChange={(checked) => run('action-hold', () => setActionHold(id, checked))}
          />
        </Flex>

        <Flex align="center" gap={8} wrap>
          <Text className="stat-title" style={{ width: 72, flexShrink: 0 }}>{t('panel.stall')}</Text>
          <Tooltip title={t('panel.stallTooltip')}>
            <InputNumber
              size="small"
              min={0}
              max={300}
              step={1}
              precision={0}
              style={{ width: 88 }}
              value={echoDelaySec}
              onChange={(v) => setEchoDelaySec(v ?? 0)}
            />
          </Tooltip>
          <Button
            size="small"
            loading={loading === 'echo-delay'}
            onClick={() => run('echo-delay', () => setOrderEchoDelay(id, echoDelaySec))}
          >
            {t('panel.simulateStall')}
          </Button>
          {echoDelayActive && (
            <>
              <StatusBadge variant="warning" text={`delay ${(agv.orderEchoDelaySeconds ?? 0).toFixed(0)}s`} dot={false} />
              <Button
                size="small"
                type="text"
                danger
                loading={loading === 'echo-delay-off'}
                onClick={() => run('echo-delay-off', () => setOrderEchoDelay(id, 0))}
              >
                {t('panel.disable')}
              </Button>
            </>
          )}
        </Flex>

        <Divider style={{ margin: '2px 0' }} />

        <Flex gap={8} wrap>
          <Popconfirm
            title={t('panel.clearOrder')}
            description={t('panel.clearOrderDesc')}
            okText={t('common.clear')}
            okButtonProps={{ danger: true }}
            onConfirm={() => run('clear-order', () => clearOrderState(id))}
          >
            <Button size="small" danger icon={<DeleteOutlined />} loading={loading === 'clear-order'} disabled={!agv.orderId}>
              {t('panel.clearOrderBtn')}
            </Button>
          </Popconfirm>
          <Popconfirm
            title={t('panel.forceDisconnect')}
            description={t('panel.disconnectDesc')}
            okText={t('panel.disconnectOk')}
            okButtonProps={{ danger: true }}
            onConfirm={() => run('disc', () => disconnect(id))}
          >
            <Button size="small" icon={<DisconnectOutlined />} loading={loading === 'disc'} disabled={!agv.isConnected}>
              {t('panel.disconnect30')}
            </Button>
          </Popconfirm>
          <Tooltip title={t('panel.chargingNote')}>
            <Button size="small" icon={<ThunderboltOutlined />} disabled>
              {agv.isCharging ? t('panel.chargingBtn') : t('panel.notCharging')}
            </Button>
          </Tooltip>
        </Flex>
      </Flex>
    </SectionCard>
  );
};
