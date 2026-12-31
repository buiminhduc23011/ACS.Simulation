import React, { useCallback, useEffect, useMemo, useState } from 'react';
import { Button, Empty, Flex, Select, Spin, Typography, message } from 'antd';
import { EnvironmentOutlined, ReloadOutlined } from '@ant-design/icons';
import { useShallow } from 'zustand/react/shallow';
import { useFleetStore } from '../../../store/fleetStore';
import { useLayoutStore } from '../../../store/layoutStore';
import { SectionCard } from '../../../shared/ui/SectionCard';
import { StatusBadge } from '../../../shared/ui/StatusBadge';
import { getApiErrorMessage } from '../../../infrastructure/api/errors';
import { mapsApi } from '../api/mapsApi';
import type { ISimAgv, ISimMapGraph, ISimMapInfo } from '../../../types/agv';

const { Text } = Typography;

function agvBlocked(agv: ISimAgv): boolean {
  return agv.status === 'ERROR' || agv.status === 'OFFLINE' || !agv.isConnected || agv.paused === true;
}

/** Live Map Monitor MVP: map nodes/edges + AGV pose/current route read-only. */
export const LiveMapPage: React.FC = () => {
  const agvs = useFleetStore(useShallow((s) => Object.values(s.agvs).sort((a, b) => a.id.localeCompare(b.id))));
  const setHeaderLeft = useLayoutStore((s) => s.setHeaderLeft);
  const [maps, setMaps] = useState<ISimMapInfo[]>([]);
  const [mapId, setMapId] = useState<string | undefined>();
  const [graph, setGraph] = useState<ISimMapGraph | null>(null);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    setHeaderLeft(
      <Flex align="center" gap={10}>
        <Text strong style={{ fontSize: 15 }}>Live Map</Text>
        <StatusBadge variant="neutral" text="Read-only MVP" dot={false} />
      </Flex>,
    );
    return () => setHeaderLeft(null);
  }, [setHeaderLeft]);

  const loadMaps = useCallback(async () => {
    try {
      const list = await mapsApi.fetchMaps();
      setMaps(list);
      setMapId((prev) => prev && list.some((m) => m.mapId === prev) ? prev : list[0]?.mapId);
    } catch (err) {
      const msg = getApiErrorMessage(err, 'Cannot load maps');
      setError(msg);
      message.error(msg);
    }
  }, []);

  useEffect(() => { void loadMaps(); }, [loadMaps]);

  const loadGraph = useCallback(async (id: string) => {
    setLoading(true);
    setError(null);
    try {
      setGraph(await mapsApi.fetchGraph(id));
    } catch (err) {
      const msg = getApiErrorMessage(err, 'Cannot load map graph');
      setError(msg);
      setGraph(null);
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    if (mapId) void loadGraph(mapId);
    else setGraph(null);
  }, [mapId, loadGraph]);

  const bounds = useMemo(() => {
    if (!graph || graph.nodes.length === 0) return null;
    const xs = graph.nodes.map((n) => n.x);
    const ys = graph.nodes.map((n) => n.y);
    const minX = Math.min(...xs);
    const maxX = Math.max(...xs);
    const minY = Math.min(...ys);
    const maxY = Math.max(...ys);
    const pad = Math.max(1, Math.max(maxX - minX, maxY - minY) * 0.12);
    return { minX: minX - pad, maxX: maxX + pad, minY: minY - pad, maxY: maxY + pad };
  }, [graph]);

  const mapAgvs = useMemo(
    () => agvs.filter((a) => (a.mapId || '') === (mapId || '')),
    [agvs, mapId],
  );

  const nodeLookup = useMemo(() => {
    const map = new Map<string, { x: number; y: number; nodeId: string }>();
    graph?.nodes.forEach((n) => map.set(n.nodeId, n));
    return map;
  }, [graph]);

  // SVG y grows downward while world y grows upward; flip y in projection.
  const project = (x: number, y: number) => {
    if (!bounds) return { x: 0, y: 0 };
    return { x: x - bounds.minX, y: bounds.maxY - y };
  };
  const width = bounds ? bounds.maxX - bounds.minX : 100;
  const height = bounds ? bounds.maxY - bounds.minY : 100;
  const scale = Math.max(0.1, Math.max(width, height) / 60);

  return (
    <Flex vertical gap={12}>
      <SectionCard uiVariant="compact">
        <Flex align="center" gap={10} wrap>
          <EnvironmentOutlined />
          <Select
            style={{ minWidth: 240 }}
            placeholder="Select map"
            value={mapId}
            onChange={setMapId}
            options={maps.map((m) => ({ value: m.mapId, label: `${m.mapName || m.mapId} (${m.mapId}) · ${m.nodeCount} nodes` }))}
          />
          <Button icon={<ReloadOutlined />} onClick={() => void loadMaps()} loading={loading}>Reload maps</Button>
          {mapId && <Button onClick={() => void loadGraph(mapId)} loading={loading}>Reload graph</Button>}
          <StatusBadge variant="info" text={`${mapAgvs.length} AGV(s) on map`} dot={false} />
        </Flex>
      </SectionCard>

      {error && (
        <Flex align="center" gap={8}>
          <StatusBadge variant="error" text="Error" dot={false} />
          <Text type="danger" style={{ fontSize: 12 }}>{error}</Text>
        </Flex>
      )}

      {loading && !graph ? (
        <Flex align="center" justify="center" style={{ minHeight: 320 }}><Spin /></Flex>
      ) : !graph || graph.nodes.length === 0 ? (
        <SectionCard><Empty description={maps.length === 0 ? 'No map graph loaded from ACS yet' : 'Map has no nodes'} /></SectionCard>
      ) : (
        <SectionCard
          title={`${graph.mapName || graph.mapId} · ${graph.nodes.length} nodes · ${graph.edges.length} edges`}
          noPadding
          styles={{ body: { padding: 12 } }}
        >
          <div className="live-map-wrap">
            <svg
              className="live-map-svg"
              viewBox={`0 0 ${width} ${height}`}
              preserveAspectRatio="xMidYMid meet"
              role="img"
              aria-label={`Map ${graph.mapId}`}
            >
              {graph.edges.map((edge) => {
                const a = nodeLookup.get(edge.startNodeId);
                const b = nodeLookup.get(edge.endNodeId);
                if (!a || !b) return null;
                const p1 = project(a.x, a.y);
                const p2 = project(b.x, b.y);
                return (
                  <line
                    key={`${edge.edgeId}-${edge.startNodeId}-${edge.endNodeId}`}
                    x1={p1.x} y1={p1.y} x2={p2.x} y2={p2.y}
                    stroke="var(--border-color)"
                    strokeWidth={scale * 0.22}
                  />
                );
              })}

              {mapAgvs.map((agv) => {
                if (!agv.lastNodeId || !agv.currentNodeId || agv.lastNodeId === agv.currentNodeId) return null;
                const a = nodeLookup.get(agv.lastNodeId);
                const b = nodeLookup.get(agv.currentNodeId);
                if (!a || !b) return null;
                const p1 = project(a.x, a.y);
                const p2 = project(b.x, b.y);
                return (
                  <line
                    key={`route-${agv.id}`}
                    x1={p1.x} y1={p1.y} x2={p2.x} y2={p2.y}
                    stroke={agvBlocked(agv) ? 'var(--error-color)' : 'var(--primary-color)'}
                    strokeWidth={scale * 0.35}
                    strokeDasharray={`${scale * 0.8} ${scale * 0.5}`}
                  />
                );
              })}

              {graph.nodes.map((node) => {
                const p = project(node.x, node.y);
                const active = mapAgvs.some((a) => a.currentNodeId === node.nodeId || a.lastNodeId === node.nodeId);
                return (
                  <g key={node.nodeId}>
                    <circle
                      cx={p.x} cy={p.y} r={scale * (active ? 0.62 : 0.45)}
                      fill={active ? 'var(--primary-color)' : 'var(--bg-container)'}
                      stroke="var(--text-tertiary)"
                      strokeWidth={scale * 0.16}
                    />
                    <title>{node.nodeId}{node.nodeDescription ? ` — ${node.nodeDescription}` : ''}</title>
                    {mapAgvs.length < 8 && (
                      <text
                        x={p.x + scale * 0.7}
                        y={p.y - scale * 0.5}
                        fontSize={scale * 0.62}
                        fill="var(--text-tertiary)"
                      >
                        {node.nodeId}
                      </text>
                    )}
                  </g>
                );
              })}

              {mapAgvs.map((agv) => {
                const p = project(agv.posX, agv.posY);
                const deg = (agv.posTheta ?? 0) * 180 / Math.PI;
                const size = scale * 1.15;
                const fill = agvBlocked(agv) ? 'var(--error-color)' : agv.status === 'DRIVING' ? 'var(--info-color)' : 'var(--success-color)';
                return (
                  <g key={agv.id} transform={`translate(${p.x}, ${p.y}) rotate(${90 - deg})`}>
                    <polygon
                      points={`${size},0 ${-size * 0.7},${size * 0.55} ${-size * 0.7},${-size * 0.55}`}
                      fill={fill}
                      stroke="var(--bg-container)"
                      strokeWidth={scale * 0.18}
                    />
                    <title>{`${agv.serialNumber} · ${agv.status} · ${agv.currentActionType ?? 'no action'} @ ${agv.currentNodeId || '—'}`}</title>
                  </g>
                );
              })}
            </svg>
          </div>
        </SectionCard>
      )}

      {mapAgvs.length > 0 && (
        <SectionCard title="AGVs on this map" uiVariant="compact">
          <Flex vertical gap={6}>
            {mapAgvs.map((agv) => (
              <Flex key={agv.id} align="center" gap={8} wrap>
                <StatusBadge status={agv.status} />
                <Text strong style={{ fontSize: 12 }}>{agv.serialNumber}</Text>
                <Text style={{ fontSize: 12 }}>
                  node {agv.currentNodeId || '—'} · action {agv.currentActionType ? `${agv.currentActionType} (${agv.currentActionStatus ?? '—'})` : 'none'}
                </Text>
                {agvBlocked(agv) && <StatusBadge variant="error" text={agv.status === 'OFFLINE' || !agv.isConnected ? 'disconnected' : agv.paused ? 'paused' : 'blocked'} dot={false} />}
              </Flex>
            ))}
          </Flex>
        </SectionCard>
      )}
    </Flex>
  );
};
