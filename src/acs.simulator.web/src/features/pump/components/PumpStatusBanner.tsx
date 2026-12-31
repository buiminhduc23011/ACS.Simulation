import React from 'react';
import { Flex, Progress, Typography } from 'antd';
import { SyncOutlined } from '@ant-design/icons';
import { SectionCard } from '../../../shared/ui/SectionCard';
import { StatusBadge } from '../../../shared/ui/StatusBadge';
import type { IPumpSnapshot } from '../../../types/pump';

const { Text } = Typography;

interface Props {
  state: IPumpSnapshot | null;
  pumpEnabled: boolean;
  nextTick: { remainSec: number; pct: number } | null;
}

/** Health banner: ACS/key/backoff/auth + countdown tới tick kế. */
export const PumpStatusBanner: React.FC<Props> = ({ state, pumpEnabled, nextTick }) => {
  const acsOnline = state?.acsReachable === true;
  const targetRunning = state?.targetRunning ?? 0;
  return (
    <SectionCard uiVariant="compact">
      <Flex vertical gap={8}>
        <Flex align="center" gap={10} wrap>
          <SyncOutlined spin={pumpEnabled} style={{ color: pumpEnabled ? 'var(--primary-color)' : 'var(--text-quaternary)' }} />
          <StatusBadge
            variant={!state ? 'neutral' : acsOnline ? 'success' : 'error'}
            text={!state ? 'ACS unknown' : acsOnline ? `ACS online${state.acsVersion ? ` v${state.acsVersion}` : ''}` : 'ACS unreachable'}
          />
          <StatusBadge
            variant={state?.hasApiKey ? 'success' : 'error'}
            text={state?.hasApiKey ? `Key: ${state.keySource || 'set'}` : 'Key missing'}
            dot={false}
          />
          {state?.backoffDelayMs ? (
            <StatusBadge variant="warning" text={`Backoff ${(state.backoffDelayMs / 1000).toFixed(1)}s`} />
          ) : null}
          {state?.rateWarning && <StatusBadge variant="error" text="Rate warning" />}
          <Text style={{ fontSize: 12, color: 'var(--text-secondary)', flexShrink: 0 }}>
            {pumpEnabled
              ? nextTick
                ? `Next tick in ${nextTick.remainSec}s — each tx polls at most once / ${state?.intervalSeconds ?? 1}s (+jitter); max 1 workflow start per tick`
                : 'Scheduling next tick…'
              : `Pump OFF — when enabled, keeps up to ${targetRunning} transactions running; each tx polls at most once / ${state?.intervalSeconds ?? 15}s`}
          </Text>
          <Progress
            percent={pumpEnabled ? nextTick?.pct ?? 0 : 0}
            showInfo={false}
            size="small"
            strokeColor={{ from: '#2563EB', to: '#22D3EE' }}
            style={{ margin: 0, flex: 1, minWidth: 140 }}
          />
        </Flex>
        {state?.authError && (
          <Flex align="center" gap={8} wrap>
            <StatusBadge variant="error" text="Auth stopped" dot={false} />
            <Text type="danger" style={{ fontSize: 12 }}>
              Pump stopped: invalid API key/config — update key to resume.
              {` ${state.authError}${state.keySource ? ` (key source: ${state.keySource})` : ''}`}
            </Text>
          </Flex>
        )}
      </Flex>
    </SectionCard>
  );
};
