using System.Text;
using System.Text.Json;
using ACS.Simulator.API.Core.Models;
using ACS.Simulator.API.Models;

namespace ACS.Simulator.API.Services;

/// <summary>
/// Lưu lịch sử finding VDA5050 ra file JSONL (data/conformance-findings.jsonl) để xem lại trên trang
/// Conformance và không mất khi restart. Kèm incident raw payload (data/conformance-incidents.jsonl)
/// gồm payload hiện tại + payload trước đó cùng topic + state AGV để điều tra finding.
/// </summary>
public sealed class ConformanceFindingStore
{
    private const int MaxInMemory = 5000;
    private const int MaxIncidentsInMemory = 1500;
    private const long MaxFileBytes = 5 * 1024 * 1024;
    private const long MaxIncidentFileBytes = 10 * 1024 * 1024;
    private readonly object _gate = new();
    private readonly List<FleetConformanceFindingDto> _items = new();
    private readonly Dictionary<string, FleetConformanceIncidentDto> _incidents = new(StringComparer.Ordinal);
    private readonly Queue<string> _incidentOrder = new();
    private readonly ILogger<ConformanceFindingStore> _logger;
    private readonly string _dataDir;
    private readonly string _filePath;
    private readonly string _incidentFilePath;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public ConformanceFindingStore(ILogger<ConformanceFindingStore> logger)
    {
        _logger = logger;
        _dataDir = Path.Combine(AppContext.BaseDirectory, "data");
        Directory.CreateDirectory(_dataDir);
        _filePath = Path.Combine(_dataDir, "conformance-findings.jsonl");
        _incidentFilePath = Path.Combine(_dataDir, "conformance-incidents.jsonl");
        Load();
    }

    public void Add(string agvId, string serialNumber, ConformanceFinding finding, ConformanceIncidentContext? incident = null)
    {
        var entry = new FleetConformanceFindingDto(
            agvId,
            serialNumber,
            finding.RuleId,
            finding.Severity,
            finding.Message,
            finding.OrderId,
            finding.OrderUpdateId,
            finding.Expected,
            finding.Actual,
            finding.ObservedAtUtc,
            incident?.IncidentId);

        lock (_gate)
        {
            _items.Add(entry);
            if (_items.Count > MaxInMemory)
                _items.RemoveRange(0, _items.Count - MaxInMemory);

            try
            {
                if (File.Exists(_filePath) && new FileInfo(_filePath).Length > MaxFileBytes)
                {
                    var rotated = _filePath + ".1";
                    File.Move(_filePath, rotated, overwrite: true);
                }

                File.AppendAllText(_filePath, JsonSerializer.Serialize(entry, JsonOptions) + "\n", Encoding.UTF8);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[Conformance] Không ghi được finding vào {Path}", _filePath);
            }

            if (incident is not null)
                StoreIncidentLocked(agvId, serialNumber, incident);
        }
    }

    private void StoreIncidentLocked(string agvId, string serialNumber, ConformanceIncidentContext incident)
    {
        var dto = new FleetConformanceIncidentDto(
            incident.IncidentId,
            agvId,
            serialNumber,
            incident.CapturedAtUtc,
            incident.Current,
            incident.PreviousSameTopic,
            incident.OperatingMode,
            incident.OrderId,
            incident.OrderUpdateId,
            incident.LastNodeId,
            incident.LastNodeSequenceId);
        _incidents[dto.IncidentId] = dto;
        _incidentOrder.Enqueue(dto.IncidentId);
        while (_incidentOrder.Count > MaxIncidentsInMemory)
        {
            var oldest = _incidentOrder.Dequeue();
            _incidents.Remove(oldest);
        }

        try
        {
            if (File.Exists(_incidentFilePath) && new FileInfo(_incidentFilePath).Length > MaxIncidentFileBytes)
            {
                var rotated = _incidentFilePath + ".1";
                File.Move(_incidentFilePath, rotated, overwrite: true);
            }

            File.AppendAllText(_incidentFilePath, JsonSerializer.Serialize(dto, JsonOptions) + "\n", Encoding.UTF8);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[Conformance] Không ghi được incident vào {Path}", _incidentFilePath);
        }
    }

    public FleetConformanceIncidentDto? QueryIncident(string incidentId)
    {
        lock (_gate)
        {
            return _incidents.TryGetValue(incidentId, out var incident) ? incident : null;
        }
    }

    public List<FleetConformanceFindingDto> Query(
        string? agvId = null,
        string? ruleId = null,
        string? severity = null,
        DateTime? sinceUtc = null,
        int limit = 1000)
    {
        limit = Math.Clamp(limit, 1, MaxInMemory);
        lock (_gate)
        {
            IEnumerable<FleetConformanceFindingDto> query = _items;
            if (!string.IsNullOrWhiteSpace(agvId))
                query = query.Where(f => string.Equals(f.AgvId, agvId.Trim(), StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(ruleId))
                query = query.Where(f => string.Equals(f.RuleId, ruleId.Trim(), StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(severity))
                query = query.Where(f => string.Equals(f.Severity, severity.Trim(), StringComparison.OrdinalIgnoreCase));
            if (sinceUtc.HasValue)
                query = query.Where(f => f.ObservedAtUtc >= sinceUtc.Value);

            return query
                .OrderByDescending(f => f.ObservedAtUtc)
                .Take(limit)
                .ToList();
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _items.Clear();
            _incidents.Clear();
            _incidentOrder.Clear();
            try
            {
                foreach (var path in new[] { _filePath, _filePath + ".1", _incidentFilePath, _incidentFilePath + ".1" })
                {
                    if (File.Exists(path)) File.Delete(path);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[Conformance] Không xóa được file finding/incident");
            }
        }
    }

    private void Load()
    {
        try
        {
            if (File.Exists(_filePath))
            {
                foreach (var line in File.ReadAllLines(_filePath))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    try
                    {
                        var item = JsonSerializer.Deserialize<FleetConformanceFindingDto>(line, JsonOptions);
                        if (item is not null) _items.Add(item);
                    }
                    catch (JsonException)
                    {
                        // dòng lỗi do ghi dở khi crash — bỏ qua
                    }
                }

                if (_items.Count > MaxInMemory)
                    _items.RemoveRange(0, _items.Count - MaxInMemory);
                _logger.LogInformation("[Conformance] Đã nạp {Count} finding lịch sử từ {Path}", _items.Count, _filePath);
            }

            if (File.Exists(_incidentFilePath))
            {
                foreach (var line in File.ReadAllLines(_incidentFilePath))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    try
                    {
                        var incident = JsonSerializer.Deserialize<FleetConformanceIncidentDto>(line, JsonOptions);
                        if (incident is null) continue;
                        _incidents[incident.IncidentId] = incident;
                        _incidentOrder.Enqueue(incident.IncidentId);
                    }
                    catch (JsonException)
                    {
                        // bỏ qua dòng lỗi
                    }
                }

                while (_incidentOrder.Count > MaxIncidentsInMemory)
                {
                    var oldest = _incidentOrder.Dequeue();
                    _incidents.Remove(oldest);
                }

                _logger.LogInformation("[Conformance] Đã nạp {Count} incident lịch sử từ {Path}", _incidents.Count, _incidentFilePath);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[Conformance] Không nạp được lịch sử finding/incident");
        }
    }
}
