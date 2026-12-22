using System.Text.Json.Serialization;

namespace ACS.Simulator.API.Core.Models;

// Khi hủy, xóa action trên edge, báo FAILED hoặc giữ trạng thái cuối xe đã gửi.
public enum EdgeActionOnCancel { Clear, Fail, Keep }

/// <summary>Mô phỏng cách xe dừng và báo trạng thái khi ACS hủy order.</summary>
public sealed class CancelOrderOptions
{
    public bool StopAtNextNode { get; set; }
    public bool KeepOrderId { get; set; }
    public EdgeActionOnCancel EdgeActions { get; set; } = EdgeActionOnCancel.Clear;
}

public class AgvConfiguration
{
    internal CancelOrderOptions CancelOrder { get; init; } = new();
    public int AgvId { get; set; }
    public string Manufacturer { get; set; } = "stivn";
    public string SerialNumber { get; set; } = string.Empty;
    public string Component { get; set; } = "agv";
    public string IpAddress { get; set; } = "192.168.1.100";
    public string MacAddress { get; set; } = "00:00:00:00:00:00";
    public PositionInfo InitialPosition { get; set; } = new();
    public int VehicleShapeId { get; set; } = 1;
    public int NavigationTechnologyId { get; set; } = 1;
    /// <summary>Xe bám line từ (NavigationTechnologyType.Magnetic trong ACS): báo lastNodeId bằng RFID tag.</summary>
    public bool IsLineGuided => NavigationTechnologyId == MagneticNavTechId;
    public const int MagneticNavTechId = 3;
    public List<AgvMapMapping> MapMappings { get; set; } = new();
}

public class PositionInfo
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Theta { get; set; }
    public string MapId { get; set; } = "";
}

public class AgvMapMapping
{
    public string SourceMapId { get; set; } = string.Empty;
    public string TargetMapId { get; set; } = string.Empty;
}

public class MqttBrokerConfig
{
    public string Address { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 1883;
}

public class MovementConfig
{
    /// <summary>Trần tốc độ xe (m/s). Edge cho phép cao hơn vẫn bị kẹp ở mức này.</summary>
    public double MaxSpeed { get; set; } = 1.5; // m/s
    /// <summary>Gia tốc tăng tốc (m/s^2).</summary>
    public double Acceleration { get; set; } = 0.8;
    /// <summary>Gia tốc giảm tốc / phanh (m/s^2).</summary>
    public double Deceleration { get; set; } = 0.8;
    public int MovementUpdateInterval { get; set; } = 100; // ms - cập nhật vị trí
    public int VisualizationPublishInterval { get; set; } = 200; // ms - publish visualization khi di chuyển
    public double Tolerance { get; set; } = 0.1; // m
    /// <summary>Alias cũ của MaxSpeed — giữ để code hiện tại (SetSpeed) không vỡ.</summary>
    [JsonIgnore]
    public double Speed { get => MaxSpeed; set => MaxSpeed = value; }
}

public class StatePublishConfig
{
    // Xe vẫn gửi state định kỳ khi đứng yên hoặc bị chặn.
    public int PeriodicInterval { get; set; } = 2000;
}

public class ActionsConfig
{
    public int LiftDurationMs { get; set; } = 2000;
    public int LowerDurationMs { get; set; } = 2000;
    public int LoadStateDelayMs { get; set; } = 250;
    // Action tùy ý (finePositioning, vendor action...): mô phỏng thời gian chạy rồi FINISHED, không đụng movement.
    public int GenericActionDurationMs { get; set; } = 3500;
}

public class BatteryConfig
{
    /// <summary>Phần trăm pin tiêu hao mỗi mét di chuyển (legacy, giữ để tương thích JSON cũ).</summary>
    public double DrainRatePerMeter { get; set; } = 0.05;

    /// <summary>Phần trăm pin tiêu hao mỗi phút chạy, tính từ thời gian hoạt động liên tục.</summary>
    public double DrainRateDrivingPerMinute { get; set; } = 100.0 / (8.0 * 60.0);

    /// <summary>Thời gian chạy từ đầy đến hết pin, tính theo giờ.</summary>
    public double ContinuousOperatingHours
    {
        get => DrainRateDrivingPerMinute <= 0 ? 0 : 100.0 / (DrainRateDrivingPerMinute * 60.0);
        set
        {
            if (double.IsFinite(value) && value > 0) DrainRateDrivingPerMinute = 100.0 / (value * 60.0);
        }
    }

    /// <summary>Phần trăm pin tiêu hao mỗi phút khi idle (default: 0.01%/min)</summary>
    public double DrainRateIdlePerMinute { get; set; } = 0.01;

    /// <summary>Mức sàn khi tự xả. Người vận hành vẫn có thể đặt mức pin thấp hơn.</summary>
    public double AutoDrainFloor { get; set; } = 18.0;

    /// <summary>Phần trăm pin nạp mỗi phút, giữ tương thích với cấu hình cũ.</summary>
    public double ChargeRatePerMinute { get; set; } = 2.0;

    /// <summary>Thời gian sạc từ cạn đến đầy pin, tính theo giờ.</summary>
    public double FullChargeHours
    {
        get => ChargeRatePerMinute <= 0 ? 0 : 100.0 / (ChargeRatePerMinute * 60.0);
        set
        {
            if (double.IsFinite(value) && value > 0) ChargeRatePerMinute = 100.0 / (value * 60.0);
        }
    }

    /// <summary>Mức pin ban đầu (default: 100%)</summary>
    public double InitialLevel { get; set; } = 100.0;

    /// <summary>Ngưỡng pin thấp - tự động thêm warning error (default: 15%)</summary>
    public double CriticalLevel { get; set; } = 15.0;

    /// <summary>Bật/tắt mô phỏng pin (default: true)</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Cho phép tự nạp khi xe đứng yên dù chưa nhận lệnh sạc.</summary>
    public bool IdleTrickleChargeEnabled { get; set; } = false;

    /// <summary>Tốc độ nạp của <see cref="IdleTrickleChargeEnabled"/> (%/phút, default: 1.2).</summary>
    public double IdleTrickleChargeRatePerMinute { get; set; } = 1.2;
}

public class AgvSimulatorSettings
{
    public MqttBrokerConfig MqttBroker { get; set; } = new();
    public AgvConfiguration Agv { get; set; } = new();
    public MovementConfig Movement { get; set; } = new();
    public StatePublishConfig StatePublish { get; set; } = new();
    public ActionsConfig Actions { get; set; } = new();
    public BatteryConfig Battery { get; set; } = new();
}
