import React, { useCallback, useEffect, useRef, useState } from 'react';
import { Button, Flex, Popconfirm, Select, Slider, Space, Switch, Tag, Typography, message } from 'antd';
import { EnvironmentOutlined } from '@ant-design/icons';
import { SectionCard } from '../../../../shared/ui/SectionCard';
import { StatusBadge } from '../../../../shared/ui/StatusBadge';
import { VirtualJoystick } from '../VirtualJoystick';
import { useFleetApi } from '../../hooks/useFleetApi';
import { useLanguage } from '../../../../contexts/LanguageContext';
import apiClient from '../../../../infrastructure/api/apiClient';
import { ENDPOINTS } from '../../../../infrastructure/api/endpoints';
import type { ISimMapNode } from '../../../../types/agv';
import type { AgvPanelProps } from './types';

const { Text } = Typography;
const TURN_STEP_PER_TICK = Math.PI / 18;

function normalizeAngle(angle: number): number {
  let normalized = angle;
  while (normalized > Math.PI) normalized -= Math.PI * 2;
  while (normalized < -Math.PI) normalized += Math.PI * 2;
  return normalized;
}

/** Movement/Joystick panel: manual drive + teleport onto map node. */
export const AgvMovementPanel: React.FC<AgvPanelProps> = ({ agv, id, loading, run }) => {
  const { t } = useLanguage();
  const { setPosition, fetchMapNodes, setOperatingMode, clearErrors } = useFleetApi();
  const [moveSpeed, setMoveSpeed] = useState(1.0);
  const [driveDirection, setDriveDirection] = useState<'IDLE' | 'FORWARD' | 'REVERSE' | 'TURNING'>('IDLE');
  const [mapNodes, setMapNodes] = useState<{ mapId: string; mapName: string; nodes: ISimMapNode[] }[]>([]);
  const [mapNodesFailed, setMapNodesFailed] = useState(false);
  const [teleportMapId, setTeleportMapId] = useState<string | undefined>(undefined);
  const [teleportNodeId, setTeleportNodeId] = useState<string | undefined>(undefined);

  const posRef = useRef({ x: 0, y: 0, theta: 0, mapId: '' });
  useEffect(() => {
    posRef.current = { x: agv.posX, y: agv.posY, theta: agv.posTheta, mapId: agv.mapId ?? '' };
  }, [agv.posX, agv.posY, agv.posTheta, agv.mapId]);

  useEffect(() => {
    let cancelled = false;
    fetchMapNodes()
      .then((maps) => {
        if (cancelled) return;
        setMapNodes(maps ?? []);
        const preferred = maps?.find((m) => m.mapId === agv.mapId)?.mapId ?? maps?.[0]?.mapId;
        setTeleportMapId(preferred);
      })
      .catch(() => { if (!cancelled) setMapNodesFailed(true); });
    return () => { cancelled = true; };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [id, fetchMapNodes]);

  const postPosition = useCallback((theta: number) => {
    if (!id) return;
    apiClient.post(ENDPOINTS.control.position(id), {
      x: posRef.current.x, y: posRef.current.y, theta, mapId: '',
    }).catch(() => { /* best effort joystick update */ });
  }, [id]);

  const handleJoystickMove = useCallback((throttle: number, steering: number) => {
    if (!id) return;
    const cur = posRef.current;
    const newTheta = normalizeAngle(cur.theta + steering * TURN_STEP_PER_TICK);
    const distanceStep = throttle * moveSpeed * 0.05;
    const newX = cur.x + Math.cos(newTheta) * distanceStep;
    const newY = cur.y + Math.sin(newTheta) * distanceStep;
    posRef.current = { x: newX, y: newY, theta: newTheta, mapId: cur.mapId };
    setDriveDirection(
      throttle > 0.05 ? 'FORWARD' :
      throttle < -0.05 ? 'REVERSE' :
      Math.abs(steering) > 0.05 ? 'TURNING' : 'IDLE',
    );
    apiClient.post(ENDPOINTS.control.position(id), {
      x: newX, y: newY, theta: newTheta, mapId: cur.mapId,
    }).catch(() => { /* best effort joystick update */ });
  }, [id, moveSpeed]);

  const handleJoystickEnd = useCallback(() => setDriveDirection('IDLE'), []);

  const handleTeleport = useCallback(async () => {
    if (!teleportMapId || !teleportNodeId) return;
    const node = mapNodes.find((m) => m.mapId === teleportMapId)?.nodes.find((n) => n.nodeId === teleportNodeId);
    if (!node) return;
    await run('teleport', async () => {
      await setPosition(id, node.x, node.y, posRef.current.theta, teleportMapId);
      posRef.current = { ...posRef.current, x: node.x, y: node.y, mapId: teleportMapId };
      message.success(`${id} moved to node ${node.nodeId}`);
    });
  }, [id, teleportMapId, teleportNodeId, mapNodes, setPosition, run]);

  const driveTagColor =
    driveDirection === 'FORWARD' ? 'green' :
    driveDirection === 'REVERSE' ? 'orange' :
    driveDirection === 'TURNING' ? 'blue' : 'default';
  const selectedNode = mapNodes.find((m) => m.mapId === teleportMapId)?.nodes.find((n) => n.nodeId === teleportNodeId);

  const planarSpeed = Math.hypot(agv.speedX ?? 0, agv.speedY ?? 0);
  const isManual = (agv.operatingMode ?? 'AUTOMATIC').toUpperCase() === 'MANUAL';

  return (
    <Flex gap={16} wrap align="flex-start">
      <div style={{ flex: '1 1 400px', maxWidth: 560, minWidth: 320 }}>
      <SectionCard title={t('panel.movement')}>
        <Flex align="center" justify="space-between" gap={8} wrap style={{ marginBottom: 12 }}>
          <Flex align="center" gap={8}>
            <Text className="stat-title">{t('panel.mode')}</Text>
            <StatusBadge variant={isManual ? 'warning' : 'info'} text={agv.operatingMode ?? 'AUTOMATIC'} />
          </Flex>
          <Space size={6}>
            <Text type="secondary" style={{ fontSize: 11 }}>AUTO</Text>
            <Switch
              size="small"
              checked={isManual}
              loading={loading === 'mode'}
              aria-label={t('panel.mode')}
              onChange={(checked) => run('mode', () => setOperatingMode(id, checked ? 'MANUAL' : 'AUTOMATIC'), checked ? t('control.modeManual') : t('control.modeAuto'))}
            />
            <Text type="secondary" style={{ fontSize: 11 }}>MANUAL</Text>
          </Space>
        </Flex>

        {(agv.errorCount ?? 0) > 0 && (
          <Flex align="center" gap={8} wrap style={{ marginBottom: 12 }}>
            <StatusBadge variant="error" text={t('panel.activeSuffix', { count: agv.errorCount })} dot={false} />
            <Text type="secondary" style={{ fontSize: 12 }}>
              {agv.errors?.map((e) => e.errorType).join(', ')}
            </Text>
            <Popconfirm
              title={t('panel.clearAllErrors')}
              description={t('panel.clearErrorsDesc')}
              okText={t('panel.clearAll')}
              okButtonProps={{ danger: true }}
              onConfirm={() => run('clr', () => clearErrors(id), t('control.errorsCleared'))}
            >
              <Button size="small" danger loading={loading === 'clr'}>{t('panel.clearAll')}</Button>
            </Popconfirm>
          </Flex>
        )}

        <Flex vertical align="center" gap={16}>
          <VirtualJoystick
            onMove={handleJoystickMove}
            onEnd={handleJoystickEnd}
            disabled={!agv.isConnected || !isManual}
          />
          {!isManual && (
            <Text style={{ fontSize: 12, color: 'var(--warning-color)', textAlign: 'center' }}>
              {t('panel.manualHint')}
            </Text>
          )}
          <Tag color={driveTagColor}>{t('panel.manualDrive')}: {driveDirection}</Tag>
          <Text type="secondary" style={{ textAlign: 'center', fontSize: 12 }}>
            {t('panel.joystickNote')}
          </Text>
          <div className="panel-full">
            <Text type="secondary" style={{ fontSize: 12 }}>{t('panel.driveSpeed', { speed: moveSpeed.toFixed(1) })}</Text>
            <Slider min={0.1} max={5} step={0.1} value={moveSpeed} onChange={setMoveSpeed} />
          </div>
          <div className="panel-full">
            <Text type="secondary" style={{ fontSize: 12 }}>
              Theta: {(agv.posTheta * 180 / Math.PI).toFixed(1)}° ({agv.posTheta?.toFixed(2)} rad)
            </Text>
            <Flex gap={8} style={{ marginTop: 8 }}>
              <Button
                style={{ flex: 1 }}
                disabled={!agv.isConnected || !isManual}
                onClick={() => {
                  const newTheta = posRef.current.theta - Math.PI / 4;
                  posRef.current.theta = newTheta;
                  postPosition(newTheta);
                }}
              >
                {t('panel.rotateLeft')}
              </Button>
              <Button
                style={{ flex: 1 }}
                disabled={!agv.isConnected || !isManual}
                onClick={() => {
                  const newTheta = posRef.current.theta + Math.PI / 4;
                  posRef.current.theta = newTheta;
                  postPosition(newTheta);
                }}
              >
                {t('panel.rotateRight')}
              </Button>
            </Flex>
          </div>
        </Flex>
      </SectionCard>
      </div>

      <Flex vertical gap={16} style={{ flex: '1 1 420px', minWidth: 340 }}>
      <SectionCard title={t('panel.currentPosition')}>
        <div className="metric-grid">
          <div className="metric-tile">
            <div className="stat-title">{t('panel.posX')}</div>
            <Text className="metric-value numeric">{agv.posX?.toFixed(2)}</Text>
          </div>
          <div className="metric-tile">
            <div className="stat-title">{t('panel.posY')}</div>
            <Text className="metric-value numeric">{agv.posY?.toFixed(2)}</Text>
          </div>
          <div className="metric-tile">
            <div className="stat-title">{t('panel.thetaLabel')}</div>
            <Text className="metric-value numeric">
              {(agv.posTheta * 180 / Math.PI).toFixed(1)}<span className="metric-unit">°</span>
            </Text>
          </div>
          <div className="metric-tile">
            <div className="stat-title">{t('panel.node')}</div>
            <Text className="metric-value metric-value-sm" ellipsis={{ tooltip: agv.currentNodeId || undefined }}>
              {agv.currentNodeId || agv.mapId || '-'}
            </Text>
          </div>
          <div className="metric-tile">
            <div className="stat-title">{t('fleet.map')}</div>
            <Text className="metric-value metric-value-sm" ellipsis={{ tooltip: agv.mapId || undefined }}>
              {agv.mapId || '-'}
            </Text>
          </div>
          <div className="metric-tile">
            <div className="stat-title">{t('panel.speed')}</div>
            <Text className="metric-value numeric">
              {planarSpeed.toFixed(2)} <span className="metric-unit">m/s</span>
            </Text>
          </div>
        </div>
      </SectionCard>

      <SectionCard title={<Space><EnvironmentOutlined /> {t('panel.setPosition')}</Space>}>
        {mapNodesFailed ? (
          <Flex align="center" gap={8}>
            <StatusBadge variant="warning" text={t('panel.noMap')} dot={false} />
            <Text type="secondary" style={{ fontSize: 12 }}>{t('panel.noMapGraph')}</Text>
          </Flex>
        ) : (
          <Space direction="vertical" className="panel-full">
            <Space.Compact style={{ width: '100%' }}>
              <Select
                showSearch
                placeholder={t('fleet.map')}
                style={{ width: '45%' }}
                value={teleportMapId}
                onChange={(v) => { setTeleportMapId(v); setTeleportNodeId(undefined); }}
                optionFilterProp="label"
                options={mapNodes.map((m) => ({ value: m.mapId, label: `${m.mapName} (${m.mapId})` }))}
              />
              <Select
                showSearch
                allowClear
                placeholder={t('panel.nodePlaceholder')}
                style={{ width: '55%' }}
                value={teleportNodeId}
                onChange={setTeleportNodeId}
                optionFilterProp="label"
                disabled={!teleportMapId}
                options={(mapNodes.find((m) => m.mapId === teleportMapId)?.nodes ?? []).map((n) => ({
                  value: n.nodeId,
                  label: n.rfidTag ? `${n.nodeId} · tag:${n.rfidTag}` : n.nodeId,
                }))}
                notFoundContent={t('panel.noNodes')}
              />
              <Button type="primary" disabled={!teleportNodeId} loading={loading === 'teleport'} onClick={handleTeleport}>
                {t('panel.set')}
              </Button>
            </Space.Compact>
            {selectedNode && (agv.navigationTechnologyId ?? 1) === 3 && !selectedNode.rfidTag ? (
              <Flex align="center" gap={8}>
                <StatusBadge variant="warning" text={t('panel.missingTag')} dot={false} />
                <Text style={{ fontSize: 12 }}>
                  {t('panel.missingTagNote', { node: selectedNode.nodeId })}
                </Text>
              </Flex>
            ) : (
              <Text type="secondary" style={{ fontSize: 12 }}>
                {t('panel.teleportNote')}
              </Text>
            )}
          </Space>
        )}
      </SectionCard>
      </Flex>
    </Flex>
  );
};
