import apiClient from '../../../infrastructure/api/apiClient';
import { ENDPOINTS } from '../../../infrastructure/api/endpoints';

export interface ISimulatorConfigResponse {
  mqtt: { host: string; port: number };
  acsApi: { baseUrl: string };
  collisionBlockingEnabled?: boolean;
}

/** API cấu hình chung simulator (MQTT broker, ACS API). */
export const configApi = {
  async get(): Promise<ISimulatorConfigResponse> {
    const res = await apiClient.get<ISimulatorConfigResponse>(ENDPOINTS.config.get);
    return res.data;
  },
  async setMqtt(host: string, port: number): Promise<void> {
    await apiClient.put(ENDPOINTS.config.updateMqtt, { host, port });
  },
  async setAcsApi(baseUrl: string): Promise<void> {
    await apiClient.put(ENDPOINTS.config.updateAcsApi, { baseUrl });
  },
  async setCollisionBlocking(enabled: boolean): Promise<void> {
    await apiClient.put(ENDPOINTS.config.updateCollisionBlocking, { enabled });
  },
};
