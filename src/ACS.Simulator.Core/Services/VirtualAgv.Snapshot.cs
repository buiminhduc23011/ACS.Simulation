using ACS.Simulator.API.Core.Models;

namespace ACS.Simulator.API.Core.Services;

/// <summary>Tạo snapshot bất biến sau mỗi lượt xử lý của actor.</summary>
public partial class VirtualAgv
{
    private VehicleSnapshot CaptureSnapshot()
    {
        var state = _currentState;
        var position = state.AgvPosition;
        var velocity = state.Velocity;
        var battery = state.BatteryState;
        var safety = state.SafetyState;

        return new VehicleSnapshot(
            SerialNumber: _config.SerialNumber,
            IpAddress: _config.IpAddress,
            MacAddress: _config.MacAddress,
            IsConnected: _mqttClient?.IsConnected ?? false,
            IsRunning: _isRunning,
            IsHoldingActions: _holdActions,
            X: position?.X ?? _currentX,
            Y: position?.Y ?? _currentY,
            Theta: position?.Theta ?? _currentTheta,
            MapId: position?.MapId ?? _currentMapId,
            Vx: velocity?.Vx ?? 0,
            Vy: velocity?.Vy ?? 0,
            Omega: velocity?.Omega ?? 0,
            BatteryLevel: battery.BatteryCharge,
            Charging: battery.Charging,
            Reach: battery.Reach,
            Driving: state.Driving,
            Paused: state.Paused,
            OperatingMode: state.OperatingMode,
            OrderId: state.OrderId,
            OrderUpdateId: state.OrderUpdateId,
            LastNodeId: state.LastNodeId,
            LastNodeSequenceId: state.LastNodeSequenceId,
            DistanceSinceLastNode: state.DistanceSinceLastNode,
            EStop: safety?.EStop ?? "NONE",
            FieldViolation: safety?.FieldViolation ?? false,
            Loads: state.Loads.Select(CloneLoad).ToList(),
            Errors: state.Errors.Select(CloneError).ToList(),
            MaxSpeed: _movementConfig.MaxSpeed,
            Acceleration: _movementConfig.Acceleration,
            Deceleration: _movementConfig.Deceleration,
            LiftDurationMs: _actionsConfig.LiftDurationMs,
            LowerDurationMs: _actionsConfig.LowerDurationMs,
            GenericActionDurationMs: _actionsConfig.GenericActionDurationMs,
            LoadStateDelayMs: _actionsConfig.LoadStateDelayMs,
            FullChargeHours: _batteryConfig.FullChargeHours,
            ContinuousOperatingHours: _batteryConfig.ContinuousOperatingHours,
            OrderEchoDelaySeconds: OrderEchoDelaySeconds,
            ActiveNotification: ActiveNotification,
            CurrentNodeId: ResolveCurrentNodeId(),
            CurrentNodeSequenceId: ResolveCurrentNodeSequenceId(),
            CurrentActionId: ResolveCurrentAction()?.ActionId,
            CurrentActionType: ResolveCurrentAction()?.ActionType,
            CurrentActionStatus: ResolveCurrentAction()?.ActionStatus,
            StateUpdatedAtUtc: _timeProvider.GetUtcNow().UtcDateTime,
            PositionInitialized: position?.PositionInitialized ?? true,
            HasPendingOrder: state.NodeStates.Count > 0 || state.EdgeStates.Count > 0 ||
                state.ActionStates.Any(a => a.ActionStatus is not ("FINISHED" or "FAILED")));
    }

    private AgvRuntimeInfo GetConformanceRuntimeInfo()
    {
        var snapshot = _snapshot;
        if (snapshot is null) return AgvRuntimeInfo.Unknown;
        return new AgvRuntimeInfo(
            snapshot.OperatingMode,
            snapshot.PositionInitialized,
            snapshot.HasPendingOrder,
            snapshot.OrderId,
            snapshot.OrderUpdateId,
            snapshot.LastNodeId,
            snapshot.LastNodeSequenceId);
    }

    private string ResolveCurrentNodeId()
    {
        if (_currentOrder != null && _currentNodeIndex >= 0 && _currentNodeIndex < _currentOrder.Nodes.Count)
            return _currentOrder.Nodes[_currentNodeIndex].NodeId ?? string.Empty;
        return _currentState.LastNodeId ?? string.Empty;
    }

    private int ResolveCurrentNodeSequenceId()
    {
        if (_currentOrder != null && _currentNodeIndex >= 0 && _currentNodeIndex < _currentOrder.Nodes.Count)
            return _currentOrder.Nodes[_currentNodeIndex].SequenceId;
        return _currentState.LastNodeSequenceId;
    }

    private ActionState? ResolveCurrentAction()
    {
        return _currentState.ActionStates.LastOrDefault(a => a.ActionStatus is "RUNNING" or "WAITING" or "INITIALIZING" or "PAUSED")
            ?? _currentState.ActionStates.LastOrDefault();
    }

    private void RefreshSnapshot() => _snapshot = CaptureSnapshot();

    private static Load CloneLoad(Load load) => new()
    {
        LoadId = load.LoadId,
        LoadType = load.LoadType,
        LoadPosition = load.LoadPosition,
        Weight = load.Weight
    };

    private static VdaError CloneError(VdaError error) => new()
    {
        ErrorType = error.ErrorType,
        ErrorLevel = error.ErrorLevel,
        ErrorDescription = error.ErrorDescription
    };

    internal static bool HasBlockingErrors(IReadOnlyList<VdaError> errors)
        => errors.Any(e => !string.Equals(e.ErrorLevel, "WARNING", StringComparison.OrdinalIgnoreCase));
}
