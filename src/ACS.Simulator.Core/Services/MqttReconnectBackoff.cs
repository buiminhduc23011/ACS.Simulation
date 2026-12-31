namespace ACS.Simulator.API.Core.Services;

/// <summary>Tính backoff exponential cho MQTT reconnect (1s → 2s → … → 30s).</summary>
internal static class MqttReconnectBackoff
{
    public static readonly TimeSpan Initial = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan Max = TimeSpan.FromSeconds(30);

    public static TimeSpan Next(TimeSpan previous)
    {
        if (previous <= TimeSpan.Zero) return Initial;
        return TimeSpan.FromSeconds(Math.Min(Max.TotalSeconds, previous.TotalSeconds * 2));
    }
}
