import React, { useEffect, useMemo, useState } from 'react';
import { Flex, Form, Switch, Tabs, Typography } from 'antd';
import { SectionCard } from '../../../shared/ui/SectionCard';
import { StatusBadge } from '../../../shared/ui/StatusBadge';
import { useLayoutStore } from '../../../store/layoutStore';
import { useLanguage } from '../../../contexts/LanguageContext';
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
  const { t } = useLanguage();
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
        <Text strong style={{ fontSize: 15, whiteSpace: 'nowrap' }}>{t('pump.title')}</Text>
        <StatusBadge variant="neutral" text={t('pump.workflowsBadge', { count: wfCount })} dot={false} />
        <StatusBadge variant="neutral" text={t('pump.startsBadge', { count: totalStarts })} dot={false} />
      </Flex>,
    );
    return () => setHeaderLeft(null);
  }, [setHeaderLeft, wfCount, totalStarts, t]);

  useEffect(() => {
    setHeaderRight(
      <Switch
        checked={pumpEnabled}
        loading={busy === 'toggle'}
        onChange={(checked) => void toggleEnabled(checked)}
        checkedChildren={t('pump.on')}
        unCheckedChildren={t('pump.off')}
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
          label: t('pump.monitor'),
          children: (
            <Flex vertical gap={12} className="full-height-column">
              <PumpStatusBanner state={state} pumpEnabled={pumpEnabled} nextTick={nextTick} />
              <PumpMetrics state={state} />
              <SectionCard
                title={t('pump.pumpedWorkflows', { count: wfCount })}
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
          label: `${t('pump.eventLog')}${state?.events.length ? ` (${state.events.length})` : ''}`,
          children: (
            <SectionCard
              title={t('pump.eventLog')}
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
          label: t('pump.settingsTab'),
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
