using ACS.Simulator.API.Core.Models;
using ACS.Simulator.API.Core.Services;
using ACS.Simulator.API.Models;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;

namespace ACS.Simulator.API.Services;

/// <summary>Quản lý danh sách xe mô phỏng và cấu hình từng xe.</summary>
public class SimulatorService
{
    private double MinSeparationMeters => _config.MinSeparationMeters;
    private double FrontStopDistanceMeters => _config.FrontStopDistanceMeters;
    private double FrontConeHalfAngleRad => _config.FrontConeHalfAngleDeg * Math.PI / 180.0;
    private double RotateFrontConeHalfAngleRad => _config.RotateFrontConeHalfAngleDeg * Math.PI / 180.0;

    private readonly ILogger<SimulatorService> _logger;
    private readonly ILogger<VirtualAgv> _vehicleLogger;
    private readonly TimeProvider _timeProvider;
    private readonly SimulatorConfig _config;
    private readonly FleetPersistenceService _persistence;
    private readonly ConformanceFindingStore _conformanceStore;
    private readonly ConcurrentDictionary<string, IVirtualAgv> _fleet = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, AgvMeta> _meta = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _mapGraphLock = new();
    private readonly Dictionary<string, SimMapGraph> _knownMapGraphs = new(StringComparer.OrdinalIgnoreCase);
    private SimMapGraph? _primaryMapGraph;
    // Chỉ khóa khi thay đổi danh sách xe.
    private readonly SemaphoreSlim _lock = new(1, 1);
    private System.Threading.Timer? _saveDebounceTimer;
    private static readonly TimeSpan SaveDebounceDelay = TimeSpan.FromMilliseconds(1500);
    private bool _isRestoring;
    public event Action<FleetEventDto>? FleetEvent;

    public SimulatorService(ILogger<SimulatorService> logger, SimulatorConfig config, FleetPersistenceService persistence)
        : this(logger, config, persistence, Microsoft.Extensions.Logging.Abstractions.NullLogger<VirtualAgv>.Instance) { }

    public SimulatorService(ILogger<SimulatorService> logger, SimulatorConfig config, FleetPersistenceService persistence,
        ILogger<VirtualAgv> vehicleLogger, TimeProvider? timeProvider = null, ConformanceFindingStore? conformanceStore = null)
    {
        _logger = logger;
        _vehicleLogger = vehicleLogger;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _config = config;
        _persistence = persistence;
        _conformanceStore = conformanceStore
            ?? new ConformanceFindingStore(Microsoft.Extensions.Logging.Abstractions.NullLogger<ConformanceFindingStore>.Instance);
    }

    public IEnumerable<IVirtualAgv> GetAll() => _fleet.Values;

    public IVirtualAgv? Get(string id) => _fleet.TryGetValue(id, out var agv) ? agv : null;

    public AgvMeta? GetMeta(string id) => _meta.TryGetValue(id, out var m) ? m : null;

    /// <summary>Danh sách map graph sim đang nắm (đã load từ ACS).</summary>
    public List<SimMapInfoDto> GetKnownMaps()
    {
        lock (_mapGraphLock)
        {
            return _knownMapGraphs.Values
                .Select(graph => new SimMapInfoDto(graph.MapId, graph.MapName, graph.Nodes.Count, graph.Adjacency.Values.Sum(e => e.Count)))
                .ToList();
        }
    }

    /// <summary>Trả node list của map graph đã load; null khi map chưa có trong sim.</summary>
    public List<SimNodeDto>? GetMapNodes(string mapId)
    {
        lock (_mapGraphLock)
        {
            return _knownMapGraphs.TryGetValue(mapId, out var graph)
                ? graph.Nodes.Values.ToList()
                : null;
        }
    }

    public async Task<AgvSummaryDto?> CreateAgvAsync(CreateAgvRequest req)
    {
        await _lock.WaitAsync();
        try
        {
            var id = req.SerialNumber;
            if (_fleet.ContainsKey(id)) return null;

            var agv = AddVehicle(req);
            EmitEvent(id, "Created", $"AGV {id} added to fleet");

            _ = SaveFleetAsync();

            return BuildSummary(id, agv);
        }
        finally { _lock.Release(); }
    }

    public async Task<AgvSummaryDto?> UpdateAgvAsync(string id, UpdateAgvRequest req)
    {
        await _lock.WaitAsync();
        try
        {
            if (!_fleet.TryGetValue(id, out var oldAgv)) return null;
            _meta.TryGetValue(id, out var oldMeta);

            await oldAgv.StopAsync();
            oldAgv.Dispose();
            _fleet.TryRemove(id, out _);
            _meta.TryRemove(id, out _);

            var newId = req.SerialNumber;
            var newAgv = AddVehicle(new CreateAgvRequest(
                req.SerialNumber, req.Manufacturer, req.IpAddress, req.MacAddress, req.PosX, req.PosY, req.PosTheta,
                req.MapId, req.VehicleShapeId, req.NavigationTechnologyId, req.MapMappings), oldMeta);
            EmitEvent(newId, "Updated", $"AGV {newId} updated");

            _ = SaveFleetAsync();

            return BuildSummary(newId, newAgv);
        }
        finally { _lock.Release(); }
    }

    // Tạo, sửa và khôi phục xe đều dùng cùng cấu hình broker và hành vi hủy lệnh.
    private VirtualAgv AddVehicle(CreateAgvRequest req, AgvMeta? oldMeta = null)
    {
        var id = req.SerialNumber;
        var agvConfig = new AgvConfiguration
        {
            CancelOrder = _config.CancelOrder,
            SerialNumber = req.SerialNumber,
            Manufacturer = req.Manufacturer,
            IpAddress = req.IpAddress ?? "192.168.1.100",
            MacAddress = req.MacAddress ?? GenerateMac(req.SerialNumber),
            VehicleShapeId = req.VehicleShapeId,
            NavigationTechnologyId = req.NavigationTechnologyId,
            MapMappings = NormalizeMapMappings(req.MapMappings),
            InitialPosition = new PositionInfo
            {
                X = req.PosX,
                Y = req.PosY,
                Theta = req.PosTheta,
                MapId = req.MapId
            }
        };

        var mqttConfig = new MqttBrokerConfig
        {
            Address = _config.MqttHost,
            Port = _config.MqttPort
        };

        var movementConfig = new MovementConfig();
        var actionsConfig = new ActionsConfig();
        var batteryConfig = new BatteryConfig();
        if (oldMeta != null)
        {
            movementConfig.MaxSpeed = oldMeta.MaxSpeed;
            movementConfig.Acceleration = oldMeta.Acceleration;
            movementConfig.Deceleration = oldMeta.Deceleration;
            actionsConfig.LiftDurationMs = oldMeta.LiftDurationMs;
            actionsConfig.LowerDurationMs = oldMeta.LowerDurationMs;
            actionsConfig.GenericActionDurationMs = oldMeta.GenericActionDurationMs;
            actionsConfig.LoadStateDelayMs = oldMeta.LoadStateDelayMs;
            if (oldMeta.FullChargeHours > 0) batteryConfig.FullChargeHours = oldMeta.FullChargeHours;
            if (oldMeta.ContinuousOperatingHours > 0) batteryConfig.ContinuousOperatingHours = oldMeta.ContinuousOperatingHours;
        }

        var agv = new VirtualAgv(
            agvConfig, mqttConfig, movementConfig, new StatePublishConfig(), actionsConfig, _vehicleLogger, batteryConfig, _timeProvider);
        agv.SetMovementBlockResolver(FindBlockingAgv);
        ApplyKnownMapGraphs(agv);
        agv.ConformanceFindingRecorded += (finding, incident) => _conformanceStore.Add(id, agv.SerialNumber, finding, incident);

        _fleet[id] = agv;
        _meta[id] = new AgvMeta
        {
            Id = id,
            Manufacturer = req.Manufacturer,
            Speed = movementConfig.MaxSpeed,
            MaxSpeed = movementConfig.MaxSpeed,
            Acceleration = movementConfig.Acceleration,
            Deceleration = movementConfig.Deceleration,
            LiftDurationMs = actionsConfig.LiftDurationMs,
            LowerDurationMs = actionsConfig.LowerDurationMs,
            GenericActionDurationMs = actionsConfig.GenericActionDurationMs,
            LoadStateDelayMs = actionsConfig.LoadStateDelayMs,
            FullChargeHours = agv.GetFullChargeHours(),
            ContinuousOperatingHours = agv.GetContinuousOperatingHours(),
            VehicleShapeId = req.VehicleShapeId,
            NavigationTechnologyId = req.NavigationTechnologyId,
            MapMappings = agvConfig.MapMappings
                .Select(mapping => new AgvMapMapping
                {
                    SourceMapId = mapping.SourceMapId,
                    TargetMapId = mapping.TargetMapId
                })
                .ToList()
        };
        return agv;
    }

    public async Task<bool> StartAgvAsync(string id)
    {
        if (!_fleet.TryGetValue(id, out var agv)) return false;
        // Idempotent: start lặp không reconnect/spam event.
        if (agv.IsRunning && agv.IsConnected) return true;
        if (!agv.IsConnected) await agv.ConnectAsync();
        await agv.StartAsync();
        _ = SaveFleetAsync();
        EmitEvent(id, "Started", $"AGV {id} started");
        return true;
    }

    public async Task<bool> StopAgvAsync(string id)
    {
        if (!_fleet.TryGetValue(id, out var agv)) return false;
        if (!agv.IsRunning) return true;
        await agv.StopAsync();
        _ = SaveFleetAsync();
        EmitEvent(id, "Stopped", $"AGV {id} stopped");
        return true;
    }

    public async Task<bool> DeleteAgvAsync(string id)
    {
        await _lock.WaitAsync();
        try
        {
            if (!_fleet.TryGetValue(id, out var agv)) return false;
            await agv.StopAsync();
            agv.Dispose();
            _fleet.TryRemove(id, out _);
            _meta.TryRemove(id, out _);
            EmitEvent(id, "Deleted", $"AGV {id} removed from fleet");

            _ = SaveFleetAsync();

            return true;
        }
        finally { _lock.Release(); }
    }

    public bool SetPosition(string id, SetPositionRequest req)
    {
        if (!_fleet.TryGetValue(id, out var agv)) return false;
        var effectiveMapId = string.IsNullOrEmpty(req.MapId)
            ? agv.GetSnapshot().MapId ?? ""
            : req.MapId;
        agv.SetPosition(req.X, req.Y, req.Theta, effectiveMapId);
        var newTimer = new System.Threading.Timer(_ => { _ = SaveFleetAsync(); }, null, SaveDebounceDelay, Timeout.InfiniteTimeSpan);
        var oldTimer = Interlocked.Exchange(ref _saveDebounceTimer, newTimer);
        oldTimer?.Dispose();
        return true;
    }

    public bool SetBattery(string id, double level)
    {
        if (!_fleet.TryGetValue(id, out var agv)) return false;
        agv.SetBatteryLevel(level);
        return true;
    }

    public bool SetSpeed(string id, double speed)
    {
        if (!_fleet.TryGetValue(id, out var agv)) return false;
        agv.SetSpeed(speed);
        if (_meta.TryGetValue(id, out var m))
        {
            m.Speed = speed;
            m.MaxSpeed = speed;
        }
        _ = SaveFleetAsync();
        return true;
    }

    public bool SetMotionConfig(string id, double maxSpeed, double acceleration, double deceleration)
    {
        if (!_fleet.TryGetValue(id, out var agv)) return false;
        agv.SetMotionConfig(maxSpeed, acceleration, deceleration);
        if (_meta.TryGetValue(id, out var m))
        {
            m.MaxSpeed = maxSpeed;
            m.Acceleration = acceleration;
            m.Deceleration = deceleration;
            m.Speed = maxSpeed;
        }
        EmitEvent(id, "MotionConfigChanged",
            $"AGV {id} motion → max {maxSpeed:F2} m/s, accel {acceleration:F2}, decel {deceleration:F2}");
        _ = SaveFleetAsync();
        return true;
    }

    public bool SetActionsConfig(string id, int liftMs, int lowerMs, int genericMs, int loadDelayMs)
    {
        if (!_fleet.TryGetValue(id, out var agv)) return false;
        agv.SetActionsConfig(liftMs, lowerMs, genericMs, loadDelayMs);
        if (_meta.TryGetValue(id, out var m))
        {
            m.LiftDurationMs = liftMs;
            m.LowerDurationMs = lowerMs;
            m.GenericActionDurationMs = genericMs;
            m.LoadStateDelayMs = loadDelayMs;
        }
        EmitEvent(id, "ActionsConfigChanged",
            $"AGV {id} actions → lift {liftMs}ms, lower {lowerMs}ms, generic {genericMs}ms");
        _ = SaveFleetAsync();
        return true;
    }

    public bool SetBatteryChargeConfig(string id, double fullChargeHours)
    {
        if (!_fleet.TryGetValue(id, out var agv)) return false;
        agv.SetBatteryChargeConfig(fullChargeHours);
        if (_meta.TryGetValue(id, out var m)) m.FullChargeHours = fullChargeHours;
        EmitEvent(id, "BatteryConfigChanged",
            $"AGV {id} full charge time → {fullChargeHours:F2}h");
        _ = SaveFleetAsync();
        return true;
    }

    public bool SetBatteryDrainConfig(string id, double continuousOperatingHours)
    {
        if (!_fleet.TryGetValue(id, out var agv)) return false;
        agv.SetBatteryDrainConfig(continuousOperatingHours);
        if (_meta.TryGetValue(id, out var m)) m.ContinuousOperatingHours = continuousOperatingHours;
        EmitEvent(id, "BatteryDrainChanged",
            $"AGV {id} continuous runtime → {continuousOperatingHours:F2}h");
        _ = SaveFleetAsync();
        return true;
    }

    public int ApplyMotionConfig(IEnumerable<string> ids, double maxSpeed, double acceleration, double deceleration)
    {
        var count = 0;
        foreach (var id in ids) if (SetMotionConfig(id, maxSpeed, acceleration, deceleration)) count++;
        return count;
    }

    public int ApplyActionsConfig(IEnumerable<string> ids, int liftMs, int lowerMs, int genericMs, int loadDelayMs)
    {
        var count = 0;
        foreach (var id in ids) if (SetActionsConfig(id, liftMs, lowerMs, genericMs, loadDelayMs)) count++;
        return count;
    }

    public int ApplyBatteryChargeConfig(IEnumerable<string> ids, double fullChargeHours)
    {
        var count = 0;
        foreach (var id in ids) if (SetBatteryChargeConfig(id, fullChargeHours)) count++;
        return count;
    }

    public int ApplyBatteryDrainConfig(IEnumerable<string> ids, double continuousOperatingHours)
    {
        var count = 0;
        foreach (var id in ids) if (SetBatteryDrainConfig(id, continuousOperatingHours)) count++;
        return count;
    }

    /// <summary>null = không tìm thấy AGV; false = bị từ chối (đang có order/action); true = đã đổi.</summary>
    public async Task<bool?> SetOperatingModeAsync(string id, string mode)
    {
        if (!_fleet.TryGetValue(id, out var agv)) return null;
        var applied = await agv.SetOperatingModeAsync(mode);
        if (applied) EmitEvent(id, "OperatingModeChanged", $"AGV {id} operatingMode → {mode}");
        return applied;
    }

    public bool SetActionHold(string id, bool enabled)
    {
        if (!_fleet.TryGetValue(id, out var agv)) return false;
        agv.SetHoldActions(enabled);
        EmitEvent(id, enabled ? "ActionHoldOn" : "ActionHoldOff",
            $"AGV {id} action hold {(enabled ? "enabled" : "disabled")}");
        return true;
    }

    public bool ClearOrderState(string id)
    {
        if (!_fleet.TryGetValue(id, out var agv)) return false;
        agv.ClearOrderState();
        EmitEvent(id, "OrderCleared", $"AGV {id} cleared order state");
        return true;
    }

    public bool SetOrderEchoDelay(string id, double delaySeconds)
    {
        if (!_fleet.TryGetValue(id, out var agv)) return false;
        agv.SetOrderEchoDelay(delaySeconds);
        EmitEvent(id, "OrderEchoDelayChanged", $"AGV {id} order echo delay → {delaySeconds:F1}s");
        return true;
    }

    /// <summary>Lịch sử finding VDA5050 của toàn bộ fleet (mới nhất trước, đọc từ store bền).</summary>
    public List<FleetConformanceFindingDto> GetConformanceFindings(
        string? agvId = null,
        string? ruleId = null,
        string? severity = null,
        int limit = 1000)
        => _conformanceStore.Query(agvId, ruleId, severity, null, limit);

    public void ClearConformanceFindings() => _conformanceStore.Clear();

    public FleetConformanceIncidentDto? GetConformanceIncident(string incidentId)
        => _conformanceStore.QueryIncident(incidentId);

    public List<InboundMqttMessageDto>? GetInboundMessages(string id)
    {
        if (!_fleet.TryGetValue(id, out var agv)) return null;
        return agv.GetRecentInboundMessages()
            .Select(m => new InboundMqttMessageDto(
                m.Timestamp,
                m.TopicType,
                m.Topic,
                m.Payload,
                m.Accepted,
                m.Note,
                m.Findings))
            .ToList();
    }

    /// <summary>Gói state VDA5050 hiện tại của AGV (wire format, hiển thị tab Outbound).</summary>
    public Vda5050State? GetPublishedState(string id) =>
        _fleet.TryGetValue(id, out var agv)
            ? agv is VirtualAgv concrete ? concrete.GetPublishedStateSnapshot() : agv.CurrentState
            : null;

    public async Task<bool> LiftAsync(string id)
    {
        if (!_fleet.TryGetValue(id, out var agv)) return false;
        await agv.LiftAsync();
        EmitEvent(id, "Lift", $"AGV {id} lifted load");
        return true;
    }

    public async Task<bool> LowerAsync(string id)
    {
        if (!_fleet.TryGetValue(id, out var agv)) return false;
        await agv.LowerAsync();
        EmitEvent(id, "Lower", $"AGV {id} lowered load");
        return true;
    }

    public async Task<int> ClearLoadsAsync(string id)
    {
        if (!_fleet.TryGetValue(id, out var agv)) return -1;
        var cleared = await agv.ClearLoadsAsync();
        EmitEvent(id, "LoadsCleared", $"AGV {id} cleared load state");
        return cleared;
    }

    public async Task<bool> AddErrorAsync(string id, AddErrorRequest req)
    {
        if (!_fleet.TryGetValue(id, out var agv)) return false;
        var description = req.Description ?? req.ErrorDescription;
        await agv.AddErrorAsync(req.ErrorType, req.ErrorLevel, description);
        EmitEvent(id, "ErrorAdded", $"Error {req.ErrorType} added to AGV {id}");
        return true;
    }

    public async Task<int> ClearAllErrorsAsync(string id)
    {
        if (!_fleet.TryGetValue(id, out var agv)) return -1;
        var cleared = await agv.ClearAllErrorsAsync();
        EmitEvent(id, "ErrorsCleared", $"All errors cleared on AGV {id}");
        return cleared;
    }

    public async Task<bool> InjectTemplateAsync(string id, string templateName)
    {
        if (!_fleet.TryGetValue(id, out var agv)) return false;
        var template = ErrorTemplates.GetByName(templateName);
        if (template == null) return false;
        await agv.InjectErrorTemplateAsync(template);
        EmitEvent(id, "ErrorInjected", $"Template {templateName} injected on AGV {id}");
        return true;
    }

    public async Task<bool> TriggerDisconnectAsync(string id, int durationMs)
    {
        if (!_fleet.TryGetValue(id, out var agv)) return false;
        await agv.TriggerDisconnectAsync(durationMs);
        EmitEvent(id, "Disconnected", $"AGV {id} temporarily disconnected ({durationMs}ms)");
        return true;
    }

    public void SetMapGraph(SimMapGraph? graph)
    {
        ReplaceMapGraphs(graph == null ? [] : [graph]);
    }

    public void AddMapGraph(SimMapGraph graph)
    {
        if (graph == null || string.IsNullOrWhiteSpace(graph.MapId)) return;

        lock (_mapGraphLock)
        {
            _knownMapGraphs[graph.MapId] = graph;
            _primaryMapGraph ??= graph;
        }

        foreach (var agv in _fleet.Values) agv.AddMapGraph(graph);

        _logger.LogInformation("Loaded map {MapId}", graph.MapId);
    }

    /// <summary>Thay toàn bộ map graph đã biết (reload) rồi cập nhật mọi AGV.</summary>
    public void ReplaceMapGraphs(IEnumerable<SimMapGraph> graphs)
    {
        var list = graphs.Where(g => g != null && !string.IsNullOrWhiteSpace(g.MapId)).ToList();
        SimMapGraph? primary;
        lock (_mapGraphLock)
        {
            _knownMapGraphs.Clear();
            foreach (var graph in list) _knownMapGraphs[graph.MapId] = graph;
            _primaryMapGraph = list.FirstOrDefault();
            primary = _primaryMapGraph;
        }

        foreach (var agv in _fleet.Values)
        {
            agv.SetMapGraph(primary);
            foreach (var graph in list)
            {
                if (primary != null && string.Equals(graph.MapId, primary.MapId, StringComparison.OrdinalIgnoreCase))
                    continue;
                agv.AddMapGraph(graph);
            }
        }

        if (primary != null) _logger.LogInformation("Loaded primary map {MapId} ({Count} maps total)", primary.MapId, list.Count);
    }

    public List<AgvSummaryDto> GetFleetSummary()
    {
        return _fleet.Select(kv => BuildSummary(kv.Key, kv.Value)).ToList();
    }

    private AgvSummaryDto BuildSummary(string id, IVirtualAgv agv)
    {
        var snapshot = agv.GetSnapshot();
        _meta.TryGetValue(id, out var meta);
        var status = !snapshot.IsConnected ? "OFFLINE"
            : snapshot.HasFatalErrors ? "ERROR"
            : snapshot.Driving ? "DRIVING"
            : "IDLE";
        var fullChargeHours = snapshot.FullChargeHours;
        var continuousOperatingHours = snapshot.ContinuousOperatingHours;

        return new AgvSummaryDto(
            Id: id,
            SerialNumber: snapshot.SerialNumber,
            Manufacturer: meta?.Manufacturer ?? "",
            IpAddress: snapshot.IpAddress,
            MacAddress: snapshot.MacAddress,
            Status: status,
            IsConnected: snapshot.IsConnected,
            IsRunning: snapshot.IsRunning,
            PosX: snapshot.X,
            PosY: snapshot.Y,
            PosTheta: snapshot.Theta,
            MapId: snapshot.MapId ?? "",
            BatteryLevel: snapshot.BatteryLevel,
            IsCharging: snapshot.Charging,
            HasErrors: snapshot.HasErrors,
            ErrorCount: snapshot.Errors.Count,
            SpeedX: snapshot.Vx,
            SpeedY: snapshot.Vy,
            LoadCount: snapshot.Loads.Count,
            OperatingMode: snapshot.OperatingMode,
            OrderId: snapshot.OrderId ?? "",
            OrderUpdateId: snapshot.OrderUpdateId,
            VehicleShapeId: meta?.VehicleShapeId ?? 1,
            NavigationTechnologyId: meta?.NavigationTechnologyId ?? 1,
            MapMappings: meta?.MapMappings
                .Select(mapping => new AgvMapMappingDto(mapping.SourceMapId, mapping.TargetMapId))
                .ToList(),
            ActiveNotification: snapshot.ActiveNotification is { } notification
                ? new ScreenNotificationDto(notification.Type, notification.Message, notification.ExpiresAtUtc)
                : null,
            HoldActions: snapshot.IsHoldingActions,
            OrderEchoDelaySeconds: snapshot.OrderEchoDelaySeconds,
            Motion: new MotionConfigDto(snapshot.MaxSpeed, snapshot.Acceleration, snapshot.Deceleration),
            Actions: new ActionsConfigDto(snapshot.LiftDurationMs, snapshot.LowerDurationMs, snapshot.GenericActionDurationMs, snapshot.LoadStateDelayMs),
            Battery: new BatteryConfigDto(
                fullChargeHours,
                fullChargeHours > 0 ? 100.0 / (fullChargeHours * 60.0) : 0,
                continuousOperatingHours,
                continuousOperatingHours > 0 ? 100.0 / (continuousOperatingHours * 60.0) : 0),
            CurrentNodeId: snapshot.CurrentNodeId,
            CurrentNodeSequenceId: snapshot.CurrentNodeSequenceId,
            CurrentActionId: snapshot.CurrentActionId,
            CurrentActionType: snapshot.CurrentActionType,
            CurrentActionStatus: snapshot.CurrentActionStatus,
            StateUpdatedAtUtc: snapshot.StateUpdatedAtUtc,
            Errors: snapshot.Errors
                .Select(e => new ErrorDto(e.ErrorType, e.ErrorLevel, e.ErrorDescription))
                .ToList(),
            Paused: snapshot.Paused,
            LastNodeId: snapshot.LastNodeId
        );
    }

    private void EmitEvent(string agvId, string type, string message)
    {
        FleetEvent?.Invoke(new FleetEventDto(agvId, type, message, _timeProvider.GetUtcNow().UtcDateTime));
    }

    private void ApplyKnownMapGraphs(IVirtualAgv agv)
    {
        SimMapGraph? primary;
        List<SimMapGraph> additional;
        lock (_mapGraphLock)
        {
            primary = _primaryMapGraph;
            additional = _knownMapGraphs.Values
                .Where(graph => primary == null ||
                    !string.Equals(graph.MapId, primary.MapId, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        if (primary != null) agv.SetMapGraph(primary);

        foreach (var graph in additional)
        {
            agv.AddMapGraph(graph);
        }
    }

    private string? FindBlockingAgv(
        string selfId,
        double currentX, double currentY,
        double nextX, double nextY,
        double headingRad, bool isRotating, string mapId)
    {
        // Tắt blocking để xe đi xuyên nhau — ACS một mình chịu trách nhiệm cấp đường.
        if (!_config.CollisionBlockingEnabled) return null;

        var moveDx = nextX - currentX;
        var moveDy = nextY - currentY;
        var moveLength = Math.Sqrt(moveDx * moveDx + moveDy * moveDy);
        var dirX = moveLength > 1e-6 ? moveDx / moveLength : Math.Cos(headingRad);
        var dirY = moveLength > 1e-6 ? moveDy / moveLength : Math.Sin(headingRad);
        var frontCosThreshold = Math.Cos(FrontConeHalfAngleRad);
        var rotateFrontCosThreshold = Math.Cos(RotateFrontConeHalfAngleRad);

        foreach (var (agvId, agv) in _fleet)
        {
            if (agvId.Equals(selfId, StringComparison.OrdinalIgnoreCase)) continue;
            var other = agv.GetSnapshot();
            if (!other.IsRunning) continue;

            var otherMap = other.MapId ?? "";
            if (!string.IsNullOrWhiteSpace(mapId) &&
                !otherMap.Equals(mapId, StringComparison.OrdinalIgnoreCase)) continue;

            var distToNext = Math.Sqrt((other.X - nextX) * (other.X - nextX) + (other.Y - nextY) * (other.Y - nextY));
            if (distToNext < MinSeparationMeters) return agvId;

            var toOtherX = other.X - currentX;
            var toOtherY = other.Y - currentY;
            var distToCurrent = Math.Sqrt(toOtherX * toOtherX + toOtherY * toOtherY);
            if (distToCurrent < 1e-6) return agvId;

            var facingDot = (toOtherX / distToCurrent) * dirX + (toOtherY / distToCurrent) * dirY;
            var requiredDot = isRotating ? rotateFrontCosThreshold : frontCosThreshold;
            if (facingDot >= requiredDot && distToCurrent < FrontStopDistanceMeters) return agvId;
        }
        return null;
    }

    private static string GenerateMac(string serial)
    {
        // Deterministic giữa các process (GetHashCode bị randomize mỗi lần chạy).
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(serial));
        return $"02:{hash[0]:X2}:{hash[1]:X2}:{hash[2]:X2}:{hash[3]:X2}:00:01";
    }


    private async Task SaveFleetAsync()
    {
        if (_isRestoring) return;
        try
        {
            var configs = _fleet.Select(kv =>
            {
                var agv = kv.Value;
                var snapshot = agv.GetSnapshot();
                _meta.TryGetValue(kv.Key, out var meta);

                return new SavedAgvConfig
                {
                    SerialNumber = kv.Key,
                    Manufacturer = meta?.Manufacturer ?? "",
                    IpAddress = agv.IpAddress,
                    MacAddress = agv.MacAddress,
                    PosX = snapshot.X,
                    PosY = snapshot.Y,
                    PosTheta = snapshot.Theta,
                    MapId = snapshot.MapId ?? "",
                    Speed = meta?.MaxSpeed ?? 1.5,
                    MaxSpeed = meta?.MaxSpeed ?? 1.5,
                    Acceleration = meta?.Acceleration ?? 0.8,
                    Deceleration = meta?.Deceleration ?? 0.8,
                    LiftDurationMs = meta?.LiftDurationMs ?? 2000,
                    LowerDurationMs = meta?.LowerDurationMs ?? 2000,
                    GenericActionDurationMs = meta?.GenericActionDurationMs ?? 3500,
                    LoadStateDelayMs = meta?.LoadStateDelayMs ?? 250,
                    FullChargeHours = meta?.FullChargeHours > 0 ? meta.FullChargeHours : agv.GetFullChargeHours(),
                    ContinuousOperatingHours = meta?.ContinuousOperatingHours > 0 ? meta.ContinuousOperatingHours : agv.GetContinuousOperatingHours(),
                    VehicleShapeId = meta?.VehicleShapeId ?? 1,
                    NavigationTechnologyId = meta?.NavigationTechnologyId ?? 1,
                    AutoStart = agv.IsRunning,
                    MapMappings = meta?.MapMappings
                        .Select(mapping => new SavedAgvMapMapping
                        {
                            SourceMapId = mapping.SourceMapId,
                            TargetMapId = mapping.TargetMapId
                        })
                        .ToList() ?? new List<SavedAgvMapMapping>()
                };
            });

            await _persistence.SaveAsync(configs);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save fleet config");
        }
    }

    /// <summary>Khôi phục cấu hình và chỉ khởi động lại các xe đang chạy khi tắt simulator.</summary>
    public async Task RestoreFleetAsync()
    {
        var savedAgvs = await _persistence.LoadAsync();
        if (savedAgvs.Count == 0) return;

        _isRestoring = true;
        try
        {
            await RestoreSavedAgvsAsync(savedAgvs);
        }
        finally
        {
            _isRestoring = false;
        }
        _ = SaveFleetAsync();
    }

    private async Task RestoreSavedAgvsAsync(List<SavedAgvConfig> savedAgvs)
    {
        foreach (var saved in savedAgvs)
        {
            try
            {
                var req = new CreateAgvRequest(
                    SerialNumber: saved.SerialNumber,
                    Manufacturer: saved.Manufacturer,
                    IpAddress: saved.IpAddress,
                    MacAddress: saved.MacAddress,
                    PosX: saved.PosX,
                    PosY: saved.PosY,
                    PosTheta: saved.PosTheta,
                    MapId: saved.MapId,
                    VehicleShapeId: saved.VehicleShapeId,
                    NavigationTechnologyId: saved.NavigationTechnologyId,
                    MapMappings: saved.MapMappings
                        .Select(mapping => new AgvMapMappingDto(mapping.SourceMapId, mapping.TargetMapId))
                        .ToList()
                );

                var result = await CreateAgvAsync(req);
                if (result == null)
                {
                    _logger.LogWarning("Cannot restore duplicate vehicle {Serial}", saved.SerialNumber);
                    continue;
                }

                // Dùng Speed nếu fleet.json cũ thiếu MaxSpeed.
                var restoreMax = saved.MaxSpeed > 0 ? saved.MaxSpeed : saved.Speed > 0 ? saved.Speed : 1.5;
                var restoreAccel = saved.Acceleration > 0 ? saved.Acceleration : 0.8;
                var restoreDecel = saved.Deceleration > 0 ? saved.Deceleration : 0.8;
                SetMotionConfig(saved.SerialNumber, restoreMax, restoreAccel, restoreDecel);
                SetActionsConfig(saved.SerialNumber,
                    saved.LiftDurationMs > 0 ? saved.LiftDurationMs : 2000,
                    saved.LowerDurationMs > 0 ? saved.LowerDurationMs : 2000,
                    saved.GenericActionDurationMs > 0 ? saved.GenericActionDurationMs : 3500,
                    saved.LoadStateDelayMs >= 0 ? saved.LoadStateDelayMs : 250);
                if (saved.FullChargeHours > 0) SetBatteryChargeConfig(saved.SerialNumber, saved.FullChargeHours);
                if (saved.ContinuousOperatingHours > 0) SetBatteryDrainConfig(saved.SerialNumber, saved.ContinuousOperatingHours);

                if (saved.AutoStart) await StartAgvAsync(saved.SerialNumber);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to restore {Serial}", saved.SerialNumber);
            }
        }
    }

    private static List<AgvMapMapping> NormalizeMapMappings(IEnumerable<AgvMapMappingDto>? mappings)
    {
        if (mappings == null) return new List<AgvMapMapping>();

        return mappings
            .Where(mapping =>
                !string.IsNullOrWhiteSpace(mapping.SourceMapId) &&
                !string.IsNullOrWhiteSpace(mapping.TargetMapId))
            .Select(mapping => new AgvMapMapping
            {
                SourceMapId = mapping.SourceMapId.Trim(),
                TargetMapId = mapping.TargetMapId.Trim()
            })
            .GroupBy(mapping => mapping.SourceMapId, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.Last())
            .ToList();
    }
}

public class AgvMeta
{
    public string Id { get; set; } = "";
    public string Manufacturer { get; set; } = "";
    public double Speed { get; set; } = 1.5;
    public double MaxSpeed { get; set; } = 1.5;
    public double Acceleration { get; set; } = 0.8;
    public double Deceleration { get; set; } = 0.8;
    public int LiftDurationMs { get; set; } = 2000;
    public int LowerDurationMs { get; set; } = 2000;
    public int GenericActionDurationMs { get; set; } = 3500;
    public int LoadStateDelayMs { get; set; } = 250;
    public double FullChargeHours { get; set; } = 100.0 / (2.0 * 60.0);
    public double ContinuousOperatingHours { get; set; } = 8.0;
    public int VehicleShapeId { get; set; } = 1;
    public int NavigationTechnologyId { get; set; } = 1;
    public List<AgvMapMapping> MapMappings { get; set; } = new();
}
