import { useCallback, useEffect, useRef, useState } from 'react';
import { message } from 'antd';
import { usePumpApi } from './usePumpApi';
import { getApiErrorMessage } from '../../../infrastructure/api/errors';
import type { IPumpConfigRequest, IPumpSnapshot, IWorkflowSummary } from '../../../types/pump';

const POLL_MS = 3000;

/** State/poll/actions cho PumpPage; UI components chỉ nhận props. */
export function usePumpMonitor() {
  const { fetchState, saveConfig, setEnabled, loadWorkflows, cancelTransaction } = usePumpApi();
  const [state, setState] = useState<IPumpSnapshot | null>(null);
  const [workflows, setWorkflows] = useState<IWorkflowSummary[]>([]);
  const [selectedWfIds, setSelectedWfIds] = useState<number[]>([]);
  const [busy, setBusy] = useState<string | null>(null);
  const [tick, setTick] = useState(0);
  const serverOffsetRef = useRef(0);

  const refresh = useCallback(async () => {
    const snap = await fetchState();
    if (!snap) return;
    serverOffsetRef.current = new Date(snap.serverTimeUtc).getTime() - Date.now();
    setState(snap);
    if (document.activeElement?.tagName !== 'INPUT') {
      setSelectedWfIds(snap.workflowIds);
    }
  }, [fetchState]);

  useEffect(() => {
    void refresh();
    const poll = setInterval(() => { void refresh(); }, POLL_MS);
    const clock = setInterval(() => setTick((t) => t + 1), 500);
    return () => { clearInterval(poll); clearInterval(clock); };
  }, [refresh]);

  const loadWorkflowsFromAcs = useCallback(async () => {
    setBusy('loadWf');
    try {
      setWorkflows(await loadWorkflows());
      message.success('Workflows loaded from ACS');
    } catch (err) {
      message.error(getApiErrorMessage(err, 'Could not reach ACS'));
    } finally {
      setBusy(null);
    }
  }, [loadWorkflows]);

  const toggleEnabled = useCallback(async (enabled: boolean) => {
    setBusy('toggle');
    try {
      setState(await setEnabled(enabled));
    } catch (err) {
      message.error(getApiErrorMessage(err, 'Pump toggle failed'));
    } finally {
      setBusy(null);
    }
  }, [setEnabled]);

  const saveConfigValues = useCallback(async (values: {
    baseUrl?: string; apiKey?: string; intervalSeconds?: number; targetRunning?: number;
  }): Promise<boolean> => {
    setBusy('cfg');
    try {
      const req: IPumpConfigRequest = {
        baseUrl: (values.baseUrl ?? '').trim() || undefined,
        apiKey: (values.apiKey ?? '').trim() || undefined,
        intervalSeconds: values.intervalSeconds,
        targetRunning: values.targetRunning,
      };
      setState(await saveConfig(req));
      message.success('Pump config saved');
      return true;
    } catch (err) {
      message.error(getApiErrorMessage(err, 'Save failed'));
      return false;
    } finally {
      setBusy(null);
    }
  }, [saveConfig]);

  const saveWorkflowIds = useCallback(async (ids: number[]) => {
    setSelectedWfIds(ids);
    try {
      setState(await saveConfig({ workflowIds: ids }));
    } catch (err) {
      message.error(getApiErrorMessage(err, 'Save workflow list failed'));
    }
  }, [saveConfig]);

  const cancelTx = useCallback(async (txId: number) => {
    setBusy(`cancel_${txId}`);
    try {
      await cancelTransaction(txId);
      await refresh();
    } catch (err) {
      message.error(getApiErrorMessage(err, 'Cancel failed'));
    } finally {
      setBusy(null);
    }
  }, [cancelTransaction, refresh]);

  return {
    state, workflows, selectedWfIds, busy, tick, serverOffsetRef,
    refresh, loadWorkflowsFromAcs, toggleEnabled, saveConfigValues, saveWorkflowIds, cancelTx,
  };
}
