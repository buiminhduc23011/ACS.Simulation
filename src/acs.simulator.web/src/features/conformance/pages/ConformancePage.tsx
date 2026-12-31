import React, { useCallback, useEffect, useMemo, useState } from 'react';
import {
  Button, Descriptions, Empty, Flex, Input, Modal, Popconfirm, Select, Space, Switch, Table, Tag, Tooltip, Typography, message,
} from 'antd';
import type { ColumnsType } from 'antd/es/table';
import {
  DeleteOutlined, DownloadOutlined, ReloadOutlined, SearchOutlined,
} from '@ant-design/icons';
import { useNavigate } from 'react-router-dom';
import { useLanguage } from '../../../contexts/LanguageContext';
import { useLayoutStore } from '../../../store/layoutStore';
import { SectionCard } from '../../../shared/ui/SectionCard';
import { conformanceApi } from '../api/conformanceApi';
import type { IConformanceIncident, IFleetConformanceFinding } from '../../../types/agv';

const { Text } = Typography;
const POLL_MS = 5000;
const MAX_ROWS = 2000;

function severityColor(severity: string): string {
  const upper = severity.toUpperCase();
  if (upper === 'ERROR' || upper === 'FATAL' || upper === 'CRITICAL') return 'red';
  if (upper === 'WARNING') return 'gold';
  return 'blue';
}

function isErrorSeverity(severity: string): boolean {
  return ['ERROR', 'FATAL', 'CRITICAL'].includes(severity.toUpperCase());
}

function csvCell(value: unknown): string {
  const s = String(value ?? '');
  return /[",\n;]/.test(s) ? `"${s.replace(/"/g, '""')}"` : s;
}

export const ConformancePage: React.FC = () => {
  const { t } = useLanguage();
  const navigate = useNavigate();
  const setHeaderLeft = useLayoutStore((s) => s.setHeaderLeft);
  const [findings, setFindings] = useState<IFleetConformanceFinding[]>([]);
  const [loading, setLoading] = useState(false);
  const [autoRefresh, setAutoRefresh] = useState(true);
  const [lastUpdated, setLastUpdated] = useState<Date | null>(null);
  const [search, setSearch] = useState('');
  const [severityFilter, setSeverityFilter] = useState<string | undefined>();
  const [ruleFilter, setRuleFilter] = useState<string | undefined>();
  const [agvFilter, setAgvFilter] = useState<string | undefined>();
  const [incident, setIncident] = useState<IConformanceIncident | null>(null);
  const [incidentOpen, setIncidentOpen] = useState(false);
  const [incidentLoading, setIncidentLoading] = useState(false);

  useEffect(() => {
    setHeaderLeft(<Text strong style={{ fontSize: 15, whiteSpace: 'nowrap' }}>{t('nav.conformance.title')}</Text>);
    return () => setHeaderLeft(null);
  }, [setHeaderLeft, t]);

  const load = useCallback(async () => {
    setLoading(true);
    try {
      const data = await conformanceApi.fetchFindings({ limit: MAX_ROWS });
      setFindings(data);
      setLastUpdated(new Date());
    } catch {
      /* interceptor handles toast */
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => { void load(); }, [load]);

  useEffect(() => {
    if (!autoRefresh) return;
    const id = setInterval(() => { void load(); }, POLL_MS);
    return () => clearInterval(id);
  }, [autoRefresh, load]);

  const ruleOptions = useMemo(
    () => [...new Set(findings.map((f) => f.ruleId))].sort().map((r) => ({ value: r, label: r })),
    [findings],
  );
  const agvOptions = useMemo(
    () => [...new Set(findings.map((f) => f.serialNumber))].sort().map((s) => ({ value: s, label: s })),
    [findings],
  );
  const severityOptions = useMemo(
    () => [...new Set(findings.map((f) => f.severity.toUpperCase()))].sort().map((s) => ({ value: s, label: s })),
    [findings],
  );

  const filtered = useMemo(() => {
    const q = search.trim().toLowerCase();
    return findings.filter((f) => {
      if (severityFilter && f.severity.toUpperCase() !== severityFilter) return false;
      if (ruleFilter && f.ruleId !== ruleFilter) return false;
      if (agvFilter && f.serialNumber !== agvFilter) return false;
      if (!q) return true;
      return [f.ruleId, f.message, f.orderId ?? '', f.serialNumber, f.expected ?? '', f.actual ?? '']
        .some((v) => String(v).toLowerCase().includes(q));
    });
  }, [findings, search, severityFilter, ruleFilter, agvFilter]);

  const stats = useMemo(() => {
    const errors = findings.filter((f) => isErrorSeverity(f.severity)).length;
    return {
      total: findings.length,
      errors,
      warnings: findings.length - errors,
      agvs: new Set(findings.map((f) => f.agvId)).size,
    };
  }, [findings]);

  const exportCsv = () => {
    const header = ['Time', 'AGV', 'Severity', 'RuleId', 'OrderId', 'OrderUpdateId', 'Message', 'Expected', 'Actual'];
    const lines = [
      header.join(','),
      ...filtered.map((f) => [
        f.observedAtUtc,
        f.serialNumber,
        f.severity,
        f.ruleId,
        f.orderId ?? '',
        f.orderUpdateId ?? '',
        f.message,
        f.expected ?? '',
        f.actual ?? '',
      ].map(csvCell).join(',')),
    ];
    const blob = new Blob(['\uFEFF' + lines.join('\r\n')], { type: 'text/csv;charset=utf-8' });
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url;
    a.download = `vda5050-findings-${new Date().toISOString().slice(0, 19).replace(/[:T]/g, '-')}.csv`;
    a.click();
    URL.revokeObjectURL(url);
  };

  const openIncident = async (incidentId: string) => {
    setIncidentOpen(true);
    setIncident(null);
    setIncidentLoading(true);
    try {
      setIncident(await conformanceApi.fetchIncident(incidentId));
    } catch {
      /* interceptor handles toast */
    } finally {
      setIncidentLoading(false);
    }
  };

  const copyText = async (text: string) => {
    try {
      await navigator.clipboard.writeText(text);
      message.success('Copied');
    } catch {
      message.warning('Clipboard not available');
    }
  };

  const renderIncidentPayload = (label: string, payload: IConformanceIncident['current'] | null | undefined) => {
    if (!payload) return null;
    const pretty = (() => {
      try { return JSON.stringify(JSON.parse(payload.payload), null, 2); } catch { return payload.payload; }
    })();
    return (
      <div style={{ marginBottom: 12 }}>
        <Flex justify="space-between" align="center" style={{ marginBottom: 4 }}>
          <Text strong style={{ fontSize: 12 }}>
            {label} — <Text code style={{ fontSize: 11 }}>{payload.topic}</Text>{' '}
            <Text type="secondary" style={{ fontSize: 11 }}>{new Date(payload.timestamp).toLocaleString()}</Text>
          </Text>
          <Button size="small" onClick={() => void copyText(pretty)}>{t('conf.copy')}</Button>
        </Flex>
        {payload.note && <Text type="secondary" style={{ fontSize: 11 }}>{payload.note}</Text>}
        <pre style={{
          margin: 0, marginTop: 4, maxHeight: 320, overflow: 'auto', background: '#1e1e1e', color: '#d4d4d4',
          padding: 10, borderRadius: 6, fontSize: 12, lineHeight: 1.45,
        }}>
          {pretty}
        </pre>
      </div>
    );
  };

  const clearLog = async () => {
    try {
      await conformanceApi.clearFindings();
      setFindings([]);
      message.success(t('conf.clearLog'));
    } catch {
      /* interceptor handles toast */
    }
  };

  const columns: ColumnsType<IFleetConformanceFinding> = useMemo(() => [
    {
      title: t('conf.time'),
      dataIndex: 'observedAtUtc',
      key: 'time',
      width: 165,
      sorter: (a, b) => a.observedAtUtc.localeCompare(b.observedAtUtc),
      defaultSortOrder: 'descend',
      render: (v: string) => (
        <Text style={{ fontSize: 12, fontFamily: 'var(--font-mono, monospace)', whiteSpace: 'nowrap' }}>
          {new Date(v).toLocaleString()}
        </Text>
      ),
    },
    {
      title: t('conf.agv'),
      dataIndex: 'serialNumber',
      key: 'agv',
      width: 96,
      sorter: (a, b) => a.serialNumber.localeCompare(b.serialNumber),
      render: (v: string, rec) => (
        <Button
          type="link"
          size="small"
          style={{ padding: 0, height: 'auto', fontWeight: 600 }}
          onClick={() => navigate(`/fleet/${rec.agvId}/control`)}
        >
          {v}
        </Button>
      ),
    },
    {
      title: t('conf.severity'),
      dataIndex: 'severity',
      key: 'severity',
      width: 100,
      render: (v: string) => <Tag color={severityColor(v)} style={{ marginInlineEnd: 0 }}>{v.toUpperCase()}</Tag>,
    },
    {
      title: t('conf.rule'),
      dataIndex: 'ruleId',
      key: 'rule',
      width: 220,
      render: (v: string) => <Text code style={{ fontSize: 11 }}>{v}</Text>,
    },
    {
      title: t('conf.order'),
      key: 'order',
      width: 220,
      render: (_, rec) => rec.orderId ? (
        <Tooltip title={`${rec.orderId}#${rec.orderUpdateId ?? '?'}`}>
          <Text
            style={{
              fontSize: 11, fontFamily: 'var(--font-mono, monospace)', display: 'block',
              overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap',
            }}
          >
            {rec.orderId} · u{rec.orderUpdateId ?? '?'}
          </Text>
        </Tooltip>
      ) : <Text type="secondary">—</Text>,
    },
    {
      title: t('conf.message'),
      key: 'message',
      render: (_, rec) => (
        <div>
          <Text style={{ fontSize: 12 }}>{rec.message}</Text>
          {(rec.expected || rec.actual) && (
            <div style={{ marginTop: 2 }}>
              <Text type="secondary" style={{ fontSize: 11 }}>
                expected: {rec.expected ?? '-'} · actual: {rec.actual ?? '-'}
              </Text>
            </div>
          )}
          {rec.incidentId && (
            <Button
              size="small"
              type="link"
              style={{ padding: 0, height: 'auto', fontSize: 11 }}
              onClick={() => void openIncident(rec.incidentId as string)}
            >
              {t('conf.raw')}
            </Button>
          )}
        </div>
      ),
    },
  // eslint-disable-next-line react-hooks/exhaustive-deps
  ], [t, navigate]);

  const statStyle: React.CSSProperties = {
    padding: '6px 14px',
    borderRadius: 8,
    border: '1px solid var(--border-color)',
    minWidth: 110,
  };

  return (
    <SectionCard
      title={t('nav.conformance.title')}
      style={{ height: '100%', display: 'flex', flexDirection: 'column', minHeight: 0 }}
      styles={{ body: { flex: 1, minHeight: 0, display: 'flex', flexDirection: 'column', overflow: 'hidden' } }}
      extra={
        <Space size={8} wrap>
          <Tooltip title={t('conf.autoRefresh')}>
            <Space size={4}>
              <Text type="secondary" style={{ fontSize: 12 }}>{t('conf.autoRefresh')}</Text>
              <Switch size="small" checked={autoRefresh} onChange={setAutoRefresh} />
            </Space>
          </Tooltip>
          <Button size="small" icon={<ReloadOutlined />} loading={loading} onClick={() => void load()}>
            {t('conf.refresh')}
          </Button>
        </Space>
      }
    >
      <Text type="secondary" style={{ fontSize: 12, marginBottom: 10 }}>{t('conf.subtitle')}</Text>

      <Flex gap={8} wrap style={{ marginBottom: 10 }}>
        <div style={statStyle}>
          <div style={{ fontSize: 11, color: 'var(--text-tertiary)' }}>{t('conf.total')}</div>
          <div style={{ fontSize: 20, fontWeight: 600 }}>{stats.total}</div>
        </div>
        <div style={statStyle}>
          <div style={{ fontSize: 11, color: 'var(--text-tertiary)' }}>{t('conf.errors')}</div>
          <div style={{ fontSize: 20, fontWeight: 600, color: stats.errors > 0 ? 'var(--error-color)' : undefined }}>{stats.errors}</div>
        </div>
        <div style={statStyle}>
          <div style={{ fontSize: 11, color: 'var(--text-tertiary)' }}>{t('conf.warnings')}</div>
          <div style={{ fontSize: 20, fontWeight: 600, color: stats.warnings > 0 ? 'var(--warning-color)' : undefined }}>{stats.warnings}</div>
        </div>
        <div style={statStyle}>
          <div style={{ fontSize: 11, color: 'var(--text-tertiary)' }}>{t('conf.affectedAgvs')}</div>
          <div style={{ fontSize: 20, fontWeight: 600 }}>{stats.agvs}</div>
        </div>
      </Flex>

      <Flex gap={8} wrap align="center" style={{ marginBottom: 10 }}>
        <Input
          allowClear
          prefix={<SearchOutlined style={{ color: 'var(--text-quaternary)' }} />}
          placeholder={t('conf.searchPlaceholder')}
          value={search}
          onChange={(e) => setSearch(e.target.value)}
          style={{ width: 280 }}
        />
        <Select
          allowClear
          value={severityFilter}
          onChange={setSeverityFilter}
          placeholder={t('conf.allSeverities')}
          options={severityOptions}
          style={{ width: 150 }}
        />
        <Select
          allowClear
          showSearch
          value={ruleFilter}
          onChange={setRuleFilter}
          placeholder={t('conf.allRules')}
          options={ruleOptions}
          style={{ width: 240 }}
        />
        <Select
          allowClear
          showSearch
          value={agvFilter}
          onChange={setAgvFilter}
          placeholder={t('conf.allAgvs')}
          options={agvOptions}
          style={{ width: 130 }}
        />
        <div style={{ flex: 1 }} />
        <Text type="secondary" style={{ fontSize: 12 }}>
          {t('conf.showing', { shown: filtered.length, total: findings.length })}
        </Text>
        {lastUpdated && (
          <Text type="secondary" style={{ fontSize: 11 }}>
            {t('conf.updatedAt')} {lastUpdated.toLocaleTimeString()}
          </Text>
        )}
        <Button size="small" icon={<DownloadOutlined />} onClick={exportCsv} disabled={filtered.length === 0}>
          {t('conf.exportCsv')}
        </Button>
        <Popconfirm title={t('conf.clearConfirm')} okText={t('conf.clearLog')} okButtonProps={{ danger: true }} onConfirm={() => void clearLog()}>
          <Button size="small" danger icon={<DeleteOutlined />} disabled={findings.length === 0}>
            {t('conf.clearLog')}
          </Button>
        </Popconfirm>
      </Flex>

      <div style={{ flex: 1, minHeight: 0, overflow: 'auto' }}>
        <Table<IFleetConformanceFinding>
          dataSource={filtered}
          columns={columns}
          rowKey={(r, idx) => `${r.agvId}-${r.ruleId}-${r.observedAtUtc}-${idx ?? 0}`}
          size="small"
          loading={loading && findings.length === 0}
          pagination={{ pageSize: 50, showSizeChanger: true, pageSizeOptions: ['20', '50', '100', '200'] }}
          locale={{
            emptyText: (
              <Empty
                image={Empty.PRESENTED_IMAGE_SIMPLE}
                description={findings.length === 0 ? t('conf.empty') : t('conf.emptyFiltered')}
              />
            ),
          }}
          scroll={{ x: 1000 }}
        />
      </div>

      <Modal
        open={incidentOpen}
        onCancel={() => setIncidentOpen(false)}
        footer={null}
        width={900}
        title={t('conf.incidentTitle')}
        loading={incidentLoading}
      >
        {incident ? (
          <>
            <Descriptions size="small" column={2} style={{ marginBottom: 10 }}>
              <Descriptions.Item label="AGV">{incident.serialNumber}</Descriptions.Item>
              <Descriptions.Item label="Time">{new Date(incident.capturedAtUtc).toLocaleString()}</Descriptions.Item>
              {incident.orderId && (
                <Descriptions.Item label="Order">
                  <Text code style={{ fontSize: 11 }}>{incident.orderId}#{incident.orderUpdateId ?? '?'}</Text>
                </Descriptions.Item>
              )}
              {incident.operatingMode && (
                <Descriptions.Item label="Mode">{incident.operatingMode}</Descriptions.Item>
              )}
              <Descriptions.Item label={t('conf.stateAtTime')} span={2}>
                <Text style={{ fontSize: 12 }}>
                  order={incident.orderId || '—'} · lastNode={incident.lastNodeId || '—'}/{incident.lastNodeSequenceId ?? '—'}
                </Text>
              </Descriptions.Item>
            </Descriptions>
            <div style={{ maxHeight: '62vh', overflowY: 'auto' }}>
              {renderIncidentPayload(t('conf.currentPayload'), incident.current)}
              {renderIncidentPayload(t('conf.previousPayload'), incident.previousSameTopic)}
            </div>
          </>
        ) : !incidentLoading ? (
          <Empty description={t('conf.noIncident')} image={Empty.PRESENTED_IMAGE_SIMPLE} />
        ) : null}
      </Modal>
    </SectionCard>
  );
};
