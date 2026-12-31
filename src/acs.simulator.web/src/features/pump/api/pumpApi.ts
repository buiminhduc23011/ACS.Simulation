import apiClient from '../../../infrastructure/api/apiClient';
import { ENDPOINTS } from '../../../infrastructure/api/endpoints';
import type { IPumpConfigRequest, IPumpSnapshot, IWorkflowSummary } from '../../../types/pump';

/** API workflow pump trên ACS integration API (không chứa toast/UI). */
export const pumpApi = {
  async fetchState(): Promise<IPumpSnapshot | null> {
    try {
      const res = await apiClient.get<IPumpSnapshot>(ENDPOINTS.pump.state);
      return res.data;
    } catch {
      return null;
    }
  },
  async saveConfig(req: IPumpConfigRequest): Promise<IPumpSnapshot> {
    const res = await apiClient.put<IPumpSnapshot>(ENDPOINTS.pump.config, req);
    return res.data;
  },
  async setEnabled(enabled: boolean): Promise<IPumpSnapshot> {
    const res = await apiClient.post<IPumpSnapshot>(ENDPOINTS.pump.enabled, { enabled });
    return res.data;
  },
  async loadWorkflows(): Promise<IWorkflowSummary[]> {
    const res = await apiClient.get<IWorkflowSummary[]>(ENDPOINTS.pump.workflows);
    return res.data;
  },
  async cancelTransaction(txId: number): Promise<void> {
    await apiClient.post(ENDPOINTS.pump.cancelTx(txId));
  },
};
