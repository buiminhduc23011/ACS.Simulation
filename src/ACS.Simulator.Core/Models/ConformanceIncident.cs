namespace ACS.Simulator.API.Core.Models;

public sealed record ConformanceIncidentPayload(
    string Timestamp,
    string TopicType,
    string Topic,
    string Payload,
    bool Accepted,
    string? Note);

/// <summary>Ngữ cảnh lưu kèm finding: raw payload hiện tại + payload trước đó cùng topic + state AGV lúc đó.</summary>
public sealed record ConformanceIncidentContext(
    string IncidentId,
    DateTime CapturedAtUtc,
    ConformanceIncidentPayload Current,
    ConformanceIncidentPayload? PreviousSameTopic,
    string? OperatingMode,
    string? OrderId,
    int? OrderUpdateId,
    string? LastNodeId,
    int? LastNodeSequenceId);
