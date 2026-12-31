namespace ACS.Simulator.API.Core.Models;

/// <summary>
/// Một vi phạm/ghi nhận khi đối chiếu message ACS gửi xuống AGV với luật VDA5050.
/// Được gắn vào InboundMqttMessage để hiển thị trên MQTT monitor và ghi ra log.
/// </summary>
public sealed record ConformanceFinding
{
    public string RuleId { get; init; } = string.Empty;
    public string Severity { get; init; } = "WARNING"; // INFO | WARNING | ERROR | FATAL
    public string Message { get; init; } = string.Empty;
    public string? OrderId { get; init; }
    public int? OrderUpdateId { get; init; }
    public string? Expected { get; init; }
    public string? Actual { get; init; }
    public DateTime ObservedAtUtc { get; init; }
}
