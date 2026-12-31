namespace ACS.Simulator.API.Core.Models;

/// <summary>
/// Ring-buffer entry for ACS → AGV MQTT traffic (order / instantActions / notifications) used by the control debug panel.
/// </summary>
public sealed class InboundMqttMessage
{
    public DateTime Timestamp { get; init; }
    public string TopicType { get; init; } = string.Empty; // "order" | "instantActions" | "notifications"
    public string Topic { get; init; } = string.Empty;
    public string Payload { get; init; } = string.Empty;
    public bool Accepted { get; init; }
    public string? Note { get; init; }

    /// <summary>Kết quả kiểm tra VDA5050 2.1 cho message này (rỗng = đạt).</summary>
    public List<ConformanceFinding> Findings { get; init; } = new();
}
