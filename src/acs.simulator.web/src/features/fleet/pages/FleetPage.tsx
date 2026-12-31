import React, { useEffect, useMemo, useRef, useState } from 'react';
import {
  Button, Space, Popconfirm, Typography, Tooltip, Table, Input, Select,
  Switch, Dropdown, Modal, Progress, Flex, message, Divider, Tag, Empty,
} from 'antd';
import type { ColumnsType } from 'antd/es/table';
import {
  PlusOutlined, EditOutlined, ControlOutlined, PlayCircleOutlined, StopOutlined,
  DeleteOutlined, RobotOutlined, SearchOutlined, MoreOutlined,
  ImportOutlined, ExportOutlined, AppstoreAddOutlined, ClearOutlined,
  VerticalAlignTopOutlined, VerticalAlignBottomOutlined, PercentageOutlined, SettingOutlined,
} from '@ant-design/icons';
import { useNavigate, useSearchParams } from 'react-router-dom';
import { useShallow } from 'zustand/react/shallow';
import { useFleetStore } from '../../../store/fleetStore';
import { useLanguage } from '../../../contexts/LanguageContext';
import { useLayoutStore } from '../../../store/layoutStore';
import { useFleetApi } from '../hooks/useFleetApi';
import type { IFleetConformanceFinding, ISimAgv } from '../../../types/agv';
import { SectionCard } from '../../../shared/ui/SectionCard';
import { StatusBadge } from '../../../shared/ui/StatusBadge';
import { exportFleetCsv } from '../../../shared/utils/csv';
import { CreateAgvModal } from '../components/CreateAgvModal';
import { BulkCreateModal } from '../components/BulkCreateModal';
import { ImportAgvModal } from '../components/ImportAgvModal';
import { ApplyAllConfigModal, type ApplyAllValues } from '../components/ApplyAllConfigModal';
import { getApiErrorMessage } from '../../../infrastructure/api/errors';

const { Text } = Typography;

type StatusFilter = 'all' | 'online' | 'offline' | 'error' | 'driving' | 'low' | 'stopped';

const CONFORMANCE_POLL_MS = 3000;

function findingSeverityColor(severity: string): string {
  const upper = severity.toUpperCase();
  if (upper === 'ERROR' || upper === 'FATAL' || upper === 'CRITICAL') return 'red';
  if (upper === 'WARNING') return 'gold';
  return 'blue';
}

export const FleetPage: React.FC = () => {
  const { t } = useLanguage();
  const agvs = useFleetStore(useShallow((s) => Object.values(s.agvs).sort((a, b) => a.id.localeCompare(b.id))));
  const {
    fetchFleet, createAgv, updateAgv, deleteAgv, startAgv, stopAgv, liftAgv, lowerAgv,
    bulkCreate, startMany, stopMany, deleteMany, importAgvs, refillBatteryMany, liftMany, lowerMany,
    applyMotionToMany, applyActionsToMany, applyBatteryConfigToMany, applyBatteryDrainToMany,
    fetchConformanceFindings,
  } = useFleetApi();
  const navigate = useNavigate();
  const [searchParams, setSearchParams] = useSearchParams();
  const statusParam = searchParams.get('status');
  const initialStatus: StatusFilter = (['all', 'online', 'offline', 'error', 'driving', 'low', 'stopped'] as StatusFilter[]).includes(statusParam as StatusFilter)
    ? statusParam as StatusFilter
    : 'all';

  const [modalOpen, setModalOpen] = useState(false);
  const [bulkOpen, setBulkOpen] = useState(false);
  const [importOpen, setImportOpen] = useState(false);
  const [applyAllOpen, setApplyAllOpen] = useState(false);
  const [editingAgv, setEditingAgv] = useState<ISimAgv | null>(null);
  const [selectedKeys, setSelectedKeys] = useState<React.Key[]>([]);
  const [searchText, setSearchText] = useState('');
  const [statusFilter, setStatusFilterState] = useState<StatusFilter>(initialStatus);
  const setStatusFilter = (value: StatusFilter) => {
    setStatusFilterState(value);
    const next = new URLSearchParams(searchParams);
    if (value === 'all') next.delete('status');
    else next.set('status', value);
    setSearchParams(next, { replace: true });
  };
  useEffect(() => {
    const valid = (['all', 'online', 'offline', 'error', 'driving', 'low', 'stopped'] as StatusFilter[]).includes(statusParam as StatusFilter);
    const next = valid ? statusParam as StatusFilter : 'all';
    setStatusFilterState((prev) => (prev === next ? prev : next));
  }, [statusParam]);
  const [mapFilter, setMapFilter] = useState<string | undefined>();
  const [busy, setBusy] = useState<string | null>(null);
  const [conformanceFindings, setConformanceFindings] = useState<IFleetConformanceFinding[]>([]);
  const [conformanceOpen, setConformanceOpen] = useState(false);
  const [conformanceFilterAgv, setConformanceFilterAgv] = useState<string | null>(null);

  useEffect(() => { fetchFleet(); }, [fetchFleet]);

  // Poll tổng hợp vi phạm VDA5050 cấp fleet (findings gắn với order/instantActions ACS gửi).
  useEffect(() => {
    let cancelled = false;
    const load = async () => {
      try {
        const findings = await fetchConformanceFindings();
        if (!cancelled) setConformanceFindings(findings);
      } catch {
        /* transient API error: giữ dữ liệu lần trước */
      }
    };
    void load();
    const id = setInterval(load, CONFORMANCE_POLL_MS);
    return () => { cancelled = true; clearInterval(id); };
  }, [fetchConformanceFindings]);

  const conformanceByAgv = useMemo(() => {
    const map = new Map<string, { total: number; errors: number }>();
    for (const f of conformanceFindings) {
      const cur = map.get(f.agvId) ?? { total: 0, errors: 0 };
      cur.total += 1;
      if (['ERROR', 'FATAL', 'CRITICAL'].includes(f.severity.toUpperCase())) cur.errors += 1;
      map.set(f.agvId, cur);
    }
    return map;
  }, [conformanceFindings]);

  const conformanceVisible = useMemo(
    () => (conformanceFilterAgv ? conformanceFindings.filter((f) => f.agvId === conformanceFilterAgv) : conformanceFindings),
    [conformanceFindings, conformanceFilterAgv],
  );

  const runBulk = React.useCallback(async (key: string, fn: () => Promise<void>) => {
    setBusy(key);
    try {
      await fn();
    } catch (err) {
      message.error(getApiErrorMessage(err, 'Fleet action failed'));
    } finally {
      setBusy(null);
    }
  }, []);

  const mapOptions = useMemo(
    () => [...new Set(agvs.map((a) => a.mapId).filter(Boolean))].sort().map((m) => ({ value: m, label: m })),
    [agvs],
  );

  const filteredAgvs = useMemo(() => {
    const q = searchText.trim().toLowerCase();
    return agvs.filter((a) => {
      const matchSearch = !q || [a.id, a.serialNumber, a.manufacturer]
        .some((v) => String(v ?? '').toLowerCase().includes(q));
      const matchStatus = statusFilter === 'all'
        || (statusFilter === 'online' && a.isConnected)
        || (statusFilter === 'offline' && !a.isConnected)
        || (statusFilter === 'error' && a.status === 'ERROR')
        || (statusFilter === 'driving' && a.status === 'DRIVING')
        || (statusFilter === 'low' && (a.batteryLevel ?? 0) <= 20)
        || (statusFilter === 'stopped' && !a.isRunning);
      const matchMap = !mapFilter || a.mapId === mapFilter;
      return matchSearch && matchStatus && matchMap;
    });
  }, [agvs, searchText, statusFilter, mapFilter]);

  // Bỏ chọn các row bị filter ẩn hoặc đã xóa
  useEffect(() => {
    setSelectedKeys((prev) => prev.filter((k) => filteredAgvs.some((a) => a.id === k)));
  }, [filteredAgvs]);

  const selectedAgvs = useMemo(
    () => filteredAgvs.filter((a) => selectedKeys.includes(a.id)),
    [filteredAgvs, selectedKeys],
  );
  const selectedIds = selectedAgvs.map((a) => a.id);
  const canStartSelected = selectedAgvs.some((a) => !a.isRunning);
  const canStopSelected = selectedAgvs.some((a) => a.isRunning);

  const stats = useMemo(() => ({
    total: agvs.length,
    online: agvs.filter((a) => a.isConnected).length,
    driving: agvs.filter((a) => a.status === 'DRIVING').length,
    errors: agvs.filter((a) => a.status === 'ERROR').length,
  }), [agvs]);

  // Stats + fleet actions đẩy lên global header, giải phóng chỗ cho table.
  const setHeaderLeft = useLayoutStore((s) => s.setHeaderLeft);
  const setHeaderRight = useLayoutStore((s) => s.setHeaderRight);
  const filteredRef = useRef(filteredAgvs);
  filteredRef.current = filteredAgvs;

  // Header chỉ giữ tiêu đề + tóm tắt; bulk actions nằm trong toolbar của trang
  // (trước đây nhồi vào header khiến title bị cắt và nút tràn màn hình).
  useEffect(() => {
    setHeaderLeft(
      <Text strong style={{ fontSize: 15, whiteSpace: 'nowrap' }}>{t('fleet.title')}</Text>,
    );
    return () => setHeaderLeft(null);
  }, [setHeaderLeft, t]);

  useEffect(() => { setHeaderRight(null); }, [setHeaderRight]);

  // Phím "/" focus vào ô search (khi không đang gõ trong input khác)
  const searchRef = useRef<React.ElementRef<typeof Input>>(null);
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.key !== '/' || e.metaKey || e.ctrlKey || e.altKey) return;
      const target = e.target as HTMLElement | null;
      if (target && ['INPUT', 'TEXTAREA', 'SELECT'].includes(target.tagName)) return;
      e.preventDefault();
      searchRef.current?.focus();
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, []);

  // Chỉ table body scroll: đo vùng còn lại trừ thead + pagination.
  const tableAreaRef = useRef<HTMLDivElement>(null);
  const [tableY, setTableY] = useState(400);
  useEffect(() => {
    const el = tableAreaRef.current;
    if (!el) return;
    const update = () => setTableY(Math.max(200, el.clientHeight - 104));
    update();
    const ro = new ResizeObserver(update);
    ro.observe(el);
    return () => ro.disconnect();
  }, []);

  const statsView = useMemo(() => ({
    ...stats,
    offline: agvs.filter((a) => !a.isConnected).length,
    stopped: agvs.filter((a) => !a.isRunning).length,
  }), [agvs, stats]);

  const columns: ColumnsType<ISimAgv> = useMemo(() => [
    {
      title: t('fleet.colAgv'), key: 'agv', width: 140,
      sorter: (a, b) => a.id.localeCompare(b.id),
      defaultSortOrder: 'ascend',
      render: (_, rec) => (
        <Space size={10} align="center">
          <Flex align="center" justify="center" style={{
            width: 30, height: 30, borderRadius: 6, flexShrink: 0, fontSize: 14,
            background: 'var(--neutral-bg)', color: 'var(--text-secondary)',
          }}>
            <RobotOutlined />
          </Flex>
          <Button type="link" onClick={() => navigate(`/fleet/${rec.id}/control`)}
            style={{ padding: 0, height: 'auto', fontWeight: 600, fontSize: 13, color: 'var(--text-main)' }}>
            {rec.serialNumber}
          </Button>
        </Space>
      ),
    },
    {
      title: t('fleet.colStatus'), dataIndex: 'status', key: 'status', width: 110,
      render: (s: ISimAgv['status'], rec) => (
        <Space direction="vertical" size={2}>
          <StatusBadge status={s} />
          {!rec.isRunning && <Text style={{ fontSize: 10, color: 'var(--text-quaternary)' }}>{t('fleet.stoppedLabel')}</Text>}
        </Space>
      ),
    },
    {
      title: t('fleet.colMode'), key: 'mode', width: 120,
      render: (_, rec) => (
        <Space size={4}>
          <StatusBadge
            variant={(rec.operatingMode ?? 'AUTOMATIC').toUpperCase() === 'MANUAL' ? 'warning' : 'neutral'}
            text={rec.operatingMode ?? 'AUTOMATIC'}
            dot={false}
          />
          {rec.holdActions && (
            <Tooltip title="Action hold ON — actions stay WAITING">
              <StatusBadge variant="warning" text="HOLD" dot={false} />
            </Tooltip>
          )}
        </Space>
      ),
    },
    {
      title: t('fleet.colPosition'), key: 'position', width: 185,
      render: (_, rec) => (
        <Text style={{ fontSize: 12, fontFamily: 'var(--font-mono, monospace)', whiteSpace: 'nowrap' }}>
          {rec.posX?.toFixed(2)}, {rec.posY?.toFixed(2)} · θ {rec.posTheta?.toFixed(2)}
          <Text style={{ fontSize: 11, color: 'var(--text-tertiary)' }}> · {rec.mapId || '—'}</Text>
        </Text>
      ),
    },
    {
      title: t('fleet.colBattery'), dataIndex: 'batteryLevel', key: 'battery', width: 145,
      sorter: (a, b) => (a.batteryLevel ?? 0) - (b.batteryLevel ?? 0),
      render: (v: number, rec) => (
        <Flex align="center" gap={8}>
          <Progress
            percent={Math.round(v ?? 0)}
            size="small"
            style={{ width: 64, margin: 0, flexShrink: 0 }}
            strokeColor={(v ?? 0) > 50 ? 'var(--success-color)' : (v ?? 0) > 20 ? 'var(--warning-color)' : 'var(--error-color)'}
          />
          <Text className="numeric" style={{ fontSize: 12, minWidth: 34 }}>{Math.round(v ?? 0)}%</Text>
          {rec.isCharging && <Tooltip title={t('fleet.charging')}><Text style={{ fontSize: 11, color: 'var(--info-color)' }}>⚡</Text></Tooltip>}
        </Flex>
      ),
    },
    {
      title: t('fleet.colOrder'), dataIndex: 'orderId', key: 'order', width: 150,
      render: (v: string, rec) => v
        ? (
          <Tooltip title={`${v} #${rec.orderUpdateId}`}>
            <Text style={{ fontSize: 11, fontFamily: 'var(--font-mono, monospace)', display: 'block', overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }}>
              {v} · u{rec.orderUpdateId}
            </Text>
          </Tooltip>
        )
        : <Text type="secondary" style={{ fontSize: 12 }}>—</Text>,
    },
    {
      title: t('fleet.colErrors'), dataIndex: 'errorCount', key: 'errors', width: 72, align: 'center',
      render: (v: number) => v > 0
        ? <StatusBadge variant="error" text={String(v)} dot={false} />
        : <Text type="secondary">—</Text>,
    },
    {
      title: t('fleet.colConformance'), key: 'conformance', width: 92, align: 'center',
      render: (_, rec) => {
        const info = conformanceByAgv.get(rec.id);
        if (!info || info.total === 0) return <Text type="secondary" style={{ fontSize: 12 }}>—</Text>;
        return (
          <Tooltip title={t('fleet.conformanceBadge', { count: info.total })}>
            <Tag
              color={info.errors > 0 ? 'red' : 'gold'}
              style={{ cursor: 'pointer', marginInlineEnd: 0 }}
              onClick={() => { setConformanceFilterAgv(rec.id); setConformanceOpen(true); }}
            >
              {info.total}
            </Tag>
          </Tooltip>
        );
      },
    },
    {
      title: t('fleet.colActions'), key: 'actions', width: 170, align: 'right',
      render: (_, rec) => (
        <Space size={4} align="center">
          <Tooltip title={t('fleet.actStartStop')}>
            <Switch
              size="small"
              checked={rec.isRunning}
              loading={busy === `sw_${rec.id}`}
              onChange={(checked) => runBulk(`sw_${rec.id}`, () => checked ? startAgv(rec.id) : stopAgv(rec.id))}
            />
          </Tooltip>
          <Tooltip title={t('fleet.actLift')}>
            <Button
              type="text" size="small"
              icon={<VerticalAlignTopOutlined />}
              disabled={!rec.isRunning}
              loading={busy === `lift_${rec.id}`}
              onClick={() => runBulk(`lift_${rec.id}`, () => liftAgv(rec.id))}
            />
          </Tooltip>
          <Tooltip title={t('fleet.actLower')}>
            <Button
              type="text" size="small"
              icon={<VerticalAlignBottomOutlined />}
              disabled={!rec.isRunning}
              loading={busy === `lower_${rec.id}`}
              onClick={() => runBulk(`lower_${rec.id}`, () => lowerAgv(rec.id))}
            />
          </Tooltip>
          <Tooltip title={t('fleet.actControl')}>
            <Button type="text" size="small" icon={<ControlOutlined />} onClick={() => navigate(`/fleet/${rec.id}/control`)} />
          </Tooltip>
          <Dropdown
            trigger={['click']}
            placement="bottomRight"
            menu={{
              items: [
                { key: 'edit', label: t('fleet.actEdit'), icon: <EditOutlined />, onClick: () => { setEditingAgv(rec); setModalOpen(true); } },
                { key: 'control', label: t('fleet.actControl'), icon: <ControlOutlined />, onClick: () => navigate(`/fleet/${rec.id}/control`) },
                { type: 'divider' },
                {
                  key: 'delete', label: t('fleet.actDelete'), icon: <DeleteOutlined />, danger: true,
                  onClick: () => Modal.confirm({
                    title: t('fleet.deleteOneTitle', { name: rec.serialNumber }),
                    content: t('fleet.deleteOneContent'),
                    okButtonProps: { danger: true },
                    okText: t('common.delete'),
                    onOk: () => deleteAgv(rec.id),
                  }),
                },
              ],
            }}
          >
            <Button type="text" size="small" icon={<MoreOutlined style={{ fontSize: 16 }} />} />
          </Dropdown>
        </Space>
      ),
    },
  // eslint-disable-next-line react-hooks/exhaustive-deps
  ], [navigate, busy, startAgv, stopAgv, liftAgv, lowerAgv, deleteAgv, t, conformanceByAgv]);

  const handleApplyAll = async (values: ApplyAllValues, scope: 'selected' | 'all') => {
    const ids = scope === 'selected' ? selectedIds : undefined;
    setBusy('applyAll');
    try {
      if (values.applyMotion) {
        await applyMotionToMany(ids, values.maxSpeed, values.acceleration, values.deceleration);
      }
      if (values.applyActions) {
        await applyActionsToMany(ids, values.liftDurationMs, values.lowerDurationMs, values.genericActionDurationMs, values.loadStateDelayMs);
      }
      if (values.applyBattery) {
        await applyBatteryConfigToMany(ids, values.fullChargeHours);
      }
      if (values.applyBatteryDrain) {
        await applyBatteryDrainToMany(ids, values.continuousOperatingHours);
      }
      setSelectedKeys([]);
    } finally {
      setBusy(null);
    }
  };

  return (
    <div style={{ height: '100%', display: 'flex', flexDirection: 'column', minHeight: 0 }}>
      <SectionCard
        noPadding
        style={{ flex: 1, minHeight: 0, display: 'flex', flexDirection: 'column' }}
        styles={{ body: { flex: 1, minHeight: 0, display: 'flex', flexDirection: 'column', overflow: 'hidden' } }}
      >
        {/* Toolbar gộp filter + fleet actions trong một hàng — không lặp status
            (đã có ở SystemStatusStrip) và không tốn thêm một hàng riêng */}
        <Flex align="center" gap={8} wrap style={{ padding: '8px 12px', borderBottom: '1px solid var(--border-color)', flexShrink: 0 }}>
          <Input
            ref={searchRef}
            allowClear
            prefix={<SearchOutlined style={{ color: 'var(--text-quaternary)' }} />}
            suffix={<span className="kbd-hint" title={t('fleet.searchHint')}>/</span>}
            placeholder={t('fleet.searchPlaceholder')}
            value={searchText}
            onChange={(e) => setSearchText(e.target.value)}
            style={{ flex: '1 1 210px', maxWidth: 420, minWidth: 0 }}
          />
          <Select<StatusFilter>
            value={statusFilter}
            onChange={setStatusFilter}
            style={{ width: 130 }}
            options={[
              { value: 'all', label: t('fleet.allStatus') },
              { value: 'online', label: t('fleet.f.online') },
              { value: 'offline', label: t('fleet.f.offline') },
              { value: 'driving', label: t('fleet.f.driving') },
              { value: 'error', label: t('fleet.f.error') },
              { value: 'low', label: t('fleet.f.lowBattery') },
              { value: 'stopped', label: t('fleet.f.stopped') },
            ]}
          />
          <Select
            allowClear
            showSearch
            placeholder={t('fleet.map')}
            value={mapFilter}
            onChange={setMapFilter}
            options={mapOptions}
            style={{ width: 140 }}
          />
          <Space size={6} wrap>
            {statsView.offline > 0 && <StatusBadge variant="warning" text={t('fleet.offlineBadge', { count: statsView.offline })} dot={false} />}
            {stats.errors > 0 && <StatusBadge variant="error" text={t('fleet.errorBadge', { count: stats.errors })} dot={false} />}
          </Space>
          {(searchText || statusFilter !== 'all' || mapFilter) && (
            <Button size="small" type="text" onClick={() => { setSearchText(''); setMapFilter(undefined); setStatusFilter('all'); }}>
              {t('fleet.clearFilters')}
            </Button>
          )}
          <Divider type="vertical" style={{ height: 24 }} />
          <Button size="small" icon={<PlayCircleOutlined />} loading={busy === 'startAll'}
            onClick={() => runBulk('startAll', () => startMany())}>
            {t('fleet.startAll')}
          </Button>
          <Popconfirm
            title={t('fleet.stopAllConfirm')} description={t('fleet.stopAllDesc')} okText={t('fleet.stopAll')}
            onConfirm={() => runBulk('stopAll', () => stopMany())}
          >
            <Button size="small" danger icon={<StopOutlined />} loading={busy === 'stopAll'}>{t('fleet.stopAll')}</Button>
          </Popconfirm>
          <Tooltip title={t('fleet.liftAllTitle')}>
            <Button size="small" icon={<VerticalAlignTopOutlined />} loading={busy === 'liftAll'}
              onClick={() => runBulk('liftAll', () => liftMany())}>
              {t('fleet.liftAll')}
            </Button>
          </Tooltip>
          <Tooltip title={t('fleet.refillTitle')}>
            <Button size="small" icon={<PercentageOutlined />} loading={busy === 'batteryAll'}
              onClick={() => runBulk('batteryAll', () => refillBatteryMany())}>
              {t('fleet.refillBattery')}
            </Button>
          </Tooltip>
          <Tooltip title={t('fleet.applyAllTitle')}>
            <Button size="small" icon={<SettingOutlined />} onClick={() => setApplyAllOpen(true)}>
              {t('fleet.applyAll')}
            </Button>
          </Tooltip>
          <Dropdown
            trigger={['click']}
            menu={{
              items: [
                { key: 'bulk-create', label: t('fleet.bulkCreate'), icon: <AppstoreAddOutlined />, onClick: () => setBulkOpen(true) },
                { key: 'import', label: t('fleet.importCsv'), icon: <ImportOutlined />, onClick: () => setImportOpen(true) },
                { key: 'export', label: t('fleet.exportCsv'), icon: <ExportOutlined />, onClick: () => exportFleetCsv(filteredRef.current) },
                { type: 'divider' },
                {
                  key: 'delete-all', label: t('fleet.deleteAll'), icon: <DeleteOutlined />, danger: true,
                  onClick: () => Modal.confirm({
                    title: t('fleet.deleteAllTitle'),
                    content: t('fleet.deleteAllContent', { count: agvs.length }),
                    okButtonProps: { danger: true },
                    okText: t('fleet.deleteAllOk'),
                    onOk: () => deleteMany(),
                  }),
                },
              ],
            }}
          >
            <Button size="small" icon={<MoreOutlined />}>{t('fleet.more')}</Button>
          </Dropdown>
          <Button type="primary" icon={<PlusOutlined />}
            onClick={() => { setEditingAgv(null); setModalOpen(true); }}>
            {t('fleet.addAgv')}
          </Button>
        </Flex>
        {stats.errors > 0 && (
          <Flex align="center" gap={8} className="inline-banner-row">
            <StatusBadge variant="error" text={t('fleet.errorLabel')} dot={false} />
            <Text style={{ fontSize: 12 }}>{t('fleet.errorBanner', { count: stats.errors })}</Text>
          </Flex>
        )}
        {conformanceFindings.length > 0 && (
          <Flex
            align="center"
            gap={8}
            className="inline-banner-row"
            style={{ cursor: 'pointer' }}
            onClick={() => navigate('/conformance')}
          >
            <StatusBadge variant="error" text={t('fleet.colConformance')} dot={false} />
            <Text style={{ fontSize: 12 }}>{t('fleet.conformanceBanner', { count: conformanceFindings.length })}</Text>
          </Flex>
        )}

        {/* Batch bar khi có selection */}
        {selectedIds.length > 0 && (
          <Flex align="center" gap={10} style={{ padding: '8px 16px', background: 'var(--primary-bg)', borderBottom: '1px solid var(--primary-border)', flexShrink: 0 }}>
            <Text strong style={{ fontSize: 13, color: 'var(--primary-color)' }}>{t('fleet.selectedCount', { count: selectedIds.length })}</Text>
            <Button
              size="small"
              icon={<PlayCircleOutlined />}
              disabled={!canStartSelected}
              loading={busy === 'startSel'}
              onClick={() => runBulk('startSel', () => startMany(selectedIds))}
            >
              {t('common.start')}
            </Button>
            <Button
              size="small"
              danger
              icon={<StopOutlined />}
              disabled={!canStopSelected}
              loading={busy === 'stopSel'}
              onClick={() => runBulk('stopSel', () => stopMany(selectedIds))}
            >
              {t('common.stop')}
            </Button>
            <Button
              size="small"
              icon={<VerticalAlignTopOutlined />}
              loading={busy === 'liftSel'}
              onClick={() => runBulk('liftSel', () => liftMany(selectedIds))}
            >
              {t('fleet.lift')}
            </Button>
            <Button
              size="small"
              icon={<VerticalAlignBottomOutlined />}
              loading={busy === 'lowerSel'}
              onClick={() => runBulk('lowerSel', () => lowerMany(selectedIds))}
            >
              {t('fleet.lower')}
            </Button>
            <Popconfirm
              title={t('fleet.deleteSelectedConfirm', { count: selectedIds.length })}
              okText={t('common.delete')}
              okButtonProps={{ danger: true }}
              onConfirm={() => runBulk('deleteSel', () => deleteMany(selectedIds))}
            >
              <Button size="small" danger type="text" icon={<DeleteOutlined />} loading={busy === 'deleteSel'}>{t('common.delete')}</Button>
            </Popconfirm>
            <Button size="small" type="text" icon={<ClearOutlined />} onClick={() => setSelectedKeys([])}>{t('common.clear')}</Button>
          </Flex>
        )}

        <div ref={tableAreaRef} style={{ flex: 1, minHeight: 0, overflow: 'hidden' }}>
          <Table
            dataSource={filteredAgvs}
            columns={columns}
            rowKey="id"
            size="small"
            scroll={{ x: 960, y: tableY }}
            rowSelection={{
              selectedRowKeys: selectedKeys,
              onChange: setSelectedKeys,
            }}
            rowClassName={(r) => r.status === 'ERROR' ? 'row-error' : !r.isRunning ? 'row-offline' : ''}
            pagination={{
              pageSize: 20,
              showSizeChanger: true,
              pageSizeOptions: ['10', '20', '50', '100'],
              showTotal: (total) => t('fleet.totalAgvs', { total }),
            }}
            locale={{ emptyText: agvs.length === 0 ? t('fleet.emptyNone') : t('fleet.emptyNoMatch') }}
          />
        </div>
      </SectionCard>

      <CreateAgvModal
        open={modalOpen}
        onClose={() => { setModalOpen(false); setEditingAgv(null); }}
        onCreate={createAgv}
        onUpdate={updateAgv}
        editingAgv={editingAgv}
      />
      <BulkCreateModal open={bulkOpen} onClose={() => setBulkOpen(false)} onSubmit={bulkCreate} />
      <ImportAgvModal open={importOpen} onClose={() => setImportOpen(false)} onImport={importAgvs} />
      <ApplyAllConfigModal
        open={applyAllOpen}
        targetCount={selectedIds.length}
        hasSelection={selectedIds.length > 0}
        onClose={() => setApplyAllOpen(false)}
        onSubmit={handleApplyAll}
      />
      <Modal
        open={conformanceOpen}
        onCancel={() => setConformanceOpen(false)}
        footer={null}
        width={860}
        title={t('fleet.conformanceTitle')}
      >
        {conformanceFilterAgv && (
          <Flex justify="space-between" align="center" style={{ marginBottom: 8 }}>
            <Text type="secondary" style={{ fontSize: 12 }}>{conformanceFilterAgv}</Text>
            <Button size="small" type="link" onClick={() => setConformanceFilterAgv(null)}>
              {t('fleet.clearFilters')}
            </Button>
          </Flex>
        )}
        {conformanceVisible.length === 0 ? (
          <Empty image={Empty.PRESENTED_IMAGE_SIMPLE} description={t('fleet.conformanceEmpty')} />
        ) : (
          <div style={{ maxHeight: '60vh', overflowY: 'auto' }}>
            {conformanceVisible.map((f, index) => (
              <div
                key={`${f.agvId}-${f.ruleId}-${f.observedAtUtc}-${index}`}
                style={{
                  padding: '8px 10px',
                  marginBottom: 6,
                  borderRadius: 6,
                  border: '1px solid var(--border-color)',
                }}
              >
                <Space wrap size={6}>
                  <Tag color={findingSeverityColor(f.severity)} style={{ marginInlineEnd: 0 }}>{f.severity}</Tag>
                  <Text code style={{ fontSize: 11 }}>{f.ruleId}</Text>
                  <Button
                    type="link"
                    size="small"
                    style={{ padding: 0, height: 'auto', fontSize: 12 }}
                    onClick={() => { setConformanceOpen(false); navigate(`/fleet/${f.agvId}/control`); }}
                  >
                    {f.serialNumber}
                  </Button>
                  {f.orderId && (
                    <Text type="secondary" style={{ fontSize: 11 }}>
                      order={f.orderId}#{f.orderUpdateId ?? '?'}
                    </Text>
                  )}
                  <Text type="secondary" style={{ fontSize: 11 }}>
                    {new Date(f.observedAtUtc).toLocaleTimeString()}
                  </Text>
                </Space>
                <div style={{ marginTop: 3 }}>
                  <Text style={{ fontSize: 12 }}>{f.message}</Text>
                </div>
                {(f.expected || f.actual) && (
                  <div style={{ marginTop: 2 }}>
                    <Text type="secondary" style={{ fontSize: 11 }}>
                      expected: {f.expected ?? '-'} · actual: {f.actual ?? '-'}
                    </Text>
                  </div>
                )}
              </div>
            ))}
          </div>
        )}
      </Modal>
    </div>
  );
};
