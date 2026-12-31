import React, { useEffect, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { Flex, Tooltip, Typography } from 'antd';
import {
  ApiOutlined, CloudServerOutlined, SyncOutlined, WarningOutlined, ReloadOutlined,
} from '@ant-design/icons';
import { useShallow } from 'zustand/react/shallow';
import { useFleetStore } from '../../store/fleetStore';
import { pumpApi } from '../../features/pump/api/pumpApi';
import type { IPumpSnapshot } from '../../types/pump';

const { Text } = Typography;

/** Thanh trạng thái toàn cục: fleet online/error + ACS reachability + pump. */
export const SystemStatusStrip: React.FC = () => {
  const navigate = useNavigate();
  const agvs = useFleetStore(useShallow((s) => Object.values(s.agvs)));
  const [pump, setPump] = useState<IPumpSnapshot | null>(null);
  const [refreshing, setRefreshing] = useState(false);

  const loadPump = React.useCallback(async () => {
    setRefreshing(true);
    try {
      setPump(await pumpApi.fetchState());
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
    <div className="system-status-strip">
      <Flex align="center" gap={16} wrap>
        <Tooltip title="Open Fleet">
          <button type="button" className="status-strip-item" onClick={() => navigate('/fleet')}>
            <CloudServerOutlined />
            <Text style={{ fontSize: 12 }}>Fleet</Text>
            <span className={errors > 0 ? 'strip-pill error' : 'strip-pill success'}>
              {online}/{total} online
            </span>
            <span className="strip-muted">{driving} driving</span>
          </button>
        </Tooltip>
        {errors > 0 && (
          <button type="button" className="status-strip-item" onClick={() => navigate('/fleet?status=error')}>
            <WarningOutlined style={{ color: 'var(--error-color)' }} />
            <span className="strip-pill error">{errors} error{errors > 1 ? 's' : ''}</span>
          </button>
        )}
        <Tooltip title={pump?.acsVersion ? `ACS version ${pump.acsVersion}` : 'Open Workflow Pump'}>
          <button type="button" className="status-strip-item" onClick={() => navigate('/pump')}>
            <ApiOutlined />
            <Text style={{ fontSize: 12 }}>ACS</Text>
            <span className={`strip-pill ${acsOnline ? 'success' : pump ? 'error' : 'neutral'}`}>
              {pump ? (acsOnline ? 'reachable' : 'unreachable') : 'unknown'}
            </span>
            {pump?.acsVersion && <span className="strip-muted">v{pump.acsVersion}</span>}
          </button>
        </Tooltip>
        <button type="button" className="status-strip-item" onClick={() => navigate('/pump')}>
          <SyncOutlined spin={pumpOn} />
          <Text style={{ fontSize: 12 }}>Pump</Text>
          <span className={`strip-pill ${pumpOn ? 'info' : 'neutral'}`}>
            {pumpOn ? `ON ${pump.runningCount}/${pump.targetRunning}` : 'OFF'}
          </span>
          {pump?.authError && <span className="strip-pill error">auth error</span>}
          {pump?.backoffDelayMs ? <span className="strip-muted">backoff {(pump.backoffDelayMs / 1000).toFixed(1)}s</span> : null}
        </button>
      </Flex>
      <Tooltip title="Refresh system status">
        <button type="button" className="status-strip-refresh" onClick={() => void loadPump()} disabled={refreshing}>
          <ReloadOutlined spin={refreshing} />
        </button>
      </Tooltip>
    </div>
  );
};
