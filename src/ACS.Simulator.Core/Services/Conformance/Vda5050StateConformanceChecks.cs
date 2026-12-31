using ACS.Simulator.API.Core.Models;

namespace ACS.Simulator.API.Core.Services;

/// <summary>Tự kiểm tra state simulator publish ra theo VDA5050 2.0 (self-check).</summary>
public static class Vda5050StateConformanceChecks
{
    private static readonly HashSet<string> ValidActionStatuses =
        new(StringComparer.OrdinalIgnoreCase) { "WAITING", "RUNNING", "PAUSED", "FINISHED", "FAILED" };
    private static readonly HashSet<string> ValidOperatingModes =
        new(StringComparer.OrdinalIgnoreCase) { "AUTOMATIC", "SEMIAUTOMATIC", "MANUAL", "SERVICE", "TEACHIN" };
    private static readonly HashSet<string> ValidEStopStates =
        new(StringComparer.OrdinalIgnoreCase) { "NONE", "AUTOACK", "MANUAL", "REMOTE" };
    private const double Pi = Math.PI;

    public static List<ConformanceFinding> ValidateState(Vda5050State? state, DateTime observedAtUtc)
    {
        var findings = new List<ConformanceFinding>();
        if (state is null)
        {
            Add(findings, "VDA-STATE-NULL", "ERROR", "State null", observedAtUtc);
            return findings;
        }

        if (string.IsNullOrWhiteSpace(state.Version) ||
            !state.Version.Trim().StartsWith(Vda5050ConformanceChecks.ExpectedVersionPrefix, StringComparison.Ordinal))
            Add(findings, "VDA-STATE-VERSION", "WARNING",
                $"State publish version='{state.Version}' không phải {Vda5050ConformanceChecks.ExpectedVersionPrefix}.x",
                observedAtUtc, expected: "2.0.x", actual: state.Version);

        if (state.HeaderId < 0 || state.HeaderId > uint.MaxValue)
            Add(findings, "VDA-STATE-HEADER", "ERROR",
                $"State headerId={state.HeaderId} ngoài uint32", observedAtUtc,
                expected: $"0..{uint.MaxValue}", actual: state.HeaderId.ToString());

        if (!DateTimeOffset.TryParse(state.Timestamp, null,
                System.Globalization.DateTimeStyles.RoundtripKind, out _))
            Add(findings, "VDA-STATE-TIMESTAMP", "WARNING",
                $"State timestamp='{state.Timestamp}' không phải ISO-8601", observedAtUtc,
                expected: "ISO-8601", actual: state.Timestamp);

        if (string.IsNullOrWhiteSpace(state.Manufacturer) || string.IsNullOrWhiteSpace(state.SerialNumber))
            Add(findings, "VDA-STATE-IDENTITY", "ERROR",
                "State thiếu manufacturer/serialNumber", observedAtUtc);

        if (state.OrderUpdateId < 0)
            Add(findings, "VDA-STATE-ORDER", "ERROR",
                "State orderUpdateId âm", observedAtUtc,
                expected: ">= 0", actual: state.OrderUpdateId.ToString(), state.OrderId, state.OrderUpdateId);

        if (!ValidOperatingModes.Contains(state.OperatingMode?.Trim() ?? string.Empty))
            Add(findings, "VDA-STATE-MODE", "ERROR",
                $"State operatingMode='{state.OperatingMode}' không hợp lệ", observedAtUtc,
                expected: "AUTOMATIC|SEMIAUTOMATIC|MANUAL|SERVICE|TEACHIN", actual: state.OperatingMode);

        if (state.Paused && state.Driving)
            Add(findings, "VDA-STATE-PAUSED-DRIVING", "ERROR",
                "State vừa paused=true vừa driving=true", observedAtUtc,
                expected: "paused và driving không đồng thời true", actual: "paused=true, driving=true");

        if (state.LastNodeSequenceId < 0)
            Add(findings, "VDA-STATE-LASTNODE", "ERROR",
                "State lastNodeSequenceId âm", observedAtUtc,
                expected: ">= 0", actual: state.LastNodeSequenceId.ToString(),
                state.OrderId, state.OrderUpdateId);

        var battery = state.BatteryState;
        if (battery is not null &&
            (!double.IsFinite(battery.BatteryCharge) || battery.BatteryCharge < 0 || battery.BatteryCharge > 100))
            Add(findings, "VDA-STATE-BATTERY", "ERROR",
                $"State batteryCharge={battery.BatteryCharge} ngoài [0,100]", observedAtUtc,
                expected: "0..100", actual: battery.BatteryCharge.ToString(),
                state.OrderId, state.OrderUpdateId);
        if (battery is not null && battery.Reach < 0)
            Add(findings, "VDA-STATE-BATTERY", "ERROR",
                $"State battery reach={battery.Reach} âm", observedAtUtc,
                expected: ">= 0", actual: battery.Reach.ToString(), state.OrderId, state.OrderUpdateId);

        var safety = state.SafetyState;
        if (safety is not null && !ValidEStopStates.Contains(safety.EStop?.Trim() ?? string.Empty))
            Add(findings, "VDA-STATE-ESTOP", "ERROR",
                $"State eStop='{safety.EStop}' không hợp lệ", observedAtUtc,
                expected: "NONE|AUTOACK|MANUAL|REMOTE", actual: safety.EStop);

        var pos = state.AgvPosition;
        if (pos is not null)
        {
            if (!double.IsFinite(pos.X) || !double.IsFinite(pos.Y) || !double.IsFinite(pos.Theta) ||
                pos.Theta < -Pi - 1e-6 || pos.Theta > Pi + 1e-6)
                Add(findings, "VDA-STATE-POSITION", "ERROR",
                    $"State agvPosition không hợp lệ ({pos.X}, {pos.Y}, theta={pos.Theta})", observedAtUtc,
                    expected: "x/y hữu hạn, theta trong [-π, π]", actual: $"theta={pos.Theta}",
                    state.OrderId, state.OrderUpdateId);
            if (pos.PositionInitialized && string.IsNullOrWhiteSpace(pos.MapId))
                Add(findings, "VDA-STATE-POSITION", "ERROR",
                    "State positionInitialized=true nhưng mapId rỗng", observedAtUtc,
                    expected: "mapId khác rỗng", actual: "rỗng", state.OrderId, state.OrderUpdateId);
        }

        var v = state.Velocity;
        if (v is not null && (!double.IsFinite(v.Vx) || !double.IsFinite(v.Vy) || !double.IsFinite(v.Omega)))
            Add(findings, "VDA-STATE-VELOCITY", "ERROR",
                "State velocity chứa giá trị không hữu hạn", observedAtUtc,
                orderId: state.OrderId, orderUpdateId: state.OrderUpdateId);

        foreach (var action in state.ActionStates ?? [])
        {
            if (action is null) continue;
            if (string.IsNullOrWhiteSpace(action.ActionId))
                Add(findings, "VDA-STATE-ACTION", "ERROR",
                    "State actionStates có actionId rỗng", observedAtUtc,
                    orderId: state.OrderId, orderUpdateId: state.OrderUpdateId);
            if (!ValidActionStatuses.Contains(action.ActionStatus?.Trim() ?? string.Empty))
                Add(findings, "VDA-STATE-ACTION", "ERROR",
                    $"State action '{action.ActionId}' có actionStatus='{action.ActionStatus}' không hợp lệ",
                    observedAtUtc, expected: "WAITING|RUNNING|PAUSED|FINISHED|FAILED",
                    actual: action.ActionStatus, state.OrderId, state.OrderUpdateId);
        }

        var seenNodeSeq = new HashSet<int>();
        foreach (var nodeState in state.NodeStates ?? [])
        {
            if (nodeState is null) continue;
            if (!seenNodeSeq.Add(nodeState.SequenceId))
                Add(findings, "VDA-STATE-HORIZON", "ERROR",
                    $"State nodeStates lặp sequenceId={nodeState.SequenceId}", observedAtUtc,
                    expected: "sequenceId duy nhất", actual: nodeState.SequenceId.ToString(),
                    state.OrderId, state.OrderUpdateId);
        }

        foreach (var load in state.Loads ?? [])
        {
            if (load is null) continue;
            if (!double.IsFinite(load.Weight) || load.Weight < 0)
                Add(findings, "VDA-STATE-LOAD", "ERROR",
                    $"State load '{load.LoadId}' có weight={load.Weight} âm/không hữu hạn", observedAtUtc,
                    expected: ">= 0", actual: load.Weight.ToString(), state.OrderId, state.OrderUpdateId);
        }

        return findings;
    }

    private static void Add(
        List<ConformanceFinding> findings,
        string ruleId,
        string severity,
        string message,
        DateTime observedAtUtc,
        string? expected = null,
        string? actual = null,
        string? orderId = null,
        int? orderUpdateId = null)
    {
        findings.Add(new ConformanceFinding
        {
            RuleId = ruleId,
            Severity = severity,
            Message = message,
            OrderId = orderId,
            OrderUpdateId = orderUpdateId,
            Expected = expected,
            Actual = actual,
            ObservedAtUtc = observedAtUtc == default ? DateTime.UtcNow : observedAtUtc
        });
    }
}
