using ACS.Simulator.API.Core.Models;

namespace ACS.Simulator.API.Core.Services;

/// <summary>Chuẩn hóa blockingType; action an toàn ACS luôn treated là NONE.</summary>
public static class ActionBlockingType
{
    public const string None = "NONE";
    public const string Soft = "SOFT";
    public const string Hard = "HARD";

    public static string Normalize(VdaAction action)
    {
        if (action.ActionType != null &&
            (action.ActionType.Equals(AcsNodeActionType.DisableSafetyFront, StringComparison.OrdinalIgnoreCase) ||
             action.ActionType.Equals(AcsNodeActionType.DisableSafetyRear, StringComparison.OrdinalIgnoreCase)))
        {
            return None;
        }

        var raw = action.BlockingType?.Trim().ToUpperInvariant();
        return raw is None or Soft or Hard ? raw : Hard;
    }

    public static bool IsHard(VdaAction action) => Normalize(action) == Hard;
}

internal enum ActionEffect
{
    None,
    AddLoad,
    RemoveLoad,
    Fail
}

/// <summary>Kế hoạch thực thi một action (duration/effect) không phụ thuộc thời gian thực.</summary>
internal sealed record ActionPlan(
    VdaAction Action,
    ActionState State,
    ActionEffect Effect,
    int DurationMs,
    int LoadDelayMs,
    string? ResultDescription);

/// <summary>Tính duration/effect cho action; không chứa state mutation.</summary>
internal static class ActionExecutor
{
    public static ActionPlan CreatePlan(
        VdaAction action,
        ActionState state,
        ActionsConfig config,
        DateTime nowUtc)
    {
        var type = (action.ActionType ?? string.Empty).Trim().ToUpperInvariant();
        int duration;
        var effect = ActionEffect.None;
        string? resultDescription = null;

        if (IsParamTrue(action, "simFail"))
        {
            return new ActionPlan(action, state, ActionEffect.Fail, 0, 0, "Simulated action failure");
        }

        switch (type)
        {
            case "PICK":
            case "LIFT":
                duration = Math.Max(0, config.LiftDurationMs);
                effect = ActionEffect.AddLoad;
                break;
            case "DROP":
            case "LOWER":
                duration = Math.Max(0, config.LowerDurationMs);
                effect = ActionEffect.RemoveLoad;
                break;
            case "WAIT":
                duration = Math.Max(0, ResolveWaitMs(action));
                break;
            case "ACS.DISABLESAFETYFRONT":
            case "ACS.DISABLESAFETYREAR":
                duration = 0;
                resultDescription = "Simulator debug acknowledgement; no LiDAR behavior is simulated.";
                break;
            default:
                duration = Math.Max(0, config.GenericActionDurationMs + Random.Shared.Next(-500, 501));
                break;
        }

        var loadDelay = effect is ActionEffect.AddLoad or ActionEffect.RemoveLoad
            ? Math.Max(0, config.LoadStateDelayMs)
            : 0;
        return new ActionPlan(action, state, effect, duration, loadDelay, resultDescription);
    }

    public static bool ApplyLoadEffect(ActionPlan plan, Vda5050State state, out bool hasLoad, DateTime nowUtc)
    {
        if (plan.Effect == ActionEffect.AddLoad)
        {
            var loadId = GetParameter(plan.Action, "loadId") ?? $"LOAD_{nowUtc.Ticks}";
            if (IsParamTrue(plan.Action, "simLoadMismatch")) loadId = $"MISMATCH_{nowUtc.Ticks}";
            state.Loads.Add(new Load
            {
                LoadId = loadId,
                LoadType = GetParameter(plan.Action, "loadType") ?? "pallet",
                LoadPosition = GetParameter(plan.Action, "loadPosition") ?? "center",
                Weight = 100.0
            });
            hasLoad = true;
            return true;
        }

        if (plan.Effect == ActionEffect.RemoveLoad)
        {
            RemoveLoadsForAction(plan.Action, state);
            hasLoad = state.Loads.Count > 0;
            return true;
        }

        hasLoad = state.Loads.Count > 0;
        return false;
    }

    public static void RemoveLoadsForAction(VdaAction action, Vda5050State state)
    {
        var loadId = GetParameter(action, "loadId");
        var loadType = GetParameter(action, "loadType");
        var loadPosition = GetParameter(action, "loadPosition");

        if (!string.IsNullOrWhiteSpace(loadId))
        {
            state.Loads.RemoveAll(load => string.Equals(load.LoadId, loadId, StringComparison.OrdinalIgnoreCase));
        }
        else if (!string.IsNullOrWhiteSpace(loadType) || !string.IsNullOrWhiteSpace(loadPosition))
        {
            state.Loads.RemoveAll(load =>
                (string.IsNullOrWhiteSpace(loadType) || string.Equals(load.LoadType, loadType, StringComparison.OrdinalIgnoreCase)) &&
                (string.IsNullOrWhiteSpace(loadPosition) || string.Equals(load.LoadPosition, loadPosition, StringComparison.OrdinalIgnoreCase)));
        }
        else
        {
            state.Loads.Clear();
        }
    }

    public static string? GetParameter(VdaAction action, string key)
        => action.ActionParameters?
            .FirstOrDefault(parameter => string.Equals(parameter.Key, key, StringComparison.OrdinalIgnoreCase))
            ?.Value
            ?.ToString();

    public static bool IsParamTrue(VdaAction action, string key)
        => bool.TryParse(GetParameter(action, key), out var parsed) && parsed;

    private static int ResolveWaitMs(VdaAction action)
    {
        try
        {
            var raw = GetParameter(action, "duration");
            return raw != null ? Convert.ToInt32(raw) : 1000;
        }
        catch
        {
            return 1000;
        }
    }
}

internal enum ScheduledActionPhase
{
    Waiting,
    Running,
    LoadDelay
}

internal sealed class ScheduledAction
{
    public required ActionPlan Plan { get; init; }
    public required CancellationToken Token { get; init; }
    public required DateTime ScheduledAtUtc { get; init; }
    public Func<Task>? OnCompleted { get; init; }
    public ScheduledActionPhase Phase { get; set; } = ScheduledActionPhase.Waiting;
    public DateTime? DueAtUtc { get; set; }
    public bool Held { get; set; }
    public string? OriginalDescription { get; set; }
}

internal sealed class ActionAdvanceResult
{
    public bool StateChanged { get; set; }
    public bool HasPending { get; set; }
    public List<Func<Task>> Completions { get; } = new();
}

/// <summary>Theo dõi action theo deadline; actor gọi Advance, không Task.Delay.</summary>
internal sealed class ActionScheduler
{
    private readonly List<ScheduledAction> _items = new();

    public bool HasPending => _items.Count > 0;
    public int Count => _items.Count;

    public ScheduledAction Schedule(ActionPlan plan, CancellationToken token, Func<Task>? onCompleted, DateTime nowUtc)
    {
        var item = new ScheduledAction
        {
            Plan = plan,
            Token = token,
            ScheduledAtUtc = nowUtc,
            OnCompleted = onCompleted,
            OriginalDescription = plan.State.ResultDescription
        };
        _items.Add(item);
        return item;
    }

    public void Clear() => _items.Clear();

    public List<ScheduledAction> CancelAll()
    {
        var cancelled = new List<ScheduledAction>(_items);
        _items.Clear();
        return cancelled;
    }

    public ActionAdvanceResult Advance(DateTime nowUtc, bool hold, Action<ScheduledAction>? applyCompletionEffect = null)
    {
        var result = new ActionAdvanceResult();
        for (int i = _items.Count - 1; i >= 0; i--)
        {
            var item = _items[i];
            var state = item.Plan.State;

            if (item.Token.IsCancellationRequested)
            {
                state.ActionStatus = "FAILED";
                state.ResultDescription = "Cancelled by cancelOrder or emergency stop";
                _items.RemoveAt(i);
                result.StateChanged = true;
                continue;
            }

            if (hold)
            {
                if (state.ActionStatus != "WAITING" || state.ResultDescription != "Held by simulator action hold")
                {
                    state.ActionStatus = "WAITING";
                    state.ResultDescription = "Held by simulator action hold";
                    result.StateChanged = true;
                }
                item.Held = true;
                item.DueAtUtc = null;
                continue;
            }

            if (item.Held)
            {
                item.Held = false;
                state.ResultDescription = item.OriginalDescription;
                result.StateChanged = true;
                if (item.Phase == ScheduledActionPhase.Running)
                    item.DueAtUtc = nowUtc.AddMilliseconds(item.Plan.DurationMs);
            }

            switch (item.Phase)
            {
                case ScheduledActionPhase.Waiting:
                    item.Phase = ScheduledActionPhase.Running;
                    state.ActionStatus = "RUNNING";
                    if (item.Plan.ResultDescription != null) state.ResultDescription = item.Plan.ResultDescription;
                    item.DueAtUtc = item.ScheduledAtUtc.AddMilliseconds(item.Plan.DurationMs);
                    result.StateChanged = true;
                    if (item.Plan.Effect == ActionEffect.Fail)
                    {
                        state.ActionStatus = "FAILED";
                        state.ResultDescription = item.Plan.ResultDescription ?? "Action failed";
                        _items.RemoveAt(i);
                        continue;
                    }
                    if (item.Plan.DurationMs > 0 && nowUtc < item.DueAtUtc.Value) continue;
                    goto case ScheduledActionPhase.Running;

                case ScheduledActionPhase.Running:
                    if (item.DueAtUtc.HasValue && nowUtc < item.DueAtUtc.Value) continue;
                    if (item.Plan.LoadDelayMs > 0 && item.Plan.Effect is ActionEffect.AddLoad or ActionEffect.RemoveLoad)
                    {
                        item.Phase = ScheduledActionPhase.LoadDelay;
                        item.DueAtUtc = nowUtc.AddMilliseconds(item.Plan.LoadDelayMs);
                        result.StateChanged = true;
                        continue;
                    }
                    ApplyAndComplete(i, item, result, applyCompletionEffect);
                    break;

                case ScheduledActionPhase.LoadDelay:
                    if (item.DueAtUtc.HasValue && nowUtc < item.DueAtUtc.Value) continue;
                    ApplyAndComplete(i, item, result, applyCompletionEffect);
                    break;
            }
        }

        result.HasPending = _items.Count > 0;
        return result;
    }

    private void ApplyAndComplete(
        int index,
        ScheduledAction item,
        ActionAdvanceResult result,
        Action<ScheduledAction>? applyCompletionEffect)
    {
        applyCompletionEffect?.Invoke(item);
        CompleteItem(index, item, result);
    }

    private void CompleteItem(int index, ScheduledAction item, ActionAdvanceResult result)
    {
        item.Plan.State.ActionStatus = "FINISHED";
        if (item.Plan.ResultDescription != null) item.Plan.State.ResultDescription = item.Plan.ResultDescription;
        _items.RemoveAt(index);
        result.StateChanged = true;
        if (item.OnCompleted != null) result.Completions.Add(item.OnCompleted);
    }
}
