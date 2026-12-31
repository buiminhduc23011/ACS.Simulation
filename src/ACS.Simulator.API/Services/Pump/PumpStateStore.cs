using System.Text.Json;

namespace ACS.Simulator.API.Services.Pump;

/// <summary>Schema khớp acs-pump.json cũ để migrate drop-in (field mới optional).</summary>
public sealed class PumpPersistedState
{
    public string? BaseUrl { get; set; }
    public string ApiKey { get; set; } = "";
    public int IntervalSeconds { get; set; } = 15;
    public int? JitterPercent { get; set; }
    public int? MaxConcurrentRequests { get; set; }
    public int? MaxRequestsPerSecond { get; set; }
    public int? WarnRequestsPerMinute { get; set; }
    public int TargetRunning { get; set; } = 5;
    public bool Enabled { get; set; }
    public List<int> WorkflowIds { get; set; } = [];
    public int LastPickedId { get; set; }
    public Dictionary<int, WorkflowRuntime> Runtimes { get; set; } = new();
    public Dictionary<int, int> RetiredSeq { get; set; } = new();
}

/// <summary>Đọc/ghi pump-state.json atomic (tmp + move) để không làm hỏng file cũ.</summary>
public sealed class PumpStateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _stateFile;

    public PumpStateStore(string? stateFile = null)
    {
        _stateFile = stateFile ?? Path.Combine(AppContext.BaseDirectory, "data", "pump-state.json");
        Directory.CreateDirectory(Path.GetDirectoryName(_stateFile)!);
    }

    public PumpPersistedState? Load()
    {
        try
        {
            if (!File.Exists(_stateFile)) return null;
            return JsonSerializer.Deserialize<PumpPersistedState>(File.ReadAllText(_stateFile));
        }
        catch
        {
            return null;
        }
    }

    public void Save(PumpPersistedState state)
    {
        try
        {
            var json = JsonSerializer.Serialize(state, JsonOptions);
            var tempFile = _stateFile + ".tmp";
            File.WriteAllText(tempFile, json);
            File.Move(tempFile, _stateFile, overwrite: true);
        }
        catch
        {
            // Lỗi ghi file không được chặn pump.
        }
    }
}
