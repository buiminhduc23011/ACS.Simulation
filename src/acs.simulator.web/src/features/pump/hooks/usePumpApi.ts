import { useCallback } from 'react';
import { message } from 'antd';
import type { IPumpConfigRequest, IPumpSnapshot, IWorkflowSummary } from '../../../types/pump';
import { pumpApi } from '../api/pumpApi';

/** Facade hook cho Pump: gọi API module và giữ toast ở UI layer. */
export function usePumpApi() {
  const fetchState = useCallback((): Promise<IPumpSnapshot | null> => pumpApi.fetchState(), []);
  const saveConfig = useCallback((req: IPumpConfigRequest): Promise<IPumpSnapshot> => pumpApi.saveConfig(req), []);
  const setEnabled = useCallback((enabled: boolean): Promise<IPumpSnapshot> => pumpApi.setEnabled(enabled), []);
  const loadWorkflows = useCallback((): Promise<IWorkflowSummary[]> => pumpApi.loadWorkflows(), []);

  const cancelTransaction = useCallback(async (txId: number) => {
    await pumpApi.cancelTransaction(txId);
    message.success(`Cancel requested for tx ${txId}`);
  }, []);

  return { fetchState, saveConfig, setEnabled, loadWorkflows, cancelTransaction };
}
