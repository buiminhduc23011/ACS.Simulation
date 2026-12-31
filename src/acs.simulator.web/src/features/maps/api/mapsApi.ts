import apiClient from '../../../infrastructure/api/apiClient';
import { ENDPOINTS } from '../../../infrastructure/api/endpoints';
import type { ISimMapInfo, ISimMapGraph } from '../../../types/agv';

/** Read-only map graph API cho Live Map Monitor. */
export const mapsApi = {
  async fetchMaps(): Promise<ISimMapInfo[]> {
    const res = await apiClient.get<ISimMapInfo[]>(ENDPOINTS.maps.list);
    return res.data ?? [];
  },
  async fetchGraph(mapId: string): Promise<ISimMapGraph> {
    const res = await apiClient.get<ISimMapGraph>(ENDPOINTS.maps.graph(mapId));
    return res.data;
  },
  async reloadMaps(): Promise<{ loaded: number; error?: string | null; maps: ISimMapInfo[] }> {
    const res = await apiClient.post<{ loaded: number; error?: string | null; maps: ISimMapInfo[] }>(ENDPOINTS.maps.reload);
    return res.data;
  },
};
