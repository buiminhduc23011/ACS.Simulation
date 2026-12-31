import apiClient from '../../../infrastructure/api/apiClient';
import { ENDPOINTS } from '../../../infrastructure/api/endpoints';
import type { IInboundMqttMessage, ISimMapNode } from '../../../types/agv';

/** API điều khiển một AGV; tách khỏi React hook để tái sử dụng dễ hơn. */
export const controlApi = {
  async setPosition(id: string, x: number, y: number, theta: number, mapId: string): Promise<void> {
    await apiClient.post(ENDPOINTS.control.position(id), { x, y, theta, mapId });
  },
  async setBattery(id: string, level: number): Promise<void> {
    await apiClient.post(ENDPOINTS.control.battery(id), { level });
  },
  async setBatteryConfig(id: string, fullChargeHours: number): Promise<void> {
    await apiClient.post(ENDPOINTS.control.batteryConfig(id), { fullChargeHours });
  },
  async setBatteryDrainConfig(id: string, continuousOperatingHours: number): Promise<void> {
    await apiClient.post(ENDPOINTS.control.batteryDrainConfig(id), { continuousOperatingHours });
  },
  async setSpeed(id: string, speed: number): Promise<void> {
    await apiClient.post(ENDPOINTS.control.speed(id), { speed });
  },
  async setMotionConfig(id: string, maxSpeed: number, acceleration: number, deceleration: number): Promise<void> {
    await apiClient.post(ENDPOINTS.control.motionConfig(id), { maxSpeed, acceleration, deceleration });
  },
  async setActionsConfig(id: string, liftDurationMs: number, lowerDurationMs: number, genericActionDurationMs: number, loadStateDelayMs: number): Promise<void> {
    await apiClient.post(ENDPOINTS.control.actionsConfig(id), { liftDurationMs, lowerDurationMs, genericActionDurationMs, loadStateDelayMs });
  },
  async addError(id: string, errorType: string, errorDescription: string, errorLevel: string): Promise<void> {
    await apiClient.post(ENDPOINTS.control.addError(id), { errorType, description: errorDescription, errorLevel });
  },
  async clearErrors(id: string): Promise<void> {
    await apiClient.delete(ENDPOINTS.control.clearErrors(id));
  },
  async injectTemplate(id: string, templateName: string): Promise<void> {
    await apiClient.post(ENDPOINTS.control.injectTemplate(id), { templateName });
  },
  async lift(id: string): Promise<void> {
    await apiClient.post(ENDPOINTS.control.lift(id));
  },
  async lower(id: string): Promise<void> {
    await apiClient.post(ENDPOINTS.control.lower(id));
  },
  async clearLoads(id: string): Promise<{ cleared: number }> {
    const res = await apiClient.delete<{ cleared: number }>(ENDPOINTS.control.clearLoads(id));
    return res.data;
  },
  async disconnect(id: string, durationMs = 30000): Promise<void> {
    await apiClient.post(ENDPOINTS.control.disconnect(id), { durationMs });
  },
  async setOperatingMode(id: string, mode: string): Promise<void> {
    await apiClient.post(ENDPOINTS.control.operatingMode(id), { mode });
  },
  async clearOrderState(id: string): Promise<void> {
    await apiClient.post(ENDPOINTS.control.clearOrder(id));
  },
  async setActionHold(id: string, enabled: boolean): Promise<void> {
    await apiClient.post(ENDPOINTS.control.actionHold(id), { enabled });
  },
  async setOrderEchoDelay(id: string, delaySeconds: number): Promise<void> {
    await apiClient.post(ENDPOINTS.control.orderEchoDelay(id), { delaySeconds });
  },
  async fetchInboundMessages(id: string): Promise<IInboundMqttMessage[]> {
    const res = await apiClient.get<IInboundMqttMessage[]>(ENDPOINTS.control.inboundMessages(id));
    return res.data;
  },
  async fetchOutboundState(id: string): Promise<Record<string, unknown> | null> {
    try {
      const res = await apiClient.get(ENDPOINTS.control.statePayload(id));
      return res.data;
    } catch {
      return null;
    }
  },
  async fetchMapNodes(): Promise<{ mapId: string; mapName: string; nodes: ISimMapNode[] }[]> {
    const maps = (await apiClient.get<{ mapId: string; mapName?: string }[]>(ENDPOINTS.maps.list)).data ?? [];
    return Promise.all(maps.map(async (m) => ({
      mapId: m.mapId,
      mapName: m.mapName || m.mapId,
      nodes: (await apiClient.get<ISimMapNode[]>(ENDPOINTS.maps.nodes(m.mapId))).data ?? [],
    })));
  },
};
