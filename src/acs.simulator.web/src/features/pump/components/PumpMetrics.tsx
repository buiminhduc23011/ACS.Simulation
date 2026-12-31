import React from 'react';
import { Typography } from 'antd';
import { StatusBadge } from '../../../shared/ui/StatusBadge';
import { useLanguage } from '../../../contexts/LanguageContext';
import type { IPumpSnapshot } from '../../../types/pump';

const { Text } = Typography;

interface Props { state: IPumpSnapshot | null; }

/** Compact metrics: Target / Running / Active / Errors (+ request rate). */
export const PumpMetrics: React.FC<Props> = ({ state }) => {
  const { t } = useLanguage();
  const target = state?.targetRunning ?? 0;
  const running = state?.runningCount ?? 0;
  const active = state?.activeTransactions ?? 0;
  const errors = state?.errorsLastMinute ?? 0;
  const requests = state?.requestsLastMinute ?? 0;
  const valueVariant = running > target ? 'error' : running === target && target > 0 ? 'success' : 'info';
  return (
    <div className="metric-grid pump-metrics">
      <div className="metric-tile">
        <div className="stat-title">{t('pump.metricTarget')}</div>
        <Text className="metric-value">{target}</Text>
      </div>
      <div className="metric-tile">
        <div className="stat-title">{t('pump.metricRunning')}</div>
        <div className="metric-inline">
          <Text className="metric-value">{running}</Text>
          <StatusBadge variant={valueVariant} text={running === target ? t('pump.onTarget') : running > target ? t('pump.over') : t('pump.under')} dot={false} />
        </div>
      </div>
      <div className="metric-tile">
        <div className="stat-title">{t('pump.metricActiveTx')}</div>
        <Text className="metric-value">{active}</Text>
      </div>
      <div className="metric-tile">
        <div className="stat-title">{t('pump.metricErrorsMin')}</div>
        <Text className="metric-value" style={{ color: errors > 0 ? 'var(--error-color)' : undefined }}>{errors}</Text>
      </div>
      <div className="metric-tile">
        <div className="stat-title">{t('pump.metricRequestsMin')}</div>
        <Text className="metric-value">{requests}</Text>
        <Text type="secondary" style={{ fontSize: 11 }}>
          {state?.maxRequestsPerSecond ? t('pump.concurrent', { rate: state.maxRequestsPerSecond, count: state.maxConcurrentRequests ?? 4 }) : '—'}
        </Text>
      </div>
    </div>
  );
};
