import React from 'react';
import { Flex, Progress, Typography } from 'antd';
import { SyncOutlined } from '@ant-design/icons';
import { SectionCard } from '../../../shared/ui/SectionCard';
import { StatusBadge } from '../../../shared/ui/StatusBadge';
import type { IPumpSnapshot } from '../../../types/pump';
import { useLanguage } from '../../../contexts/LanguageContext';

const { Text } = Typography;

interface Props {
  state: IPumpSnapshot | null;
  pumpEnabled: boolean;
  nextTick: { remainSec: number; pct: number } | null;
}

/** Health banner: ACS/key/backoff/auth + countdown tới tick kế. */
export const PumpStatusBanner: React.FC<Props> = ({ state, pumpEnabled, nextTick }) => {
  const { t } = useLanguage();
  const acsOnline = state?.acsReachable === true;
  const targetRunning = state?.targetRunning ?? 0;
  return (
    <SectionCard uiVariant="compact">
      <Flex vertical gap={8}>
        <Flex align="center" gap={10} wrap>
          <SyncOutlined spin={pumpEnabled} style={{ color: pumpEnabled ? 'var(--primary-color)' : 'var(--text-quaternary)' }} />
          <StatusBadge
            variant={!state ? 'neutral' : acsOnline ? 'success' : 'error'}
            text={!state ? t('pump.acsUnknown') : acsOnline ? `${t('pump.acsOnline')}${state.acsVersion ? ` v${state.acsVersion}` : ''}` : t('status.acsUnreachable')}
          />
          <StatusBadge
            variant={state?.hasApiKey ? 'success' : 'error'}
            text={state?.hasApiKey ? t('pump.keySet', { source: state.keySource || 'set' }) : t('pump.keyMissing')}
            dot={false}
          />
          {state?.backoffDelayMs ? (
            <StatusBadge variant="warning" text={`${t('status.backoff')} ${(state.backoffDelayMs / 1000).toFixed(1)}s`} />
          ) : null}
          {state?.rateWarning && <StatusBadge variant="error" text={t('pump.rateWarning')} />}
          <Text style={{ fontSize: 12, color: 'var(--text-secondary)', flexShrink: 0 }}>
            {pumpEnabled
              ? nextTick
                ? t('pump.nextTick', { sec: nextTick.remainSec, interval: state?.intervalSeconds ?? 1 })
                : t('pump.scheduling')
              : t('pump.offNote', { target: targetRunning, interval: state?.intervalSeconds ?? 15 })}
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
            <StatusBadge variant="error" text={t('pump.authStopped')} dot={false} />
            <Text type="danger" style={{ fontSize: 12 }}>
              {t('pump.authStoppedNote')}
              {` ${state.authError}${state.keySource ? ` (key source: ${state.keySource})` : ''}`}
            </Text>
          </Flex>
        )}
      </Flex>
    </SectionCard>
  );
};
