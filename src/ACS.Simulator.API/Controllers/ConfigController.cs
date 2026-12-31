using ACS.Simulator.API.Models;
using ACS.Simulator.API.Services;
using Microsoft.AspNetCore.Mvc;

namespace ACS.Simulator.API.Controllers;

[ApiController]
[Route("api/simulator/config")]
public class ConfigController : ControllerBase
{
    private readonly SimulatorConfig _config;
    private readonly SimulatorRuntimeConfigStore _runtimeConfigStore;
    private readonly SimulatorMapGraphLoaderService _mapLoader;

    public ConfigController(SimulatorConfig config, SimulatorRuntimeConfigStore runtimeConfigStore, SimulatorMapGraphLoaderService mapLoader)
    {
        _config = config;
        _runtimeConfigStore = runtimeConfigStore;
        _mapLoader = mapLoader;
    }

    [HttpGet]
    public IActionResult Get()
    {
        return Ok(new SimulatorConfigDto(
            new MqttConfigDto(_config.MqttHost, _config.MqttPort),
            new AcsApiConfigDto(_config.AcsApiBaseUrl),
            _config.CollisionBlockingEnabled
        ));
    }

    [HttpPut("collision-blocking")]
    public async Task<IActionResult> SetCollisionBlocking([FromBody] CollisionBlockingConfigRequest req, CancellationToken cancellationToken)
    {
        _config.CollisionBlockingEnabled = req.Enabled;
        await _runtimeConfigStore.SaveAsync(_config, cancellationToken);
        return Ok(new { message = req.Enabled ? "Collision blocking enabled" : "Collision blocking disabled - AGVs pass through each other" });
    }

    [HttpPut("mqtt")]
    public async Task<IActionResult> SetMqtt([FromBody] MqttConfigRequest req, CancellationToken cancellationToken)
    {
        var host = req.Host?.Trim();
        if (string.IsNullOrWhiteSpace(host))
            return BadRequest(new { message = "MQTT host is required." });
        if (req.Port is < 1 or > 65535)
            return BadRequest(new { message = "MQTT port must be between 1 and 65535." });

        _config.MqttHost = host;
        _config.MqttPort = req.Port;
        await _runtimeConfigStore.SaveAsync(_config, cancellationToken);
        return Ok(new { message = "MQTT config updated (effective on next AGV create)" });
    }

    [HttpPut("acs-api")]
    public async Task<IActionResult> SetAcsApi([FromBody] AcsApiConfigRequest req, CancellationToken cancellationToken)
    {
        var baseUrl = req.BaseUrl?.Trim().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(baseUrl))
            return BadRequest(new { message = "ACS API base URL is required." });

        _config.AcsApiBaseUrl = baseUrl;
        await _runtimeConfigStore.SaveAsync(_config, cancellationToken);
        // Reload map nền theo URL mới; không chặn response nếu ACS chưa reachable.
        _ = Task.Run(() => _mapLoader.ReloadAsync(CancellationToken.None));
        return Ok(new { message = "ACS API URL updated" });
    }
}
