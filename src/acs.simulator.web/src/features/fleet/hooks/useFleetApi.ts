import { useCallback } from 'react';
import { message } from 'antd';
import { useFleetStore } from '../../../store/fleetStore';
import type { ICreateAgvRequest, IInboundMqttMessage, ISimMapNode } from '../../../types/agv';
import { fleetApi } from '../api/fleetApi';
import { controlApi } from '../api/controlApi';

/** Facade hook cho Fleet/Control: gọi API module và đồng bộ fleet store + toast. */
export function useFleetApi() {
  const { setFleet, removeAgv } = useFleetStore();

  const fetchFleet = useCallback(async () => {
    setFleet(await fleetApi.fetchFleet());
  }, [setFleet]);

  const createAgv = useCallback(async (req: ICreateAgvRequest) => {
    await fleetApi.createAgv(req);
    message.success(`AGV ${req.serialNumber} created`);
    await fetchFleet();
  }, [fetchFleet]);

  const updateAgv = useCallback(async (id: string, req: ICreateAgvRequest) => {
    await fleetApi.updateAgv(id, req);
    message.success(`AGV ${req.serialNumber} updated`);
    await fetchFleet();
  }, [fetchFleet]);

  const deleteAgv = useCallback(async (id: string) => {
    await fleetApi.deleteAgv(id);
    removeAgv(id);
    message.success(`AGV ${id} deleted`);
  }, [removeAgv]);

  const startAgv = useCallback(async (id: string) => {
    await fleetApi.startAgv(id);
    message.success(`AGV ${id} started`);
  }, []);

  const stopAgv = useCallback(async (id: string) => {
    await fleetApi.stopAgv(id);
    message.success(`AGV ${id} stopped`);
  }, []);

  const setPosition = useCallback((id: string, x: number, y: number, theta: number, mapId: string) =>
    controlApi.setPosition(id, x, y, theta, mapId), []);

  const setBattery = useCallback((id: string, batteryLevel: number, _charging: boolean) =>
    controlApi.setBattery(id, batteryLevel), []);

  const setBatteryConfig = useCallback(async (id: string, fullChargeHours: number) => {
    await controlApi.setBatteryConfig(id, fullChargeHours);
    message.success(`AGV ${id} full charge time set to ${fullChargeHours}h`);
    await fetchFleet();
  }, [fetchFleet]);

  const setBatteryDrainConfig = useCallback(async (id: string, continuousOperatingHours: number) => {
    await controlApi.setBatteryDrainConfig(id, continuousOperatingHours);
    message.success(`AGV ${id} continuous runtime set to ${continuousOperatingHours}h`);
    await fetchFleet();
  }, [fetchFleet]);

  const setSpeed = useCallback((id: string, speed: number) => controlApi.setSpeed(id, speed), []);

  const setMotionConfig = useCallback(async (id: string, maxSpeed: number, acceleration: number, deceleration: number) => {
    await controlApi.setMotionConfig(id, maxSpeed, acceleration, deceleration);
    message.success(`AGV ${id} motion: max ${maxSpeed} m/s, accel ${acceleration}, decel ${deceleration}`);
    await fetchFleet();
  }, [fetchFleet]);

  const setActionsConfig = useCallback(async (id: string, liftDurationMs: number, lowerDurationMs: number, genericActionDurationMs: number, loadStateDelayMs: number) => {
    await controlApi.setActionsConfig(id, liftDurationMs, lowerDurationMs, genericActionDurationMs, loadStateDelayMs);
    message.success(`AGV ${id} action durations updated`);
    await fetchFleet();
  }, [fetchFleet]);

  const addError = useCallback(async (id: string, errorType: string, errorDescription: string, errorLevel: string) => {
    await controlApi.addError(id, errorType, errorDescription, errorLevel);
    message.warning(`Error added to ${id}`);
  }, []);

  const clearErrors = useCallback(async (id: string) => {
    await controlApi.clearErrors(id);
    message.success(`Errors cleared for ${id}`);
  }, []);

  const injectTemplate = useCallback(async (id: string, templateName: string) => {
    await controlApi.injectTemplate(id, templateName);
    message.warning(`Template "${templateName}" injected on ${id}`);
  }, []);

  const liftAgv = useCallback(async (id: string) => {
    await controlApi.lift(id);
    message.success(`AGV ${id} lifted`);
  }, []);

  const lowerAgv = useCallback(async (id: string) => {
    await controlApi.lower(id);
    message.success(`AGV ${id} lowered`);
  }, []);

  const clearLoads = useCallback(async (id: string) => {
    const data = await controlApi.clearLoads(id);
    message.success(`AGV ${id} cleared ${data.cleared} load state(s)`);
    await fetchFleet();
  }, [fetchFleet]);

  const disconnect = useCallback(async (id: string, durationMs = 30000) => {
    await controlApi.disconnect(id, durationMs);
    message.warning(`AGV ${id} disconnected`);
  }, []);

  const setOperatingMode = useCallback(async (id: string, mode: string) => {
    try {
      await controlApi.setOperatingMode(id, mode);
      message.success(`AGV ${id} → ${mode}`);
      await fetchFleet();
    } catch (err) {
      const msg = (err as { response?: { data?: { message?: string } } })?.response?.data?.message;
      message.warning(msg ?? `AGV ${id} operating mode change rejected`);
    }
  }, [fetchFleet]);

  const clearOrderState = useCallback(async (id: string) => {
    await controlApi.clearOrderState(id);
    message.success(`AGV ${id} cleared order state`);
    await fetchFleet();
  }, [fetchFleet]);

  const setActionHold = useCallback(async (id: string, enabled: boolean) => {
    await controlApi.setActionHold(id, enabled);
    message.success(`AGV ${id} action hold ${enabled ? 'ON' : 'OFF'}`);
    await fetchFleet();
  }, [fetchFleet]);

  const setOrderEchoDelay = useCallback(async (id: string, delaySeconds: number) => {
    await controlApi.setOrderEchoDelay(id, delaySeconds);
    message.success(delaySeconds > 0 ? `AGV ${id} order echo delayed by ${delaySeconds}s` : `AGV ${id} order echo delay disabled`);
    await fetchFleet();
  }, [fetchFleet]);

  const fetchInboundMessages = useCallback((id: string): Promise<IInboundMqttMessage[]> =>
    controlApi.fetchInboundMessages(id), []);

  const fetchConformanceFindings = useCallback((agvId?: string) =>
    fleetApi.fetchConformanceFindings(agvId), []);

  const fetchOutboundState = useCallback((id: string): Promise<Record<string, unknown> | null> =>
    controlApi.fetchOutboundState(id), []);

  const fetchMapNodes = useCallback((): Promise<{ mapId: string; mapName: string; nodes: ISimMapNode[] }[]> =>
    controlApi.fetchMapNodes(), []);

  const bulkCreate = useCallback(async (req: Parameters<typeof fleetApi.bulkCreate>[0]) => {
    const res = await fleetApi.bulkCreate(req);
    await fetchFleet();
    return res;
  }, [fetchFleet]);

  const startMany = useCallback(async (ids?: string[]) => {
    const res = await fleetApi.startMany(ids);
    message.success(`Started ${res.started}/${res.total} AGVs`);
  }, []);

  const stopMany = useCallback(async (ids?: string[]) => {
    const res = await fleetApi.stopMany(ids);
    message.success(`Stopped ${res.stopped} AGVs`);
  }, []);

  const deleteMany = useCallback(async (ids?: string[]) => {
    const res = await fleetApi.deleteMany(ids);
    message.success(`Deleted ${res.deleted} AGVs`);
    await fetchFleet();
  }, [fetchFleet]);

  const liftMany = useCallback(async (ids?: string[]) => {
    const res = await fleetApi.liftMany(ids);
    message.success(`Lifted ${res.lifted}/${res.total} AGVs`);
  }, []);

  const lowerMany = useCallback(async (ids?: string[]) => {
    const res = await fleetApi.lowerMany(ids);
    message.success(`Lowered ${res.lowered}/${res.total} AGVs`);
  }, []);

  const refillBatteryMany = useCallback(async (ids?: string[], level?: number) => {
    const res = await fleetApi.refillBatteryMany(ids, level);
    message.success(`Battery set to ${res.level}% on ${res.updated} AGVs`);
    await fetchFleet();
  }, [fetchFleet]);

  const applyMotionToMany = useCallback(async (ids: string[] | undefined, maxSpeed: number, acceleration: number, deceleration: number) => {
    const res = await fleetApi.applyMotion(ids, maxSpeed, acceleration, deceleration);
    message.success(`Motion applied to ${res.updated}/${res.total} AGVs`);
    await fetchFleet();
  }, [fetchFleet]);

  const applyActionsToMany = useCallback(async (ids: string[] | undefined, liftDurationMs: number, lowerDurationMs: number, genericActionDurationMs: number, loadStateDelayMs: number) => {
    const res = await fleetApi.applyActions(ids, liftDurationMs, lowerDurationMs, genericActionDurationMs, loadStateDelayMs);
    message.success(`Action durations applied to ${res.updated}/${res.total} AGVs`);
    await fetchFleet();
  }, [fetchFleet]);

  const applyBatteryConfigToMany = useCallback(async (ids: string[] | undefined, fullChargeHours: number) => {
    const res = await fleetApi.applyBatteryConfig(ids, fullChargeHours);
    message.success(`Full charge ${fullChargeHours}h applied to ${res.updated}/${res.total} AGVs`);
    await fetchFleet();
  }, [fetchFleet]);

  const applyBatteryDrainToMany = useCallback(async (ids: string[] | undefined, continuousOperatingHours: number) => {
    const res = await fleetApi.applyBatteryDrain(ids, continuousOperatingHours);
    message.success(`Continuous runtime ${continuousOperatingHours}h applied to ${res.updated}/${res.total} AGVs`);
    await fetchFleet();
  }, [fetchFleet]);

  const importAgvs = useCallback(async (reqs: ICreateAgvRequest[]) => {
    const result = await fleetApi.importAgvs(reqs);
    await fetchFleet();
    return result;
  }, [fetchFleet]);

  return {
    fetchFleet, createAgv, updateAgv, deleteAgv, startAgv, stopAgv,
    setPosition, setBattery, setBatteryConfig, setBatteryDrainConfig, setSpeed, setMotionConfig, setActionsConfig, setOperatingMode, clearOrderState, setActionHold, setOrderEchoDelay, fetchInboundMessages, fetchConformanceFindings, fetchOutboundState, fetchMapNodes,
    addError, clearErrors, injectTemplate, liftAgv, lowerAgv, clearLoads, disconnect,
    bulkCreate, startMany, stopMany, deleteMany, importAgvs, refillBatteryMany, liftMany, lowerMany,
    applyMotionToMany, applyActionsToMany, applyBatteryConfigToMany, applyBatteryDrainToMany,
  };
}
