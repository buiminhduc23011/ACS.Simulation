using ACS.Simulator.API.Core.Models;
using System.Net.Http.Json;
using System.Text.Json;

namespace ACS.Simulator.API.Services;

/// <summary>Nạp bản đồ từ ACS khi khởi động để xe xác định node và kiểm tra tuyến.</summary>
public sealed class SimulatorMapGraphLoaderService : BackgroundService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly SimulatorService _simulator;
    private readonly SimulatorConfig _config;
    private readonly ILogger<SimulatorMapGraphLoaderService> _logger;

    public SimulatorMapGraphLoaderService(
        IHttpClientFactory httpClientFactory,
        SimulatorService simulator,
        SimulatorConfig config,
        ILogger<SimulatorMapGraphLoaderService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _simulator = simulator;
        _config = config;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (string.IsNullOrWhiteSpace(_config.AcsApiBaseUrl)) return;

        for (var attempt = 1; attempt <= 6 && !stoppingToken.IsCancellationRequested; attempt++)
        {
            try
            {
                if (await TryLoadAllMapsAsync(stoppingToken)) return;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                if (attempt == 6)
                {
                    _logger.LogWarning(ex, "Failed to load maps from ACS");
                    return;
                }
            }
            if (attempt < 6) await Task.Delay(TimeSpan.FromSeconds(attempt * 5), stoppingToken);
        }
    }

    private async Task<bool> TryLoadAllMapsAsync(CancellationToken stoppingToken)
    {
        var http = _httpClientFactory.CreateClient("AcsApi");
        var baseUrl = _config.AcsApiBaseUrl.TrimEnd('/');
        var mapsUrl = $"{baseUrl}/api/maps";
        var maps = await http.GetFromJsonAsync<List<SimMapSummaryDto>>(mapsUrl, JsonOptions, stoppingToken);
        if (maps is not { Count: > 0 }) return false;

        var loaded = 0;
        foreach (var map in maps)
        {
            stoppingToken.ThrowIfCancellationRequested();
            var mapId = !string.IsNullOrWhiteSpace(map.MapId) ? map.MapId : map.Id.ToString();
            try
            {
                var detailUrl = $"{mapsUrl}/{Uri.EscapeDataString(mapId)}";
                var detail = await http.GetFromJsonAsync<SimMapDetailDto>(detailUrl, JsonOptions, stoppingToken);
                if (detail is null) continue;

                var graph = SimMapGraph.Build(detail);
                if (loaded == 0) _simulator.SetMapGraph(graph);
                else _simulator.AddMapGraph(graph);
                loaded++;
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "Failed to load map {MapId}", mapId);
            }
        }

        return loaded > 0;
    }
}
