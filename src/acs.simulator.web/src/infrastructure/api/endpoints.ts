const BASE = '/api/simulator';

export const ENDPOINTS = {
  // AGV Fleet
  agvs: {
    list: `${BASE}/agvs`,
    create: `${BASE}/agvs`,
    update: (id: string) => `${BASE}/agvs/${id}`,
    delete: (id: string) => `${BASE}/agvs/${id}`,
    start: (id: string) => `${BASE}/agvs/${id}/start`,
    stop: (id: string) => `${BASE}/agvs/${id}/stop`,
  },
  // Fleet bulk ops — body { ids? }: rỗng/không body = toàn bộ fleet
  fleet: {
    bulkCreate: '/api/fleet/bulk/create',
    bulkStart: '/api/fleet/bulk/start',
    bulkStop: '/api/fleet/bulk/stop',
    bulkDelete: '/api/fleet/bulk/delete',
    bulkBattery: '/api/fleet/bulk/battery',
    bulkLift: '/api/fleet/bulk/lift',
    bulkLower: '/api/fleet/bulk/lower',
    bulkMotionConfig: '/api/fleet/bulk/motion-config',
    bulkActionsConfig: '/api/fleet/bulk/actions-config',
    bulkBatteryConfig: '/api/fleet/bulk/battery-config',
    bulkBatteryDrainConfig: '/api/fleet/bulk/battery-drain-config',
  },
  // Workflow pump — giữ số transaction running trên ACS
  pump: {
    state: '/api/pump/state',
    config: '/api/pump/config',
    enabled: '/api/pump/enabled',
    workflows: '/api/pump/workflows',
    cancelTx: (txId: number) => `/api/pump/transactions/${txId}/cancel`,
  },
  // AGV Control
  control: {
    position: (id: string) => `${BASE}/agvs/${id}/control/position`,
    battery: (id: string) => `${BASE}/agvs/${id}/control/battery`,
    batteryConfig: (id: string) => `${BASE}/agvs/${id}/control/battery-config`,
    batteryDrainConfig: (id: string) => `${BASE}/agvs/${id}/control/battery-drain-config`,
    speed: (id: string) => `${BASE}/agvs/${id}/control/speed`,
    motionConfig: (id: string) => `${BASE}/agvs/${id}/control/motion-config`,
    actionsConfig: (id: string) => `${BASE}/agvs/${id}/control/actions-config`,
    operatingMode: (id: string) => `${BASE}/agvs/${id}/control/operating-mode`,
    clearOrder: (id: string) => `${BASE}/agvs/${id}/control/clear-order`,
    actionHold: (id: string) => `${BASE}/agvs/${id}/control/action-hold`,
    inboundMessages: (id: string) => `${BASE}/agvs/${id}/control/inbound-messages`,
    statePayload: (id: string) => `${BASE}/agvs/${id}/control/state-payload`,
    lift: (id: string) => `${BASE}/agvs/${id}/control/lift`,
    lower: (id: string) => `${BASE}/agvs/${id}/control/lower`,
    clearLoads: (id: string) => `${BASE}/agvs/${id}/control/loads`,
    addError: (id: string) => `${BASE}/agvs/${id}/control/errors`,
    clearErrors: (id: string) => `${BASE}/agvs/${id}/control/errors`,
    injectTemplate: (id: string) => `${BASE}/agvs/${id}/control/errors/inject`,
    disconnect: (id: string) => `${BASE}/agvs/${id}/control/disconnect`,
    orderEchoDelay: (id: string) => `${BASE}/agvs/${id}/control/order-echo-delay`,
  },
  // VDA5050 conformance findings cấp fleet
  conformance: {
    findings: `${BASE}/conformance/findings`,
    incident: (incidentId: string) => `${BASE}/conformance/incidents/${encodeURIComponent(incidentId)}`,
  },
  // Map data (loaded graphs)
  maps: {
    list: `${BASE}/maps`,
    nodes: (mapId: string) => `${BASE}/maps/${encodeURIComponent(mapId)}/nodes`,
  },
  // Error Templates
  errorTemplates: `${BASE}/error-templates`,
  // Config
  config: {
    get: `${BASE}/config`,
    updateMqtt: `${BASE}/config/mqtt`,
    updateAcsApi: `${BASE}/config/acs-api`,
    updateCollisionBlocking: `${BASE}/config/collision-blocking`,
  },
} as const;
