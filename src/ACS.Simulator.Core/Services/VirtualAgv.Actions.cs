using ACS.Simulator.API.Core.Models;
using Microsoft.Extensions.Logging;

namespace ACS.Simulator.API.Core.Services;

/// <summary>
/// VirtualAgv — Actions: schedule PICK/DROP/WAIT actions theo deadline, load state,
/// error management, emergency stop, localization restore.
/// </summary>
public partial class VirtualAgv
{
    private Task ExecuteActionAsync(VdaAction action) => ScheduleActionAsync(action, onCompleted: null);

    // Không await thời gian action: chỉ đăng ký deadline rồi trả về cho actor.
    private async Task ScheduleActionAsync(VdaAction action, Func<Task>? onCompleted)
    {
        _logger.LogInformation("AGV {SerialNumber} scheduling action {ActionType} (id: {ActionId}, blocking: {Blocking})",
            _config.SerialNumber, action.ActionType, action.ActionId, ActionBlockingType.Normalize(action));

        var actionState = UpsertActionState(action, "WAITING");
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var plan = ActionExecutor.CreatePlan(action, actionState, _actionsConfig, now);
        var ct = _actionCts?.Token ?? CancellationToken.None;
        _actionScheduler.Schedule(plan, ct, onCompleted, now);
        EnsureActionTimer();
        await PublishStateAsync(true);
    }

    private async Task AdvanceActionsAsync(DateTime? nowOverride = null)
    {
        if (!_actionScheduler.HasPending)
        {
            StopActionTimerIfIdle();
            return;
        }

        var now = nowOverride ?? _timeProvider.GetUtcNow().UtcDateTime;
        var result = _actionScheduler.Advance(now, _holdActions, item =>
        {
            if (ActionExecutor.ApplyLoadEffect(item.Plan, _currentState, out var hasLoad, now))
            {
                _hasLoad = hasLoad;
                _logger.LogInformation("AGV {SerialNumber} applied load effect for {ActionType}",
                    _config.SerialNumber, item.Plan.Action.ActionType);
            }
        });

        if (result.StateChanged)
        {
            await PublishStateAsync(true);
            _lastActionPublishAt = now;
        }

        foreach (var completion in result.Completions)
        {
            try { await completion(); }
            catch (Exception ex)
            {
                _logger.LogError(ex, "{Serial} action continuation failed", _config.SerialNumber);
            }
        }

        if (_actionScheduler.HasPending && (now - _lastActionPublishAt) >= TimeSpan.FromSeconds(1))
        {
            await PublishStateAsync(false);
            _lastActionPublishAt = now;
        }

        if (!_actionScheduler.HasPending) StopActionTimerIfIdle();
        else EnsureActionTimer();
    }

    private void CancelScheduledActions(string reason)
    {
        var cancelled = _actionScheduler.CancelAll();
        foreach (var item in cancelled)
        {
            item.Plan.State.ActionStatus = "FAILED";
            item.Plan.State.ResultDescription = reason;
        }
        _pendingHardNodeActions.Clear();
        if (cancelled.Count > 0)
            _logger.LogInformation("{Serial} cancelled {Count} scheduled action(s)", _config.SerialNumber, cancelled.Count);
    }

    private static string? GetActionParameterString(VdaAction action, string key)
        => ActionExecutor.GetParameter(action, key);

    private static bool GetActionParameterBool(VdaAction action, string key)
        => ActionExecutor.IsParamTrue(action, key);

    // Internal: runs inside event loop
    private async Task LiftInternalAsync()
    {
        if (_isRunning)
        {
            await ScheduleManualLoadActionAsync("PICK", "LIFT", addLoad: true, "Completed by simulator lift control");
            return;
        }

        var ct = _actionCts?.Token ?? CancellationToken.None;
        var action = FindCurrentNodeLoadAction("PICK", "LIFT");
        if (action != null)
        {
            UpsertActionState(action, "RUNNING").ResultDescription = "Completed by simulator lift control";
            await PublishStateAsync(true);
        }

        try { await Task.Delay(_actionsConfig.LiftDurationMs, ct); } catch (OperationCanceledException) { return; }
        _hasLoad = true;
        _currentState.Loads.Add(new Load
        {
            LoadId = action == null ? $"LOAD_{_timeProvider.GetUtcNow().UtcDateTime.Ticks}" : GetActionParameterString(action, "loadId") ?? $"LOAD_{_timeProvider.GetUtcNow().UtcDateTime.Ticks}",
            LoadType = action == null ? "pallet" : GetActionParameterString(action, "loadType") ?? "pallet",
            LoadPosition = action == null ? "center" : GetActionParameterString(action, "loadPosition") ?? "center",
            Weight = 100.0
        });
        if (action != null)
        {
            UpsertActionState(action, "FINISHED").ResultDescription = "Completed by simulator lift control";
        }

        _logger.LogInformation("AGV {SerialNumber} lift complete", _config.SerialNumber);
        await PublishStateAsync(true);
        RefreshSnapshot();
    }

    private async Task LowerInternalAsync()
    {
        if (_isRunning)
        {
            await ScheduleManualLoadActionAsync("DROP", "LOWER", addLoad: false, "Completed by simulator lower control");
            return;
        }

        var ct = _actionCts?.Token ?? CancellationToken.None;
        var action = FindCurrentNodeLoadAction("DROP", "LOWER");
        if (action != null)
        {
            UpsertActionState(action, "RUNNING").ResultDescription = "Completed by simulator lower control";
            await PublishStateAsync(true);
        }

        try { await Task.Delay(_actionsConfig.LowerDurationMs, ct); } catch (OperationCanceledException) { return; }
        if (action == null)
        {
            _currentState.Loads.Clear();
        }
        else
        {
            RemoveLoadsForAction(action);
            UpsertActionState(action, "FINISHED").ResultDescription = "Completed by simulator lower control";
        }

        _hasLoad = _currentState.Loads.Count > 0;
        _logger.LogInformation("AGV {SerialNumber} lower complete", _config.SerialNumber);
        await PublishStateAsync(true);
        RefreshSnapshot();
    }

    private async Task ScheduleManualLoadActionAsync(string actionType, string currentActionType, bool addLoad, string description)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var action = FindCurrentNodeLoadAction(currentActionType);
        ActionState state;
        if (action != null)
        {
            state = UpsertActionState(action, "RUNNING");
            state.ResultDescription = description;
        }
        else
        {
            action = new VdaAction { ActionType = actionType, ActionId = $"manual-{actionType.ToLowerInvariant()}-{now.Ticks}" };
            state = new ActionState { ActionId = action.ActionId, ActionType = actionType, ActionStatus = "RUNNING", ResultDescription = description };
        }

        var duration = addLoad ? _actionsConfig.LiftDurationMs : _actionsConfig.LowerDurationMs;
        var plan = new ActionPlan(
            action, state,
            addLoad ? ActionEffect.AddLoad : ActionEffect.RemoveLoad,
            Math.Max(0, duration), 0, description);
        _actionScheduler.Schedule(plan, _actionCts?.Token ?? CancellationToken.None, onCompleted: null, now);
        EnsureActionTimer();
        _logger.LogInformation("AGV {SerialNumber} scheduled manual {ActionType}", _config.SerialNumber, actionType);
        await PublishStateAsync(true);
    }

    private ActionState UpsertActionState(VdaAction action, string status)
    {
        var actionState = _currentState.ActionStates.FirstOrDefault(existing =>
            string.Equals(existing.ActionId, action.ActionId, StringComparison.OrdinalIgnoreCase));
        if (actionState == null)
        {
            actionState = new ActionState
            {
                ActionId = action.ActionId,
                ActionType = action.ActionType,
                ActionDescription = action.ActionDescription
            };
            _currentState.ActionStates.Add(actionState);
        }

        actionState.ActionStatus = status;
        return actionState;
    }

    private VdaAction? FindCurrentNodeLoadAction(params string[] actionTypes)
    {
        if (_currentOrder == null ||
            _currentNodeIndex < 0 ||
            _currentNodeIndex >= _currentOrder.Nodes.Count)
        {
            return null;
        }

        var node = _currentOrder.Nodes[_currentNodeIndex];
        return node.Actions?.LastOrDefault(action =>
            actionTypes.Any(type => string.Equals(action.ActionType, type, StringComparison.OrdinalIgnoreCase)));
    }

    private void RemoveLoadsForAction(VdaAction action)
        => ActionExecutor.RemoveLoadsForAction(action, _currentState);

    // ── Error Management ─────────────────────────────────────────────────

    public async Task AddErrorAsync(string errorType, string errorLevel = "WARNING", string? description = null)
    {
        // AGV stop: loop không chạy — áp dụng trực tiếp như các lệnh preset khác,
        // nếu không lỗi chỉ nằm trong channel tới khi start và UI tưởng bị từ chối.
        if (!_isRunning)
        {
            _currentState.Errors.Add(new VdaError
            {
                ErrorType = errorType,
                ErrorLevel = errorLevel,
                ErrorDescription = description
            });
            PauseMovement();
            RefreshSnapshot();
            return;
        }

        _commandChannel.Writer.TryWrite(new AddErrorCmd(errorType, errorLevel, description));
        await Task.CompletedTask;
    }

    public async Task<bool> ClearErrorAsync(string errorType)
    {
        bool exists = GetSnapshot().Errors.Any(e => e.ErrorType.Equals(errorType, StringComparison.OrdinalIgnoreCase));
        _commandChannel.Writer.TryWrite(new ClearErrorCmd(errorType));
        await Task.CompletedTask;
        return exists;
    }

    public async Task<int> ClearAllErrorsAsync()
    {
        int count = GetSnapshot().Errors.Count;
        if (!_isRunning)
        {
            _currentState.Errors.Clear();
            _currentState.SafetyState.EStop = "NONE";
            _currentState.SafetyState.FieldViolation = false;
            _currentState.Paused = false;
            _pauseLatched = false;
            RestorePosition();
            RefreshSnapshot();
            return count;
        }

        _commandChannel.Writer.TryWrite(new ClearErrorCmd(null));
        await Task.CompletedTask;
        return count;
    }

    /// <summary>Inject a predefined error template with its side-effect applied.</summary>
    public async Task InjectErrorTemplateAsync(ErrorTemplate template)
    {
        if (!_isRunning)
        {
            await InjectErrorTemplateInternalAsync(template);
            RefreshSnapshot();
            return;
        }

        _commandChannel.Writer.TryWrite(new InjectErrorTemplateCmd(template));
        await Task.CompletedTask;
    }

    // Internal version runs inside event loop
    private async Task InjectErrorTemplateInternalAsync(ErrorTemplate template)
    {
        _logger.LogWarning("AGV {SerialNumber} injecting error template: {Name} (level: {Level})",
            _config.SerialNumber, template.Name, template.ErrorLevel);
        _currentState.Errors.RemoveAll(e => e.ErrorType == template.ErrorType);
        _currentState.Errors.Add(new VdaError
        {
            ErrorType = template.ErrorType, ErrorLevel = template.ErrorLevel, ErrorDescription = template.Description
        });
        // Any error injection immediately stops movement
        _isMoving = false;
        _currentSpeed = 0.0;
        _currentState.Driving = false;
        ZeroStoppedVelocities();
        StopVisualizationTimer();

        switch (template.SideEffect)
        {
            case ErrorSideEffect.ReduceSpeed50Percent:
                _movementConfig.MaxSpeed *= 0.5;
                _logger.LogWarning("AGV {SerialNumber} speed reduced to {Speed} m/s and stopped due to error", _config.SerialNumber, _movementConfig.MaxSpeed);
                break;
            case ErrorSideEffect.StopMovement:
                _logger.LogWarning("AGV {SerialNumber} movement stopped due to error", _config.SerialNumber);
                break;
            case ErrorSideEffect.EmergencyStop:
                _currentState.Paused = true;
                _currentState.SafetyState.EStop = "MANUAL";
                _currentState.SafetyState.FieldViolation = true;
                _actionCts?.Cancel();
                CancelScheduledActions("Cancelled by cancelOrder or emergency stop");
                _logger.LogCritical("AGV {SerialNumber} EMERGENCY STOP activated", _config.SerialNumber);
                break;
            case ErrorSideEffect.LocalizationLost:
                _currentState.AgvPosition!.PositionInitialized = false;
                _currentState.AgvPosition.LocalizationScore = 0.0;
                _logger.LogCritical("AGV {SerialNumber} localization LOST", _config.SerialNumber);
                break;
            case ErrorSideEffect.ClearLoads:
                _hasLoad = false;
                _currentState.Loads.Clear();
                _logger.LogCritical("AGV {SerialNumber} loads CLEARED due to drop", _config.SerialNumber);
                break;
        }
        await PublishStateAsync(true);
    }

    public async Task ClearEmergencyStopAsync()
    {
        _commandChannel.Writer.TryWrite(new ClearEmergencyStopCmd());
        await Task.CompletedTask;
    }

    public async Task RestoreLocalizationAsync()
    {
        _commandChannel.Writer.TryWrite(new RestoreLocalizationCmd());
        await Task.CompletedTask;
    }

    /// <summary>Get current errors list</summary>
    public IReadOnlyList<VdaError> GetErrors() => GetSnapshot().Errors;

    /// <summary>Check if AGV has any errors</summary>
    public bool HasErrors => GetSnapshot().HasErrors;

    /// <summary>Check if AGV has any fatal errors</summary>
    public bool HasFatalErrors => GetSnapshot().HasFatalErrors;
}
