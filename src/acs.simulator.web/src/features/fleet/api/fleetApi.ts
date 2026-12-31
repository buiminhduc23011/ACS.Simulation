import apiClient from '../../../infrastructure/api/apiClient';
import { ENDPOINTS } from '../../../infrastructure/api/endpoints';
import type {
  ISimAgv, ICreateAgvRequest, IBulkCreateRequest, IBulkCreateResult, IFleetConformanceFinding,
} from '../../../types/agv';

/** Các API thao tác ở cấp fleet; không chứa toast/UI state. */
export const fleetApi = {
  async fetchFleet(): Promise<ISimAgv[]> {
    const res = await apiClient.get<ISimAgv[]>(ENDPOINTS.agvs.list);
    return res.data;
  },
  async fetchConformanceFindings(agvId?: string): Promise<IFleetConformanceFinding[]> {
    const res = await apiClient.get<IFleetConformanceFinding[]>(
      ENDPOINTS.conformance.findings,
      agvId ? { params: { agvId } } : undefined,
    );
    return res.data ?? [];
  },
  async createAgv(req: ICreateAgvRequest): Promise<void> {
    await apiClient.post(ENDPOINTS.agvs.create, req);
  },
  async updateAgv(id: string, req: ICreateAgvRequest): Promise<void> {
    await apiClient.put(ENDPOINTS.agvs.update(id), req);
  },
  async deleteAgv(id: string): Promise<void> {
    await apiClient.delete(ENDPOINTS.agvs.delete(id));
  },
  async startAgv(id: string): Promise<void> {
    await apiClient.post(ENDPOINTS.agvs.start(id));
  },
  async stopAgv(id: string): Promise<void> {
    await apiClient.post(ENDPOINTS.agvs.stop(id));
  },
  async bulkCreate(req: IBulkCreateRequest): Promise<IBulkCreateResult> {
    const res = await apiClient.post<IBulkCreateResult>(ENDPOINTS.fleet.bulkCreate, req);
    return res.data;
  },
  async startMany(ids?: string[]) {
    const res = await apiClient.post<{ started: number; total: number }>(
      ENDPOINTS.fleet.bulkStart, ids?.length ? { ids } : undefined);
    return res.data;
  },
  async stopMany(ids?: string[]) {
    const res = await apiClient.post<{ stopped: number }>(
      ENDPOINTS.fleet.bulkStop, ids?.length ? { ids } : undefined);
    return res.data;
  },
  async deleteMany(ids?: string[]) {
    const res = await apiClient.post<{ deleted: number }>(
      ENDPOINTS.fleet.bulkDelete, ids?.length ? { ids } : undefined);
    return res.data;
  },
  async importAgvs(reqs: ICreateAgvRequest[]) {
    const created: string[] = [];
    const failed: { serial: string; message: string }[] = [];
    for (const req of reqs) {
      try {
        await apiClient.post(ENDPOINTS.agvs.create, req);
        created.push(req.serialNumber);
      } catch (err: unknown) {
        const msg = (err as { response?: { data?: { message?: string } } })?.response?.data?.message;
        failed.push({ serial: req.serialNumber, message: msg ?? 'request failed' });
      }
    }
    return { created, failed };
  },
  async refillBatteryMany(ids?: string[], level?: number) {
    const res = await apiClient.post<{ updated: number; level: number }>(
      ENDPOINTS.fleet.bulkBattery, { ids: ids?.length ? ids : undefined, level: level ?? 100 });
    return res.data;
  },
  async liftMany(ids?: string[]) {
    const res = await apiClient.post<{ lifted: number; total: number }>(
      ENDPOINTS.fleet.bulkLift, ids?.length ? { ids } : undefined);
    return res.data;
  },
  async lowerMany(ids?: string[]) {
    const res = await apiClient.post<{ lowered: number; total: number }>(
      ENDPOINTS.fleet.bulkLower, ids?.length ? { ids } : undefined);
    return res.data;
  },
  async applyMotion(ids: string[] | undefined, maxSpeed: number, acceleration: number, deceleration: number) {
    const res = await apiClient.post<{ updated: number; total: number }>(
      ENDPOINTS.fleet.bulkMotionConfig, { ids: ids?.length ? ids : undefined, maxSpeed, acceleration, deceleration });
    return res.data;
  },
  async applyActions(ids: string[] | undefined, liftDurationMs: number, lowerDurationMs: number, genericActionDurationMs: number, loadStateDelayMs: number) {
    const res = await apiClient.post<{ updated: number; total: number }>(
      ENDPOINTS.fleet.bulkActionsConfig, { ids: ids?.length ? ids : undefined, liftDurationMs, lowerDurationMs, genericActionDurationMs, loadStateDelayMs });
    return res.data;
  },
  async applyBatteryConfig(ids: string[] | undefined, fullChargeHours: number) {
    const res = await apiClient.post<{ updated: number; total: number }>(
      ENDPOINTS.fleet.bulkBatteryConfig, { ids: ids?.length ? ids : undefined, fullChargeHours });
    return res.data;
  },
  async applyBatteryDrain(ids: string[] | undefined, continuousOperatingHours: number) {
    const res = await apiClient.post<{ updated: number; total: number }>(
      ENDPOINTS.fleet.bulkBatteryDrainConfig, { ids: ids?.length ? ids : undefined, continuousOperatingHours });
    return res.data;
  },
};
