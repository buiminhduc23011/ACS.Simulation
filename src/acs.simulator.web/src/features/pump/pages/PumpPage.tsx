import React, { useEffect, useMemo, useState } from 'react';
import { Flex, Form, Switch, Tabs, Typography } from 'antd';
import { SectionCard } from '../../../shared/ui/SectionCard';
import { StatusBadge } from '../../../shared/ui/StatusBadge';
import { useLayoutStore } from '../../../store/layoutStore';
import { usePumpMonitor } from '../hooks/usePumpMonitor';
import { PumpStatusBanner } from '../components/PumpStatusBanner';
import { PumpMetrics } from '../components/PumpMetrics';
import { PumpRuntimeTable } from '../components/PumpRuntimeTable';
import { PumpEventLog } from '../components/PumpEventLog';
import { PumpSettingsPanel } from '../components/PumpSettingsPanel';

const { Text } = Typography;

export const PumpPage: React.FC = () => {
  const {
    state, workflows, selectedWfIds, busy, tick, serverOffsetRef,
    loadWorkflowsFromAcs, toggleEnabled, saveConfigValues, saveWorkflowIds, cancelTx,
  } = usePumpMonitor();
  const [activeTab, setActiveTab] = useState('monitor');
  const [cfgForm] = Form.useForm();

  useEffect(() => {
    if (activeTab !== 'settings' || workflows.length > 0) return;
    void loadWorkflowsFromAcs();
  }, [activeTab, workflows.length, loadWorkflowsFromAcs]);

  const wfName = useMemo(() => {
    const map = new Map(workflows.map((w) => [w.id, w.name]));
    return (id: number) => map.get(id) ?? '';
  }, [workflows]);

  // Countdown to next tick using server offset; tick triggers re-render every 500ms.
  const nextTick = (() => {
    void tick;
    if (!state?.enabled || !state.nextTickAtUtc) return null;
    const remainMs = new Date(state.nextTickAtUtc).getTime() - (Date.now() + serverOffsetRef.current);
    return {
      remainSec: Math.max(0, Math.ceil(remainMs / 1000)),
      pct: Math.min(100, Math.max(0, (1 - remainMs / (state.intervalSeconds * 1000)) * 100)),
    };
  })();

  const totalStarts = state?.runtimes.reduce((s, r) => s + r.startedCount, 0) ?? 0;
  const setHeaderLeft = useLayoutStore((s) => s.setHeaderLeft);
  const setHeaderRight = useLayoutStore((s) => s.setHeaderRight);
  const runningCount = state?.runningCount ?? 0;
  const targetRunning = state?.targetRunning ?? 0;
  const wfCount = state?.workflowIds.length ?? 0;
  const pumpEnabled = state?.enabled ?? false;
  const acsReachable = state?.acsReachable ?? false;
  const acsVersion = state?.acsVersion;

  useEffect(() => {
    setHeaderLeft(
      <Flex align="center" gap={10} style={{ minWidth: 0 }}>
        <Text strong style={{ fontSize: 15, whiteSpace: 'nowrap' }}>Workflow Pump</Text>
        <StatusBadge variant="info" text={`${runningCount}/${targetRunning} running`} />
        <StatusBadge variant="neutral" text={`${wfCount} workflows`} dot={false} />
        <StatusBadge variant="neutral" text={`${totalStarts} starts`} dot={false} />
        {acsReachable && (
          <StatusBadge variant="success" text={`ACS online${acsVersion ? ` · v${acsVersion}` : ''}`} />
        )}
      </Flex>,
    );
    return () => setHeaderLeft(null);
  }, [setHeaderLeft, runningCount, targetRunning, wfCount, totalStarts, acsReachable, acsVersion]);

  useEffect(() => {
    setHeaderRight(
      <Switch
        checked={pumpEnabled}
        loading={busy === 'toggle'}
        onChange={(checked) => void toggleEnabled(checked)}
        checkedChildren="ON"
        unCheckedChildren="OFF"
      />,
    );
    return () => setHeaderRight(null);
  }, [setHeaderRight, pumpEnabled, busy, toggleEnabled]);

  return (
    <Tabs
      className="full-tabs"
      activeKey={activeTab}
      onChange={setActiveTab}
      items={[
        {
          key: 'monitor',
          label: 'Monitor',
          children: (
            <Flex vertical gap={12} className="full-height-column">
              <PumpStatusBanner state={state} pumpEnabled={pumpEnabled} nextTick={nextTick} />
              <PumpMetrics state={state} />
              <SectionCard
                title={`Pumped workflows${wfCount ? ` (${wfCount})` : ''}`}
                noPadding
                style={{ flex: 1, minHeight: 0, display: 'flex', flexDirection: 'column' }}
                styles={{ body: { flex: 1, minHeight: 0, display: 'flex', flexDirection: 'column' } }}
              >
                <PumpRuntimeTable
                  runtimes={state?.runtimes ?? []}
                  wfName={wfName}
                  wfCount={wfCount}
                  busy={busy}
                  active={activeTab === 'monitor'}
                  onCancelTx={(txId) => void cancelTx(txId)}
                />
              </SectionCard>
            </Flex>
          ),
        },
        {
          key: 'events',
          label: `Event log${state?.events.length ? ` (${state.events.length})` : ''}`,
          children: (
            <SectionCard
              title="Event log"
              noPadding
              className="full-height-card"
              styles={{ body: { flex: 1, minHeight: 0, display: 'flex', flexDirection: 'column', padding: '8px 16px' } }}
            >
              <PumpEventLog events={state?.events ?? []} />
            </SectionCard>
          ),
        },
        {
          key: 'settings',
          label: 'Settings',
          children: (
            <PumpSettingsPanel
              state={state}
              cfgForm={cfgForm}
              busy={busy}
              active={activeTab === 'settings'}
              workflows={workflows}
              selectedIds={selectedWfIds}
              onSaveConfig={saveConfigValues}
              onLoadWorkflows={() => void loadWorkflowsFromAcs()}
              onSaveIds={(ids) => void saveWorkflowIds(ids)}
            />
          ),
        },
      ]}
    />
  );
};
