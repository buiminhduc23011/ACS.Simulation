using ACS.Simulator.API.Core.Models;

namespace ACS.Simulator.API.Core.Models;

/// <summary>Bản chụp bất biến của trạng thái xe, dùng cho API/SignalR/blocking ngoài actor.</summary>
public sealed record VehicleSnapshot(
    string SerialNumber,
    string IpAddress,
    string MacAddress,
    bool IsConnected,
    bool IsRunning,
    bool IsHoldingActions,
    double X,
    double Y,
    double Theta,
    string MapId,
    double Vx,
    double Vy,
    double Omega,
    double BatteryLevel,
    bool Charging,
    int Reach,
    bool Driving,
    bool Paused,
    string OperatingMode,
    string OrderId,
    int OrderUpdateId,
    string LastNodeId,
    int LastNodeSequenceId,
    double DistanceSinceLastNode,
    string EStop,
    bool FieldViolation,
    IReadOnlyList<Load> Loads,
    IReadOnlyList<VdaError> Errors,
    double MaxSpeed,
    double Acceleration,
    double Deceleration,
    int LiftDurationMs,
    int LowerDurationMs,
    int GenericActionDurationMs,
    int LoadStateDelayMs,
    double FullChargeHours,
    double ContinuousOperatingHours,
    double OrderEchoDelaySeconds,
    ScreenNotification? ActiveNotification,
    string CurrentNodeId = "",
    int CurrentNodeSequenceId = 0,
    string? CurrentActionId = null,
    string? CurrentActionType = null,
    string? CurrentActionStatus = null,
    DateTime StateUpdatedAtUtc = default,
    bool PositionInitialized = true,
    bool HasPendingOrder = false)
{
    public bool HasErrors => Errors.Count > 0;
    public bool HasFatalErrors => Errors.Any(e => !string.Equals(e.ErrorLevel, "WARNING", StringComparison.OrdinalIgnoreCase));
}
