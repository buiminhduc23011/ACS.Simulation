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
            OrderEchoDelaySeconds: _orderEchoDelaySeconds,
            ActiveNotification: ActiveNotification);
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
