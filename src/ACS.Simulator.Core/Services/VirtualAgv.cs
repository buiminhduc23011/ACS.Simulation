using ACS.Simulator.API.Core.Models;
using Microsoft.Extensions.Logging;
using MQTTnet;
using MQTTnet.Client;
using System.Text.Json;
using System.Threading.Channels;

namespace ACS.Simulator.API.Core.Services;

/// <summary>Xe mô phỏng nhận lệnh VDA qua MQTT và xử lý tuần tự trong vòng lặp riêng.</summary>
public partial class VirtualAgv : IVirtualAgv
{
    private readonly ILogger<VirtualAgv> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly AgvConfiguration _config;
    private readonly MqttBrokerConfig _mqttConfig;
    private readonly MovementConfig _movementConfig;
    private readonly StatePublishConfig _statePublishConfig;
    private readonly ActionsConfig _actionsConfig;
    private readonly BatteryConfig _batteryConfig;
    private readonly IMqttClient _mqttClient;
    private readonly MqttConnectionManager _mqttConnection;
    private readonly StatePublisher _statePublisher;
    private readonly ActionScheduler _actionScheduler = new();
    private readonly Queue<VdaAction> _pendingHardNodeActions = new();
    private readonly HashSet<string> _processedInstantActionIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _processedInstantActionOrder = new();

    private double _batteryLevel;
    private bool _isCharging = false;
    private DateTime _lastIdleDrainTime;
    private bool _batteryWarningActive = false;

    private SimMapGraph? _mapGraph;
    private readonly Dictionary<string, SimMapGraph> _mapGraphs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _mapIdMappings = new(StringComparer.OrdinalIgnoreCase);
    private string _prevNodeId = string.Empty;
    private double _currentEdgeMaxSpeed = 0.0; // 0 dùng tốc độ cấu hình

    private Vda5050State _currentState;
    private Vda5050Visualization _currentVisualization;
    private Vda5050Order? _currentOrder;
    private int _headerIdCounter = 0;
    private int GetNextHeaderId() => Interlocked.Increment(ref _headerIdCounter);
    private Timer? _statePublishTimer;
    private Timer? _movementTimer;
    private Timer? _visualizationTimer;
    private bool _isRunning = false;
    private bool _disposed = false;
    private volatile VehicleSnapshot? _snapshot;
    // Chống dồn tick trong channel khi actor bận action.
    private int _movementTickQueued;
    private int _stateTickQueued;
    private int _visualizationTickQueued;
    private int _actionTickQueued;
    private Timer? _actionTimer;
    private DateTime _lastActionPublishAt = DateTime.MinValue;

    // Không readonly: StopAsync complete channel rồi tạo lại để Start sau đó hoạt động.
    private Channel<AgvCommand> _commandChannel;
    private CancellationTokenSource? _loopCts;
    private Task? _eventLoopTask;

    private Timer? _manualPositionTimer;
    private DateTime _lastManualPositionUpdate = DateTime.MinValue;
    private static readonly TimeSpan ManualPositionTimeout = TimeSpan.FromMilliseconds(500);
    private const double MovementHeadingAlignmentTolerance = Math.PI / 4.0;
    private const double ManualVelocityEpsilon = 1e-3;

    private double _currentX;
    private double _currentY;
    private double _currentTheta;
    private string _currentMapId;
    private double _targetX;
    private double _targetY;
    private double _targetTheta;
    private double? _arrivalTheta;
    private bool _isReversing;
    private bool _isMoving = false;
    private int _currentNodeIndex = -1;
    // Tốc độ thẳng tức thời (m/s) — tăng theo Acceleration, giảm theo Deceleration, kẹp bởi MaxSpeed.
    private double _currentSpeed = 0.0;

    private List<(double X, double Y)>? _activeTrajectoryPoints;
    private int _currentTrajectorySegmentIndex = 0;

    private Func<string, double, double, double, double, double, bool, string, string?>? _movementBlockResolver;
    private string? _currentMovementBlocker;
    private DateTime _lastManualPoseAt = DateTime.MinValue;

    private bool _hasLoad = false;
    private CancellationTokenSource? _actionCts;
    // Test hook: giữ action ở WAITING, không cho FINISHED cho tới khi tắt.
    private volatile bool _holdActions;
    // MQTT đặt cờ pause ngay cả khi vòng lặp còn bận pick/drop.
    private volatile bool _pauseLatched;

    private const double MaxOrderEchoDelaySeconds = 300.0;
    private long _orderEchoDelayBits;
    public double OrderEchoDelaySeconds => BitConverter.Int64BitsToDouble(Interlocked.Read(ref _orderEchoDelayBits));
    private const int MaxInboundMqttMessages = 50;
    private readonly object _inboundMessagesLock = new();
    private readonly LinkedList<InboundMqttMessage> _inboundMessages = new();
    private const int MaxConformanceFindings = 200;
    private readonly LinkedList<ConformanceFinding> _conformanceFindings = new();
    private readonly Dictionary<string, InboundMqttMessage> _lastInboundByTopicType = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Message, DateTime At)> _stateCheckReported = new(StringComparer.Ordinal);
    private readonly OrderConformanceTracker _conformanceTracker;

    private volatile ScreenNotification? _activeNotification;

    private string StateTopic         => $"uagv/v2/{_config.Manufacturer}/{_config.SerialNumber}/state";
    private string VisualizationTopic => $"uagv/v2/{_config.Manufacturer}/{_config.SerialNumber}/visualization";
    private string OrderTopic         => $"uagv/v2/{_config.Manufacturer}/{_config.SerialNumber}/order";
    private string ConnectionTopic    => $"uagv/v2/{_config.Manufacturer}/{_config.SerialNumber}/connection";
    private string InstantActionsTopic => $"uagv/v2/{_config.Manufacturer}/{_config.SerialNumber}/instantActions";
    private string NotificationsTopic  => $"uagv/v2/{_config.Manufacturer}/{_config.SerialNumber}/notifications";

    public string SerialNumber => _config.SerialNumber;
    public string IpAddress    => _config.IpAddress;
    public string MacAddress   => _config.MacAddress;

    /// <summary>Phát mỗi khi phát hiện vi phạm VDA5050 (message ACS gửi xuống hoặc self-check state).</summary>
    public event Action<ConformanceFinding, ConformanceIncidentContext?>? ConformanceFindingRecorded;
    public bool IsConnected    => _mqttClient?.IsConnected ?? false;
    public bool IsRunning      => _isRunning;
    public bool IsHoldingActions => _holdActions;
    // API chỉ nhận bản clone để không đọc state đang được actor sửa.
    public Vda5050State CurrentState => GetPublishedStateSnapshot();
    public ScreenNotification? ActiveNotification =>
        _activeNotification is { } n && n.ExpiresAtUtc <= _timeProvider.GetUtcNow().UtcDateTime ? null : _activeNotification;

    public VirtualAgv(
        AgvConfiguration config,
        MqttBrokerConfig mqttConfig,
        MovementConfig movementConfig,
        StatePublishConfig statePublishConfig,
        ActionsConfig actionsConfig,
        ILogger<VirtualAgv> logger,
        BatteryConfig? batteryConfig = null)
        : this(config, mqttConfig, movementConfig, statePublishConfig, actionsConfig, logger, batteryConfig, TimeProvider.System) { }

    internal VirtualAgv(
        AgvConfiguration config,
        MqttBrokerConfig mqttConfig,
        MovementConfig movementConfig,
        StatePublishConfig statePublishConfig,
        ActionsConfig actionsConfig,
        ILogger<VirtualAgv> logger,
        BatteryConfig? batteryConfig,
        TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
        _lastIdleDrainTime = _timeProvider.GetUtcNow().UtcDateTime;
        _config = config;
        _mqttConfig = mqttConfig;
        _movementConfig = movementConfig;
        _statePublishConfig = statePublishConfig;
        _actionsConfig = actionsConfig;
        _batteryConfig = batteryConfig ?? new BatteryConfig();
        _logger = logger;

        _batteryLevel = _batteryConfig.InitialLevel;

        foreach (var mapping in config.MapMappings)
        {
            if (string.IsNullOrWhiteSpace(mapping.SourceMapId) || string.IsNullOrWhiteSpace(mapping.TargetMapId)) continue;

            _mapIdMappings[mapping.SourceMapId.Trim()] = mapping.TargetMapId.Trim();
        }

        _conformanceTracker = new OrderConformanceTracker(
            config.SerialNumber, config.Manufacturer, runtimeInfoProvider: GetConformanceRuntimeInfo);

        _currentX = config.InitialPosition.X;
        _currentY = config.InitialPosition.Y;
        _currentTheta = config.InitialPosition.Theta;
        _targetTheta = _currentTheta;
        _currentMapId = ResolveInboundMapId(config.InitialPosition.MapId);

        _currentState = new Vda5050State
        {
            HeaderId = 0,
            Timestamp = _timeProvider.GetUtcNow().UtcDateTime.ToString("o"),
            Version = "2.0.0",
            Manufacturer = config.Manufacturer,
            SerialNumber = config.SerialNumber,
            AgvPosition = new AgvPosition
            {
                X = _currentX,
                Y = _currentY,
                Theta = NormalizeAngle(_currentTheta),
                MapId = _currentMapId,
                PositionInitialized = true
            },
            Velocity = new Velocity { Vx = 0, Vy = 0, Omega = 0 },
            BatteryState = new BatteryState
            {
                BatteryCharge = _batteryConfig.InitialLevel,
                BatteryVoltage = 48.0,
                Charging = false,
                Reach = CalculateReach(_batteryConfig.InitialLevel)
            },
            OperatingMode = "AUTOMATIC",
            Driving = false,
            Paused = false,
            NewBaseRequest = false,
            DistanceSinceLastNode = 0,
            LastNodeId = ResolveNearestNodeIdOnCurrentMap() ?? string.Empty,
            LastNodeSequenceId = 0,
            OrderId = "",
            OrderUpdateId = 0,
            SafetyState = new SafetyState
            {
                EStop = "NONE",
                FieldViolation = false
            },
            Loads = new List<Load>(),
            ActionStates = new List<ActionState>(),
            NodeStates = new List<NodeState>(),
            EdgeStates = new List<EdgeState>(),
            Errors = new List<VdaError>()
        };

        _currentVisualization = new Vda5050Visualization
        {
            HeaderId = 0,
            Timestamp = _timeProvider.GetUtcNow().UtcDateTime,
            Version = "2.0.0",
            Manufacturer = config.Manufacturer,
            SerialNumber = config.SerialNumber,
            AgvPosition = new AgvPosition
            {
                X = _currentX,
                Y = _currentY,
                Theta = NormalizeAngle(_currentTheta),
                MapId = _currentMapId,
                PositionInitialized = true
            },
            Velocity = new Velocity { Vx = 0, Vy = 0, Omega = 0 }
        };

        var factory = new MqttFactory();
        _mqttClient = factory.CreateMqttClient();
        _mqttConnection = new MqttConnectionManager(
            _mqttClient, config, mqttConfig, logger, _timeProvider, GetNextHeaderId, OnMessageReceived, () => _isRunning);
        _statePublisher = new StatePublisher(
            _mqttClient, StateTopic, VisualizationTopic, logger, _timeProvider, GetNextHeaderId,
            onStateValidated: ReportStateConformance);

        _commandChannel = CreateCommandChannel();
        _snapshot = CaptureSnapshot();
    }

    /// <summary>Bản chụp bất biến an toàn để đọc từ thread khác actor.</summary>
    public VehicleSnapshot GetSnapshot() => _snapshot ?? CaptureSnapshot();

    /// <summary>Clone state đã publish gần nhất (fallback clone state hiện tại nếu chưa publish).</summary>
    public Vda5050State GetPublishedStateSnapshot()
    {
        var json = _statePublisher.LastPublishedStateJson;
        if (!string.IsNullOrEmpty(json))
        {
            try { return JsonSerializer.Deserialize<Vda5050State>(json) ?? new Vda5050State(); }
            catch (JsonException) { }
        }
        try
        {
            return JsonSerializer.Deserialize<Vda5050State>(JsonSerializer.Serialize(_currentState)) ?? new Vda5050State();
        }
        catch (JsonException)
        {
            return new Vda5050State();
        }
    }

    private static Channel<AgvCommand> CreateCommandChannel() => Channel.CreateBounded<AgvCommand>(
        new BoundedChannelOptions(512)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false
        });

    private int CalculateReach(double batteryLevel)
    {
        if (!_batteryConfig.Enabled) return 10000;

        // Quãng đường ước lượng từ thời gian chạy còn lại × trần tốc độ hiện tại.
        if (_batteryConfig.DrainRateDrivingPerMinute > 0)
        {
            double speedRef = _movementConfig.MaxSpeed > 0 ? _movementConfig.MaxSpeed : 1.5;
            double remainingMinutes = batteryLevel / _batteryConfig.DrainRateDrivingPerMinute;
            return (int)(remainingMinutes * 60.0 * speedRef);
        }

        if (_batteryConfig.DrainRatePerMeter <= 0) return 10000;
            
        return (int)(batteryLevel / _batteryConfig.DrainRatePerMeter);
    }
}
