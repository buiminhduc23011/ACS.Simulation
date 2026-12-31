using ACS.Simulator.API.Core.Models;
using Microsoft.Extensions.Logging;

namespace ACS.Simulator.API.Core.Services;

/// <summary>Quản lý vòng đời xe và xử lý tuần tự các lệnh trong hàng đợi.</summary>
public partial class VirtualAgv
{
    public async Task StartAsync()
    {
        if (_isRunning) return;
        _isRunning = true;
        _loopCts = new CancellationTokenSource();

        // Mỗi loại tick chỉ giữ tối đa 1 lệnh chờ để actor bận action không bị dồn tick.
        _movementTickQueued = 0;
        _stateTickQueued = 0;
        _visualizationTickQueued = 0;
        _actionTickQueued = 0;
        _statePublishTimer = new Timer(
            _ => EnqueueTickOnce(ref _stateTickQueued, new StatePublishTickCmd(false)),
            null,
            TimeSpan.FromMilliseconds(_statePublishConfig.PeriodicInterval),
            TimeSpan.FromMilliseconds(_statePublishConfig.PeriodicInterval));

        _movementTimer = new Timer(
            _ => EnqueueTickOnce(ref _movementTickQueued, MovementTickCmd.Instance),
            null,
            TimeSpan.FromMilliseconds(_movementConfig.MovementUpdateInterval),
            TimeSpan.FromMilliseconds(_movementConfig.MovementUpdateInterval));

        _eventLoopTask = Task.Run(() => RunEventLoopAsync(_loopCts.Token));

        _logger.LogInformation("{Serial} started", _config.SerialNumber);
        RefreshSnapshot();
        await Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        if (!_isRunning) return;
        _isRunning = false;

        // Huỷ action đang chạy để event loop thoát nhanh, không chờ hết action.
        _actionCts?.Cancel();
        await DisconnectAsync();

        StopTimers();

        // Đóng đầu ghi sau khi dừng timer để xử lý nốt lệnh đang chờ.
        _commandChannel.Writer.TryComplete();

        if (_eventLoopTask != null)
        {
            try { await _eventLoopTask.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (TimeoutException)
            {
                _logger.LogWarning("{Serial} cancelled the event loop after 5s", _config.SerialNumber);
                _loopCts?.Cancel();
            }
            catch (OperationCanceledException) { }
        }

        _loopCts?.Dispose();
        _loopCts = null;
        _eventLoopTask = null;

        var actionCts = _actionCts;
        ClearMissionState();
        actionCts?.Dispose();

        // Lần khởi động sau cần kênh mới vì kênh cũ đã đóng.
        _commandChannel = CreateCommandChannel();
        RefreshSnapshot();
        _logger.LogInformation("{Serial} stopped", _config.SerialNumber);
    }

    private void EnqueueTickOnce(ref int pendingFlag, AgvCommand command)
    {
        if (Interlocked.Exchange(ref pendingFlag, 1) != 0) return;
        if (!_commandChannel.Writer.TryWrite(command))
            Interlocked.Exchange(ref pendingFlag, 0);
    }

    private void StopTimers()
    {
        _statePublishTimer?.Dispose();
        _statePublishTimer = null;
        _movementTimer?.Dispose();
        _movementTimer = null;
        _manualPositionTimer?.Dispose();
        _manualPositionTimer = null;
        _actionTimer?.Dispose();
        _actionTimer = null;
        Interlocked.Exchange(ref _actionTickQueued, 0);
        StopVisualizationTimer();
    }

    private void EnsureActionTimer()
    {
        if (!_isRunning || _disposed || !_actionScheduler.HasPending || _actionTimer != null) return;
        _actionTickQueued = 0;
        _actionTimer = new Timer(
            _ => EnqueueTickOnce(ref _actionTickQueued, ActionTickCmd.Instance),
            null,
            TimeSpan.FromMilliseconds(100),
            TimeSpan.FromMilliseconds(100));
    }

    private void StopActionTimerIfIdle()
    {
        if (_actionScheduler.HasPending) return;
        _actionTimer?.Dispose();
        _actionTimer = null;
        Interlocked.Exchange(ref _actionTickQueued, 0);
    }

    public void Dispose()
    {
        if (_disposed) return;

        StopTimers();
        _loopCts?.Cancel();
        _loopCts?.Dispose();
        _actionCts?.Cancel();
        _actionCts?.Dispose();
        _actionScheduler.Clear();
        _mqttConnection.Dispose();
        _mqttClient?.Dispose();

        _disposed = true;
        GC.SuppressFinalize(this);
    }

    private async Task RunEventLoopAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var cmd in _commandChannel.Reader.ReadAllAsync(ct))
            {
                try
                {
                    await DispatchCommandAsync(cmd);
                    RefreshSnapshot();
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (OperationCanceledException)
                {
                    // Lệnh mới đã hủy action cũ, vòng lặp tiếp tục nhận lệnh.
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "{Serial} could not process {Cmd}",
                        _config.SerialNumber, cmd.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task DispatchCommandAsync(AgvCommand cmd)
    {
        switch (cmd)
        {
            case MovementTickCmd:
                Interlocked.Exchange(ref _movementTickQueued, 0);
                await UpdateMovementAsync();
                break;

            case StatePublishTickCmd s:
                Interlocked.Exchange(ref _stateTickQueued, 0);
                await PublishStateAsync(s.Immediate);
                break;

            case ActionTickCmd:
                Interlocked.Exchange(ref _actionTickQueued, 0);
                await AdvanceActionsAsync();
                break;

            case VisualizationTickCmd:
                Interlocked.Exchange(ref _visualizationTickQueued, 0);
                await PublishVisualizationAsync();
                break;

            case ProcessOrderCmd o:
                if (!IsManualOperatingMode()) await ProcessOrderAsync(o.Order);
                break;

            case ProcessInstantActionsCmd ia:
                // MANUAL vẫn nhận lệnh điều khiển tức thời.
                await ProcessInstantActionsAsync(ia.Actions);
                break;

            case SetOperatingModeCmd m:
                m.Completion.TrySetResult(await SetOperatingModeInternalAsync(m.Mode));
                break;

            case ClearOrderStateCmd:
                await ClearOrderStateInternalAsync();
                break;

            case SetPositionCmd s:
                SetPositionInternal(s.X, s.Y, s.Theta, s.MapId);
                break;

            case SetBatteryCmd b:
                ApplyBatteryLevel(b.Level);
                await PublishStateAsync(true);
                break;

            case SetBatteryChargeCmd bc:
                ApplyBatteryChargeHours(bc.FullChargeHours);
                break;

            case SetBatteryDrainCmd bd:
                ApplyBatteryDrainHours(bd.ContinuousOperatingHours);
                break;

            case SetSpeedCmd s:
                _movementConfig.MaxSpeed = s.Speed;
                break;

            case SetMotionConfigCmd m:
                _movementConfig.MaxSpeed = m.MaxSpeed;
                _movementConfig.Acceleration = m.Acceleration;
                _movementConfig.Deceleration = m.Deceleration;
                // Kẹp tốc hiện tại nếu đang chạy nhanh hơn trần mới.
                if (_currentSpeed > m.MaxSpeed) _currentSpeed = m.MaxSpeed;
                break;

            case SetActionsConfigCmd ac:
                _actionsConfig.LiftDurationMs = ac.LiftDurationMs;
                _actionsConfig.LowerDurationMs = ac.LowerDurationMs;
                _actionsConfig.GenericActionDurationMs = ac.GenericActionDurationMs;
                _actionsConfig.LoadStateDelayMs = ac.LoadStateDelayMs;
                break;

            case AddErrorCmd a:
                _currentState.Errors.Add(new VdaError
                {
                    ErrorType = a.ErrorType,
                    ErrorLevel = a.ErrorLevel,
                    ErrorDescription = a.Description
                });
                PauseMovement();
                _logger.LogWarning("{Serial} stopped due to {Type} ({Level})", _config.SerialNumber, a.ErrorType, a.ErrorLevel);
                await PublishStateAsync(true);
                break;

            case ClearErrorCmd c:
                if (c.ErrorType == null)
                {
                    _currentState.Errors.Clear();
                    _currentState.SafetyState.EStop = "NONE";
                    _currentState.SafetyState.FieldViolation = false;
                    _currentState.Paused = false;
                    _pauseLatched = false;
                    RestorePosition();
                }
                else
                {
                    _currentState.Errors.RemoveAll(e =>
                        e.ErrorType.Equals(c.ErrorType, StringComparison.OrdinalIgnoreCase));

                    if (c.ErrorType.Equals("safety", StringComparison.OrdinalIgnoreCase) ||
                        c.ErrorType.Equals("EMERGENCY_STOP", StringComparison.OrdinalIgnoreCase))
                    {
                        _currentState.SafetyState.EStop = "NONE";
                        _currentState.SafetyState.FieldViolation = false;
                        _currentState.Paused = false;
                    }

                    if (IsLocalizationError(c.ErrorType)) RestorePosition();
                }

                await PublishStateAsync(true);
                await TryResumeMovementAsync();
                break;

            case InjectErrorTemplateCmd it:
                await InjectErrorTemplateInternalAsync(it.Template);
                break;

            case LiftCmd:
                await LiftInternalAsync();
                break;

            case LowerCmd:
                await LowerInternalAsync();
                break;

            case ClearLoadsCmd c:
                var clearedLoads = _currentState.Loads.Count;
                _currentState.Loads.Clear();
                _hasLoad = false;
                await PublishStateAsync(true);
                c.Completion.TrySetResult(clearedLoads);
                break;

            case ClearEmergencyStopCmd:
                _currentState.SafetyState.EStop = "NONE";
                _currentState.SafetyState.FieldViolation = false;
                _currentState.Paused = false;
                _pauseLatched = false;
                _currentState.Errors.RemoveAll(e =>
                    e.ErrorType.Equals("safety", StringComparison.OrdinalIgnoreCase) ||
                    e.ErrorType.Equals("EMERGENCY_STOP", StringComparison.OrdinalIgnoreCase));
                await PublishStateAsync(true);
                await TryResumeMovementAsync();
                break;

            case RestoreLocalizationCmd:
                RestorePosition();
                _currentState.Errors.RemoveAll(e => IsLocalizationError(e.ErrorType));
                await PublishStateAsync(true);
                await TryResumeMovementAsync();
                break;

            case ManualPositionStopCmd:
                _manualPositionTimer?.Dispose();
                _manualPositionTimer = null;
                if (!_isMoving)
                {
                    _currentState.Driving = false;
                    ZeroStoppedVelocities();
                    _lastManualPoseAt = DateTime.MinValue;
                    StopVisualizationTimer();
                }
                break;
        }
    }

    private static bool IsLocalizationError(string type) =>
        type.Equals("localization", StringComparison.OrdinalIgnoreCase) || type.Equals("LOCALIZATION_LOST", StringComparison.OrdinalIgnoreCase);

    private void RestorePosition()
    {
        if (_currentState.AgvPosition == null) return;
        _currentState.AgvPosition.PositionInitialized = true;
        _currentState.AgvPosition.LocalizationScore = 1.0;
    }

    private void StartVisualizationTimer()
    {
        if (_visualizationTimer != null) return;
        _visualizationTickQueued = 0;
        _visualizationTimer = new Timer(
            _ => EnqueueTickOnce(ref _visualizationTickQueued, VisualizationTickCmd.Instance),
            null,
            TimeSpan.FromMilliseconds(_movementConfig.VisualizationPublishInterval),
            TimeSpan.FromMilliseconds(_movementConfig.VisualizationPublishInterval));
    }

    private void StopVisualizationTimer()
    {
        _visualizationTimer?.Dispose();
        _visualizationTimer = null;
    }
}
