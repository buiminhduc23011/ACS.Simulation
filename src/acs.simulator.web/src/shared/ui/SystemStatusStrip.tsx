import React, { useEffect, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { Flex, Tooltip, Typography } from 'antd';
import {
  ApiOutlined, CloudServerOutlined, SyncOutlined, WarningOutlined, ReloadOutlined,
} from '@ant-design/icons';
import { useShallow } from 'zustand/react/shallow';
import { useFleetStore } from '../../store/fleetStore';
import { useLanguage } from '../../contexts/LanguageContext';
import { pumpApi } from '../../features/pump/api/pumpApi';
import type { IPumpSnapshot } from '../../types/pump';

const { Text } = Typography;

/** Thanh trạng thái toàn cục: fleet online/error + ACS reachability + pump. */
export const SystemStatusStrip: React.FC = () => {
  const navigate = useNavigate();
  const { t } = useLanguage();
  const agvs = useFleetStore(useShallow((s) => Object.values(s.agvs)));
  const [pump, setPump] = useState<IPumpSnapshot | null>(null);
  const [refreshing, setRefreshing] = useState(false);
  const [updatedAt, setUpdatedAt] = useState<Date | null>(null);

  const loadPump = React.useCallback(async () => {
    setRefreshing(true);
    try {
      setPump(await pumpApi.fetchState());
      setUpdatedAt(new Date());
    } finally {
      setRefreshing(false);
    }
  }, []);

  useEffect(() => {
    void loadPump();
    const timer = setInterval(() => { void loadPump(); }, 5000);
    return () => clearInterval(timer);
  }, [loadPump]);

  const total = agvs.length;
  const online = agvs.filter((a) => a.isConnected).length;
  const driving = agvs.filter((a) => a.status === 'DRIVING').length;
  const errors = agvs.filter((a) => a.status === 'ERROR').length;
  const acsOnline = pump?.acsReachable === true;
  const pumpOn = pump?.enabled === true;

  return (
    <div className="system-status-strip" role="status" aria-label={t('status.fleet')}>
      <Flex align="center" gap={16} wrap>
        <span className="live-dot" title={t('status.liveTitle')} aria-hidden="true" />
        <Tooltip title="Open Fleet">
          <button type="button" className="status-strip-item" onClick={() => navigate('/fleet')}>
            <CloudServerOutlined />
            <Text style={{ fontSize: 12 }}>{t('status.fleet')}</Text>
            <span className={errors > 0 ? 'strip-pill error' : 'strip-pill success'}>
              {online}/{total} {t('status.onlineSuffix')}
            </span>
            <span className="strip-muted numeric">{driving} {t('status.drivingSuffix')}</span>
          </button>
        </Tooltip>
        {errors > 0 && (
          <button type="button" className="status-strip-item" onClick={() => navigate('/fleet?status=error')}>
            <WarningOutlined style={{ color: 'var(--error-color)' }} />
            <span className="strip-pill error">{errors} {errors > 1 ? t('status.errorPlural') : t('status.errorSingular')}</span>
          </button>
        )}
        <Tooltip title={pump?.acsVersion ? `ACS version ${pump.acsVersion}` : 'Open Workflow Pump'}>
          <button type="button" className="status-strip-item" onClick={() => navigate('/pump')}>
            <ApiOutlined />
            <Text style={{ fontSize: 12 }}>ACS</Text>
            <span className={`strip-pill ${acsOnline ? 'success' : pump ? 'error' : 'neutral'}`}>
              {pump ? (acsOnline ? t('status.acsReachable') : t('status.acsUnreachable')) : t('status.unknown')}
            </span>
            {pump?.acsVersion && <span className="strip-muted">v{pump.acsVersion}</span>}
          </button>
        </Tooltip>
        <button type="button" className="status-strip-item" onClick={() => navigate('/pump')}>
          <SyncOutlined spin={pumpOn} />
          <Text style={{ fontSize: 12 }}>{t('pump.title')}</Text>
          <span className={`strip-pill ${pumpOn ? 'info' : 'neutral'}`}>
            {pumpOn ? `${t('pump.on')} ${pump.runningCount}/${pump.targetRunning}` : t('pump.off')}
          </span>
          {pump?.authError && <span className="strip-pill error">{t('status.authError')}</span>}
          {pump?.backoffDelayMs ? <span className="strip-muted">{t('status.backoff')} {(pump.backoffDelayMs / 1000).toFixed(1)}s</span> : null}
        </button>
      </Flex>
      <Flex align="center" gap={8}>
        {updatedAt && (
          <span className="strip-muted numeric">
            {t('status.updated')} {updatedAt.toLocaleTimeString([], { hour12: false })}
          </span>
        )}
        <Tooltip title={t('status.refresh')}>
          <button type="button" aria-label={t('status.refresh')} className="status-strip-refresh" onClick={() => void loadPump()} disabled={refreshing}>
            <ReloadOutlined spin={refreshing} />
          </button>
        </Tooltip>
      </Flex>
    </div>
  );
};
