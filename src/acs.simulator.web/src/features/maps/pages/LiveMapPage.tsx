import React, { useCallback, useEffect, useMemo, useState } from 'react';
import { Button, Checkbox, Empty, Flex, Select, Spin, Tooltip, Typography, message } from 'antd';
import {
  EnvironmentOutlined, MinusOutlined, PlusOutlined, ReloadOutlined, AimOutlined,
} from '@ant-design/icons';
import { useShallow } from 'zustand/react/shallow';
import { useFleetStore } from '../../../store/fleetStore';
import { useLayoutStore } from '../../../store/layoutStore';
import { SectionCard } from '../../../shared/ui/SectionCard';
import { StatusBadge } from '../../../shared/ui/StatusBadge';
import { getApiErrorMessage } from '../../../infrastructure/api/errors';
import { mapsApi } from '../api/mapsApi';
import { sampleTrajectory } from '../utils/mapGeometry';
import type { ISimAgv, ISimMapGraph, ISimMapInfo, ISimMapNode } from '../../../types/agv';

const { Text } = Typography;

type LayerKey = 'edges' | 'trajectories' | 'labels' | 'agvs' | 'routes';

function agvBlocked(agv: ISimAgv): boolean {
  return agv.status === 'ERROR' || agv.status === 'OFFLINE' || !agv.isConnected || agv.paused === true;
}

function clampZoom(value: number): number {
  return Math.min(5, Math.max(0.4, value));
}

/** Live Map Monitor read-only: nodes/edges/trajectory + AGV pose/route/action với layer toggle và zoom. */
export const LiveMapPage: React.FC = () => {
  const agvs = useFleetStore(useShallow((s) => Object.values(s.agvs).sort((a, b) => a.id.localeCompare(b.id))));
  const setHeaderLeft = useLayoutStore((s) => s.setHeaderLeft);
  const [maps, setMaps] = useState<ISimMapInfo[]>([]);
  const [mapId, setMapId] = useState<string | undefined>();
  const [graph, setGraph] = useState<ISimMapGraph | null>(null);
  const [loading, setLoading] = useState(false);
  const [reloading, setReloading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [selectedNodeId, setSelectedNodeId] = useState<string | null>(null);
  const [zoom, setZoom] = useState(1);
  const [layers, setLayers] = useState<Record<LayerKey, boolean>>({
    edges: true,
    trajectories: true,
    labels: true,
    agvs: true,
    routes: true,
  });

  useEffect(() => {
    setHeaderLeft(
      <Flex align="center" gap={10}>
        <Text strong style={{ fontSize: 15 }}>Live Map</Text>
        <StatusBadge variant="neutral" text="Read-only" dot={false} />
      </Flex>,
    );
    return () => setHeaderLeft(null);
  }, [setHeaderLeft]);

  const applyMaps = useCallback((list: ISimMapInfo[]) => {
    setMaps(list);
    setMapId((prev) => prev && list.some((m) => m.mapId === prev) ? prev : list[0]?.mapId);
  }, []);

  const reloadMapsFromAcs = useCallback(async (initial = false) => {
    setReloading(true);
    try {
      const result = await mapsApi.reloadMaps();
      applyMaps(result.maps ?? []);
      if (result.error) {
        setError(result.error);
        if (!initial) message.error(result.error);
      } else {
        setError(null);
        if (!initial) message.success(`Loaded ${result.loaded} map(s) from ACS`);
      }
    } catch (err) {
      const msg = getApiErrorMessage(err, 'Cannot reload maps from ACS');
      setError(msg);
      if (!initial) message.error(msg);
    } finally {
      setReloading(false);
    }
  }, [applyMaps]);

  const loadMaps = useCallback(async () => {
    try {
      const list = await mapsApi.fetchMaps();
      applyMaps(list);
      if (list.length === 0) {
        // Backend có thể chưa load map lúc start hoặc ACS URL vừa đổi → thử reload một lần.
        await reloadMapsFromAcs(true);
      }
    } catch (err) {
      const msg = getApiErrorMessage(err, 'Cannot load maps');
      setError(msg);
      message.error(msg);
    }
  }, [applyMaps, reloadMapsFromAcs]);

  useEffect(() => { void loadMaps(); }, [loadMaps]);

  const loadGraph = useCallback(async (id: string) => {
    setLoading(true);
    setError(null);
    try {
      setGraph(await mapsApi.fetchGraph(id));
      setSelectedNodeId(null);
      setZoom(1);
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
    const map = new Map<string, ISimMapNode>();
    graph?.nodes.forEach((n) => map.set(n.nodeId, n));
    return map;
  }, [graph]);

  const selectedNode = selectedNodeId ? nodeLookup.get(selectedNodeId) ?? null : null;

  const width = bounds ? bounds.maxX - bounds.minX : 100;
  const height = bounds ? bounds.maxY - bounds.minY : 100;
  const scale = Math.max(0.1, Math.max(width, height) / 60);
  const project = useCallback((x: number, y: number) => {
    if (!bounds) return { x: 0, y: 0 };
    return { x: x - bounds.minX, y: bounds.maxY - y };
  }, [bounds]);

  // Sample trajectories once per graph/edge; project via bounds in render.
  const edgeTrajectories = useMemo(() => {
    if (!graph) return new Map<string, { x: number; y: number }[]>();
    const result = new Map<string, { x: number; y: number }[]>();
    for (const edge of graph.edges) {
      if (!edge.trajectory?.controlPoints || edge.trajectory.controlPoints.length < 2) continue;
      const a = edge.trajectory.controlPoints[0];
      const b = edge.trajectory.controlPoints[edge.trajectory.controlPoints.length - 1];
      const start = { x: a.x, y: a.y };
      const end = { x: b.x, y: b.y };
      const pts = sampleTrajectory(edge.trajectory, start, end, 28);
      if (pts.length >= 2) result.set(`${edge.edgeId}-${edge.startNodeId}-${edge.endNodeId}`, pts);
    }
    return result;
  }, [graph]);

  const toggleLayer = (key: LayerKey) => setLayers((prev) => ({ ...prev, [key]: !prev[key] }));

  const centerX = width / 2;
  const centerY = height / 2;
  const groupTransform = `translate(${centerX} ${centerY}) scale(${zoom}) translate(${-centerX} ${-centerY})`;

  return (
    <Flex vertical gap={12}>
      <SectionCard uiVariant="compact">
        <Flex vertical gap={10}>
          <Flex align="center" gap={10} wrap>
            <EnvironmentOutlined />
            <Select
              style={{ minWidth: 240 }}
              placeholder="Select map"
              value={mapId}
              onChange={setMapId}
              options={maps.map((m) => ({ value: m.mapId, label: `${m.mapName || m.mapId} (${m.mapId}) · ${m.nodeCount} nodes` }))}
            />
            <Button icon={<ReloadOutlined />} onClick={() => void reloadMapsFromAcs()} loading={reloading}>Reload maps</Button>
            {mapId && <Button onClick={() => void loadGraph(mapId)} loading={loading}>Reload graph</Button>}
            <StatusBadge variant="info" text={`${mapAgvs.length} AGV(s) on map`} dot={false} />
          </Flex>
          <Flex align="center" gap={12} wrap>
            <Text className="stat-title">Layers</Text>
            <Checkbox checked={layers.edges} onChange={() => toggleLayer('edges')}>Edges</Checkbox>
            <Checkbox checked={layers.trajectories} onChange={() => toggleLayer('trajectories')}>Trajectories</Checkbox>
            <Checkbox checked={layers.labels} onChange={() => toggleLayer('labels')}>Node labels</Checkbox>
            <Checkbox checked={layers.routes} onChange={() => toggleLayer('routes')}>Routes</Checkbox>
            <Checkbox checked={layers.agvs} onChange={() => toggleLayer('agvs')}>AGVs</Checkbox>
            <Flex align="center" gap={4} style={{ marginLeft: 'auto' }}>
              <Tooltip title="Zoom out"><Button size="small" icon={<MinusOutlined />} onClick={() => setZoom((z) => clampZoom(z / 1.25))} /></Tooltip>
              <Text style={{ fontSize: 12, minWidth: 44, textAlign: 'center' }}>{Math.round(zoom * 100)}%</Text>
              <Tooltip title="Zoom in"><Button size="small" icon={<PlusOutlined />} onClick={() => setZoom((z) => clampZoom(z * 1.25))} /></Tooltip>
              <Tooltip title="Reset view"><Button size="small" icon={<AimOutlined />} onClick={() => setZoom(1)} /></Tooltip>
            </Flex>
          </Flex>
        </Flex>
      </SectionCard>

      {error && (
        <Flex align="center" gap={8} wrap>
          <StatusBadge variant="error" text="Error" dot={false} />
          <Text type="danger" style={{ fontSize: 12 }}>{error}</Text>
          <Text type="secondary" style={{ fontSize: 12 }}>Check Settings → ACS API URL, then click Reload maps.</Text>
        </Flex>
      )}

      {loading && !graph ? (
        <Flex align="center" justify="center" style={{ minHeight: 320 }}><Spin /></Flex>
      ) : !graph || graph.nodes.length === 0 ? (
        <SectionCard>
          <Empty description={maps.length === 0
            ? 'No map graph loaded from ACS yet — check ACS API URL in Settings, then Reload maps'
            : 'Map has no nodes'} />
        </SectionCard>
      ) : (
        <Flex gap={12} wrap>
          <SectionCard
            title={`${graph.mapName || graph.mapId} · ${graph.nodes.length} nodes · ${graph.edges.length} edges`}
            noPadding
            style={{ flex: 1, minWidth: 300 }}
            styles={{ body: { padding: 12 } }}
          >
            <div className="live-map-wrap">
              <svg
                className="live-map-svg"
                viewBox={`0 0 ${width} ${height}`}
                preserveAspectRatio="xMidYMid meet"
                role="img"
                aria-label={`Map ${graph.mapId}`}
                onWheel={(e) => {
                  e.preventDefault();
                  setZoom((z) => clampZoom(e.deltaY < 0 ? z * 1.1 : z / 1.1));
                }}
              >
                <defs>
                  <marker id="edge-arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="5" markerHeight="5" orient="auto-start-reverse">
                    <path d="M 0 0 L 10 5 L 0 10 z" fill="var(--text-tertiary)" />
                  </marker>
                </defs>
                <g transform={groupTransform}>
                  {layers.edges && graph.edges.map((edge) => {
                    const a = nodeLookup.get(edge.startNodeId);
                    const b = nodeLookup.get(edge.endNodeId);
                    if (!a || !b) return null;
                    const p1 = project(a.x, a.y);
                    const p2 = project(b.x, b.y);
                    return (
                      <g key={`edge-${edge.edgeId}-${edge.startNodeId}-${edge.endNodeId}`}>
                        <line
                          x1={p1.x} y1={p1.y} x2={p2.x} y2={p2.y}
                          stroke="var(--border-color)"
                          strokeWidth={scale * 0.22}
                          markerEnd="url(#edge-arrow)"
                        >
                          <title>{`${edge.edgeId}${edge.length ? ` · ${edge.length.toFixed(2)}m` : ''}${edge.maxSpeed ? ` · max ${edge.maxSpeed} m/s` : ''}`}</title>
                        </line>
                      </g>
                    );
                  })}

                  {layers.trajectories && graph.edges.map((edge) => {
                    const key = `${edge.edgeId}-${edge.startNodeId}-${edge.endNodeId}`;
                    const pts = edgeTrajectories.get(key);
                    if (!pts || pts.length < 2) return null;
                    const polyline = pts.map((p) => {
                      const q = project(p.x, p.y);
                      return `${q.x},${q.y}`;
                    }).join(' ');
                    return (
                      <polyline
                        key={`traj-${key}`}
                        points={polyline}
                        fill="none"
                        stroke="var(--info-color)"
                        strokeWidth={scale * 0.18}
                        strokeDasharray={`${scale * 0.5} ${scale * 0.35}`}
                        opacity={0.8}
                      />
                    );
                  })}

                  {layers.routes && mapAgvs.map((agv) => {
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
                    const selected = selectedNodeId === node.nodeId;
                    return (
                      <g
                        key={node.nodeId}
                        onClick={() => setSelectedNodeId(node.nodeId)}
                        style={{ cursor: 'pointer' }}
                      >
                        <circle
                          cx={p.x} cy={p.y} r={scale * (selected ? 0.78 : active ? 0.62 : 0.45)}
                          fill={selected ? 'var(--warning-color)' : active ? 'var(--primary-color)' : 'var(--bg-container)'}
                          stroke={selected ? 'var(--warning-color)' : 'var(--text-tertiary)'}
                          strokeWidth={scale * 0.16}
                        />
                        <title>{node.nodeId}{node.nodeDescription ? ` — ${node.nodeDescription}` : ''}{node.rfidTag ? ` · tag ${node.rfidTag}` : ''}</title>
                        {layers.labels && mapAgvs.length < 12 && (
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

                  {layers.agvs && mapAgvs.map((agv) => {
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
                </g>
              </svg>
            </div>
          </SectionCard>

          <Flex vertical gap={12} style={{ width: 280, minWidth: 240, flex: '0 0 280px' }}>
            <SectionCard title="Selection" uiVariant="compact">
              {selectedNode ? (
                <Flex vertical gap={4}>
                  <Text strong>{selectedNode.nodeId}</Text>
                  <Text style={{ fontSize: 12 }}>x {selectedNode.x.toFixed(2)} · y {selectedNode.y.toFixed(2)}</Text>
                  {selectedNode.nodeDescription && <Text type="secondary" style={{ fontSize: 12 }}>{selectedNode.nodeDescription}</Text>}
                  {selectedNode.rfidTag && <Text type="secondary" style={{ fontSize: 12 }}>RFID tag: {selectedNode.rfidTag}</Text>}
                </Flex>
              ) : (
                <Text type="secondary" style={{ fontSize: 12 }}>Click a node to inspect it.</Text>
              )}
            </SectionCard>
            <SectionCard title="Legend" uiVariant="compact">
              <Flex vertical gap={6} style={{ fontSize: 12 }}>
                <Flex align="center" gap={8}><span className="map-legend-line edge" /> Edge</Flex>
                <Flex align="center" gap={8}><span className="map-legend-line trajectory" /> Trajectory</Flex>
                <Flex align="center" gap={8}><span className="map-legend-line route" /> Active route</Flex>
                <Flex align="center" gap={8}><span className="map-legend-dot success" /> AGV idle / online</Flex>
                <Flex align="center" gap={8}><span className="map-legend-dot info" /> AGV driving</Flex>
                <Flex align="center" gap={8}><span className="map-legend-dot error" /> AGV blocked / offline</Flex>
              </Flex>
            </SectionCard>
            {mapAgvs.length > 0 && (
              <SectionCard title="AGVs on this map" uiVariant="compact">
                <Flex vertical gap={8}>
                  {mapAgvs.map((agv) => (
                    <Flex key={agv.id} vertical gap={2}>
                      <Flex align="center" gap={6} wrap>
                        <StatusBadge status={agv.status} />
                        <Text strong style={{ fontSize: 12 }}>{agv.serialNumber}</Text>
                        {agvBlocked(agv) && (
                          <StatusBadge
                            variant="error"
                            text={agv.status === 'OFFLINE' || !agv.isConnected ? 'disconnected' : agv.paused ? 'paused' : 'blocked'}
                            dot={false}
                          />
                        )}
                      </Flex>
                      <Text type="secondary" style={{ fontSize: 11 }}>
                        node {agv.currentNodeId || '—'} · action {agv.currentActionType ? `${agv.currentActionType} (${agv.currentActionStatus ?? '—'})` : 'none'}
                      </Text>
                    </Flex>
                  ))}
                </Flex>
              </SectionCard>
            )}
          </Flex>
        </Flex>
      )}
    </Flex>
  );
};
