import React, { useCallback, useEffect, useRef, useState } from 'react';
import { Button, Flex, Select, Slider, Space, Tag, Typography, message } from 'antd';
import { EnvironmentOutlined } from '@ant-design/icons';
import { SectionCard } from '../../../../shared/ui/SectionCard';
import { StatusBadge } from '../../../../shared/ui/StatusBadge';
import { VirtualJoystick } from '../VirtualJoystick';
import { useFleetApi } from '../../hooks/useFleetApi';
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
  const { setPosition, fetchMapNodes } = useFleetApi();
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

  return (
    <>
      <SectionCard title="Movement / Joystick" style={{ marginBottom: 16 }}>
        <Flex vertical align="center" gap={16}>
          <VirtualJoystick
            onMove={handleJoystickMove}
            onEnd={handleJoystickEnd}
            disabled={!agv.isConnected}
          />
          <Tag color={driveTagColor}>Manual Drive: {driveDirection}</Tag>
          <Text type="secondary" style={{ textAlign: 'center', fontSize: 12 }}>
            Push up to go forward, pull down to reverse, and move left or right to steer without auto-rotating the body.
          </Text>
          <div className="panel-full">
            <Text type="secondary" style={{ fontSize: 12 }}>Drive speed: {moveSpeed.toFixed(1)} m/s</Text>
            <Slider min={0.1} max={5} step={0.1} value={moveSpeed} onChange={setMoveSpeed} />
          </div>
          <div className="panel-full">
            <Text type="secondary" style={{ fontSize: 12 }}>
              Theta: {(agv.posTheta * 180 / Math.PI).toFixed(1)}° ({agv.posTheta?.toFixed(2)} rad)
            </Text>
            <Flex gap={8} style={{ marginTop: 8 }}>
              <Button
                style={{ flex: 1 }}
                disabled={!agv.isConnected}
                onClick={() => {
                  const newTheta = posRef.current.theta - Math.PI / 4;
                  posRef.current.theta = newTheta;
                  postPosition(newTheta);
                }}
              >
                Rotate Left -45°
              </Button>
              <Button
                style={{ flex: 1 }}
                disabled={!agv.isConnected}
                onClick={() => {
                  const newTheta = posRef.current.theta + Math.PI / 4;
                  posRef.current.theta = newTheta;
                  postPosition(newTheta);
                }}
              >
                Rotate Right +45°
              </Button>
            </Flex>
          </div>
        </Flex>
      </SectionCard>

      <SectionCard title={<Space><EnvironmentOutlined /> Set Position on Node</Space>} style={{ marginBottom: 16 }}>
        {mapNodesFailed ? (
          <Flex align="center" gap={8}>
            <StatusBadge variant="warning" text="No map" dot={false} />
            <Text type="secondary" style={{ fontSize: 12 }}>No map graph loaded in simulator.</Text>
          </Flex>
        ) : (
          <Space direction="vertical" className="panel-full">
            <Space.Compact style={{ width: '100%' }}>
              <Select
                showSearch
                placeholder="Map"
                style={{ width: '45%' }}
                value={teleportMapId}
                onChange={(v) => { setTeleportMapId(v); setTeleportNodeId(undefined); }}
                optionFilterProp="label"
                options={mapNodes.map((m) => ({ value: m.mapId, label: `${m.mapName} (${m.mapId})` }))}
              />
              <Select
                showSearch
                allowClear
                placeholder="Node / tag..."
                style={{ width: '55%' }}
                value={teleportNodeId}
                onChange={setTeleportNodeId}
                optionFilterProp="label"
                disabled={!teleportMapId}
                options={(mapNodes.find((m) => m.mapId === teleportMapId)?.nodes ?? []).map((n) => ({
                  value: n.nodeId,
                  label: n.rfidTag ? `${n.nodeId} · tag:${n.rfidTag}` : n.nodeId,
                }))}
                notFoundContent="No nodes on this map"
              />
              <Button type="primary" disabled={!teleportNodeId} loading={loading === 'teleport'} onClick={handleTeleport}>
                Set
              </Button>
            </Space.Compact>
            {selectedNode && (agv.navigationTechnologyId ?? 1) === 3 && !selectedNode.rfidTag ? (
              <Flex align="center" gap={8}>
                <StatusBadge variant="warning" text="Missing tag" dot={false} />
                <Text style={{ fontSize: 12 }}>
                  Node {selectedNode.nodeId} has no RFID tag — line AGV will raise missingRfidTag FATAL.
                </Text>
              </Flex>
            ) : (
              <Text type="secondary" style={{ fontSize: 12 }}>
                Teleports onto the node position — line-guided AGVs report the node RFID tag as lastNodeId.
              </Text>
            )}
          </Space>
        )}
      </SectionCard>
    </>
  );
};
