using ACS.Simulator.API.Core.Models;

namespace ACS.Simulator.API.Models;

public record AgvMapMappingDto(
    string SourceMapId,
    string TargetMapId
);

// Request DTOs

public record CreateAgvRequest(
    string SerialNumber,
    string Manufacturer,
    string? IpAddress,
    string? MacAddress,
    double PosX,
    double PosY,
    double PosTheta,
    string MapId,
    int VehicleShapeId = 1,
    int NavigationTechnologyId = 1,
    List<AgvMapMappingDto>? MapMappings = null
);

public record UpdateAgvRequest(
    string SerialNumber,
    string Manufacturer,
    string? IpAddress,
    string? MacAddress,
    double PosX,
    double PosY,
    double PosTheta,
    string MapId,
    int VehicleShapeId = 1,
    int NavigationTechnologyId = 1,
    List<AgvMapMappingDto>? MapMappings = null
);

public record SetPositionRequest(double X, double Y, double Theta, string MapId);
public record SetBatteryRequest(double Level);
public record SetBatteryChargeRequest(double FullChargeHours);
public record SetBatteryDrainRequest(double ContinuousOperatingHours);
public record SetSpeedRequest(double Speed);
public record SetMotionConfigRequest(double MaxSpeed, double Acceleration, double Deceleration);
public record SetActionsConfigRequest(int LiftDurationMs, int LowerDurationMs, int GenericActionDurationMs, int LoadStateDelayMs);
public record SetOperatingModeRequest(string Mode);
public record SetActionHoldRequest(bool Enabled);
public record SetOrderEchoDelayRequest(double DelaySeconds);

public record AddErrorRequest(
    string ErrorType,
    string ErrorLevel,
    string? Description,
    string? ErrorDescription
);

public record InjectTemplateRequest(string TemplateName);

public record DisconnectRequest(int DurationMs);

public record MqttConfigRequest(string Host, int Port);
public record AcsApiConfigRequest(string BaseUrl);
public record MqttConfigDto(string Host, int Port);
public record AcsApiConfigDto(string BaseUrl);

public record SimMapInfoDto(string MapId, string MapName, int NodeCount, int EdgeCount);

// Response DTOs

public record MotionConfigDto(
    double MaxSpeed,
    double Acceleration,
    double Deceleration
);

public record BatteryConfigDto(
    double FullChargeHours,
    double ChargeRatePerMinute,
    double ContinuousOperatingHours,
    double DrainRatePerMinute
);

public record ActionsConfigDto(
    int LiftDurationMs,
    int LowerDurationMs,
    int GenericActionDurationMs,
    int LoadStateDelayMs
);

public record AgvSummaryDto(
    string Id,
    string SerialNumber,
    string Manufacturer,
    string IpAddress,
    string MacAddress,
    string Status,
    bool IsConnected,
    bool IsRunning,
    double PosX,
    double PosY,
    double PosTheta,
    string MapId,
    double BatteryLevel,
    bool IsCharging,
    bool HasErrors,
    int ErrorCount,
    double SpeedX,
    double SpeedY,
    int LoadCount,
    string OperatingMode = "AUTOMATIC",
    string OrderId = "",
    int OrderUpdateId = 0,
    int VehicleShapeId = 1,
    int NavigationTechnologyId = 1,
    List<AgvMapMappingDto>? MapMappings = null,
    ScreenNotificationDto? ActiveNotification = null,
    bool HoldActions = false,
    double OrderEchoDelaySeconds = 0,
    MotionConfigDto? Motion = null,
    ActionsConfigDto? Actions = null,
    BatteryConfigDto? Battery = null,
    string CurrentNodeId = "",
    int CurrentNodeSequenceId = 0,
    string? CurrentActionId = null,
    string? CurrentActionType = null,
    string? CurrentActionStatus = null,
    DateTime? StateUpdatedAtUtc = null,
    List<ErrorDto>? Errors = null,
    bool Paused = false,
    string LastNodeId = ""
);

/// <summary>Notification currently shown on the AGV screen (ACS → notifications topic).</summary>
public record ScreenNotificationDto(string Type, string Message, DateTime? ExpiresAtUtc);

public record InboundMqttMessageDto(
    DateTime Timestamp,
    string TopicType,
    string Topic,
    string Payload,
    bool Accepted,
    string? Note,
    List<ConformanceFinding> Findings
);

/// <summary>Finding VDA5050 gắn thêm AGV để hiển thị/tổng hợp ở cấp fleet.</summary>
public record FleetConformanceFindingDto(
    string AgvId,
    string SerialNumber,
    string RuleId,
    string Severity,
    string Message,
    string? OrderId,
    int? OrderUpdateId,
    string? Expected,
    string? Actual,
    DateTime ObservedAtUtc,
    string? IncidentId = null
);

/// <summary>Incident raw payload lưu kèm finding để điều tra.</summary>
public record FleetConformanceIncidentDto(
    string IncidentId,
    string AgvId,
    string SerialNumber,
    DateTime CapturedAtUtc,
    ConformanceIncidentPayload Current,
    ConformanceIncidentPayload? PreviousSameTopic,
    string? OperatingMode,
    string? OrderId,
    int? OrderUpdateId,
    string? LastNodeId,
    int? LastNodeSequenceId
);

public record AgvStateDto(
    string SerialNumber,
    bool Driving,
    bool Paused,
    double PosX,
    double PosY,
    double Theta,
    string MapId,
    double BatteryLevel,
    bool IsCharging,
    string OperatingMode,
    List<ErrorDto> Errors,
    bool SafetyStop
);

public record ErrorDto(string ErrorType, string ErrorLevel, string? Description);

public record FleetEventDto(
    string AgvId,
    string EventType,
    string Message,
    DateTime Timestamp
);

public record LogMessageDto(
    string AgvId,
    string Level,
    string Message,
    DateTime Timestamp
);

public record CollisionBlockingConfigRequest(bool Enabled);

public record SimulatorConfigDto(
    MqttConfigDto Mqtt,
    AcsApiConfigDto AcsApi,
    bool CollisionBlockingEnabled
);

public record MapSummaryProxyDto(
    int Id,
    string MapId,
    string MapName,
    string? MapDescription,
    int NodeCount,
    int EdgeCount,
    int StationCount
);
