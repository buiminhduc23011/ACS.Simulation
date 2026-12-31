import React, { useEffect, useState } from 'react';
import { Button, Divider, Flex, InputNumber, Popconfirm, Space, Switch, Tooltip, Typography } from 'antd';
import { DeleteOutlined, DisconnectOutlined, ThunderboltOutlined } from '@ant-design/icons';
import { SectionCard } from '../../../../shared/ui/SectionCard';
import { StatusBadge } from '../../../../shared/ui/StatusBadge';
import { useFleetApi } from '../../hooks/useFleetApi';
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
      title="Overview / Status"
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
            <div className="stat-title">Order</div>
            <Text className="metric-value metric-value-sm" ellipsis={{ tooltip: orders }}>{orders}</Text>
          </div>
          <div className="metric-tile">
            <div className="stat-title">Node</div>
            <Text className="metric-value metric-value-sm">{agv.currentNodeId || agv.mapId || '—'}</Text>
          </div>
          <div className="metric-tile">
            <div className="stat-title">Action</div>
            <Text className="metric-value metric-value-sm">
              {agv.currentActionType ? `${agv.currentActionType} · ${agv.currentActionStatus ?? '—'}` : 'None'}
            </Text>
          </div>
          <div className="metric-tile">
            <div className="stat-title">Speed</div>
            <Text className="metric-value">{planarSpeed.toFixed(2)} <span className="metric-unit">m/s</span></Text>
          </div>
          <div className="metric-tile">
            <div className="stat-title">Battery</div>
            <Text className="metric-value">{Math.round(agv.batteryLevel ?? 0)}<span className="metric-unit">%{agv.isCharging ? ' ⚡' : ''}</span></Text>
          </div>
          <div className="metric-tile">
            <div className="stat-title">State age</div>
            <Text className="metric-value metric-value-sm">{formatAge(agv.stateUpdatedAtUtc)}</Text>
          </div>
        </div>

        <Divider style={{ margin: '2px 0' }} />

        <Flex align="center" justify="space-between" gap={8} wrap>
          <Flex align="center" gap={8}>
            <Text className="stat-title" style={{ width: 52 }}>Mode</Text>
            <StatusBadge variant={isManual ? 'warning' : 'info'} text={agv.operatingMode ?? 'AUTOMATIC'} />
          </Flex>
          <Space size={6}>
            <Text type="secondary" style={{ fontSize: 11 }}>AUTO</Text>
            <Switch
              size="small"
              checked={isManual}
              loading={loading === 'mode'}
              onChange={(checked) => run('mode', () => setOperatingMode(id, checked ? 'MANUAL' : 'AUTOMATIC'))}
            />
            <Text type="secondary" style={{ fontSize: 11 }}>MANUAL</Text>
          </Space>
        </Flex>

        <Flex align="center" justify="space-between" gap={8}>
          <div>
            <Text className="stat-title">Action hold</Text>
            <div><Text type="secondary" style={{ fontSize: 11 }}>Keep PICK / DROP / WAIT at WAITING</Text></div>
          </div>
          <Switch
            size="small"
            checked={agv.holdActions === true}
            loading={loading === 'action-hold'}
            onChange={(checked) => run('action-hold', () => setActionHold(id, checked))}
          />
        </Flex>

        <Flex align="center" gap={8} wrap>
          <Text className="stat-title" style={{ width: 52 }}>Stall (s)</Text>
          <Tooltip title="Simulate network stall: accept order but echo state after N seconds">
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
            Simulate stall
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
                Disable
              </Button>
            </>
          )}
        </Flex>

        <Divider style={{ margin: '2px 0' }} />

        <Flex gap={8} wrap>
          <Popconfirm
            title="Clear order state?"
            description="Removes orderId / orderUpdateId from the published state."
            okText="Clear"
            okButtonProps={{ danger: true }}
            onConfirm={() => run('clear-order', () => clearOrderState(id))}
          >
            <Button size="small" danger icon={<DeleteOutlined />} loading={loading === 'clear-order'} disabled={!agv.orderId}>
              Clear order
            </Button>
          </Popconfirm>
          <Popconfirm
            title="Force disconnect for 30s?"
            description="Simulates a temporary MQTT outage, then auto-reconnects."
            okText="Disconnect"
            okButtonProps={{ danger: true }}
            onConfirm={() => run('disc', () => disconnect(id))}
          >
            <Button size="small" icon={<DisconnectOutlined />} loading={loading === 'disc'} disabled={!agv.isConnected}>
              Disconnect 30s
            </Button>
          </Popconfirm>
          <Tooltip title="Battery charging is driven by the startCharging instant action / battery config.">
            <Button size="small" icon={<ThunderboltOutlined />} disabled>
              {agv.isCharging ? 'Charging' : 'Not charging'}
            </Button>
          </Tooltip>
        </Flex>
      </Flex>
    </SectionCard>
  );
};
