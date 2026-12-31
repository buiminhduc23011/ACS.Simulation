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

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(8);
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly SimulatorService _simulator;
    private readonly SimulatorConfig _config;
    private readonly ILogger<SimulatorMapGraphLoaderService> _logger;
    private readonly SemaphoreSlim _reloadLock = new(1, 1);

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
                var result = await ReloadAsync(stoppingToken);
                if (result.Loaded > 0) return;
                if (result.Error != null && attempt == 6)
                    _logger.LogWarning("Failed to load maps from ACS: {Error}", result.Error);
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

    /// <summary>Load/reload toàn bộ map từ ACS base URL hiện tại; dùng cho startup và nút Reload maps.</summary>
    public async Task<MapReloadResult> ReloadAsync(CancellationToken cancellationToken = default)
    {
        var baseUrl = _config.AcsApiBaseUrl?.TrimEnd('/');
        if (string.IsNullOrWhiteSpace(baseUrl))
            return new MapReloadResult(0, "ACS API base URL is empty");

        await _reloadLock.WaitAsync(cancellationToken);
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(RequestTimeout);
            try
            {
                var http = _httpClientFactory.CreateClient("AcsApi");
                var mapsUrl = $"{baseUrl}/api/maps";
                var maps = await http.GetFromJsonAsync<List<SimMapSummaryDto>>(mapsUrl, JsonOptions, timeoutCts.Token);
                if (maps is not { Count: > 0 })
                    return new MapReloadResult(0, $"ACS returned no maps at {baseUrl}/api/maps");

                var graphs = new List<SimMapGraph>();
                foreach (var map in maps)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var mapId = !string.IsNullOrWhiteSpace(map.MapId) ? map.MapId : map.Id.ToString();
                    try
                    {
                        var detailUrl = $"{mapsUrl}/{Uri.EscapeDataString(mapId)}";
                        var detail = await http.GetFromJsonAsync<SimMapDetailDto>(detailUrl, JsonOptions, timeoutCts.Token);
                        if (detail is null) continue;
                        graphs.Add(SimMapGraph.Build(detail));
                    }
                    catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                    {
                        _logger.LogWarning("Failed to load map {MapId}: {Error}", mapId, ex.Message);
                    }
                }

                if (graphs.Count == 0)
                    return new MapReloadResult(0, $"ACS returned no map details at {baseUrl}/api/maps");

                _simulator.ReplaceMapGraphs(graphs);
                _logger.LogInformation("Loaded {Count} map graph(s) from ACS at {BaseUrl}", graphs.Count, baseUrl);
                return new MapReloadResult(graphs.Count, null);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return new MapReloadResult(0, $"ACS request timeout at {baseUrl}");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return new MapReloadResult(0, $"Cannot load maps from {baseUrl}: {ex.Message}");
            }
        }
        finally
        {
            _reloadLock.Release();
        }
    }
}

public sealed record MapReloadResult(int Loaded, string? Error);
