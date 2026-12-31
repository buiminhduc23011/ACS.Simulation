import apiClient from '../../../infrastructure/api/apiClient';
import { ENDPOINTS } from '../../../infrastructure/api/endpoints';
import type { IConformanceIncident, IFleetConformanceFinding } from '../../../types/agv';

export interface ConformanceQuery {
  agvId?: string;
  ruleId?: string;
  severity?: string;
  limit?: number;
}

/** API lịch sử vi phạm VDA5050 cấp fleet. */
export const conformanceApi = {
  async fetchFindings(query?: ConformanceQuery): Promise<IFleetConformanceFinding[]> {
    const res = await apiClient.get<IFleetConformanceFinding[]>(
      ENDPOINTS.conformance.findings,
      { params: query },
    );
    return res.data ?? [];
  },
  async fetchIncident(incidentId: string): Promise<IConformanceIncident> {
    const res = await apiClient.get<IConformanceIncident>(ENDPOINTS.conformance.incident(incidentId));
    return res.data;
  },
  async clearFindings(): Promise<void> {
    await apiClient.delete(ENDPOINTS.conformance.findings);
  },
};
