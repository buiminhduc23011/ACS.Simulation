namespace ACS.Simulator.API.Services.Pump;

/// <summary>Giới hạn request/giây và đếm metric request/lỗi theo phút cho PumpService.</summary>
public sealed class PumpThrottle
{
    private readonly TimeProvider _timeProvider;
    private readonly object _gate = new();
    private readonly Queue<DateTime> _secondWindow = new();
    private readonly Queue<DateTime> _requestTimes = new();
    private readonly Queue<DateTime> _errorTimes = new();

    public PumpThrottle(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task WaitForRateSlotAsync(int maxRequestsPerSecond, CancellationToken cancellationToken)
    {
        var maxRps = Math.Max(1, maxRequestsPerSecond);
        while (true)
        {
            TimeSpan wait;
            lock (_gate)
            {
                var now = _timeProvider.GetUtcNow().UtcDateTime;
                while (_secondWindow.Count > 0 && (now - _secondWindow.Peek()).TotalSeconds >= 1)
                    _secondWindow.Dequeue();
                if (_secondWindow.Count < maxRps)
                {
                    _secondWindow.Enqueue(now);
                    return;
                }
                wait = _secondWindow.Peek().AddSeconds(1) - now;
                if (wait < TimeSpan.Zero) wait = TimeSpan.Zero;
            }
            await Task.Delay(wait, _timeProvider, cancellationToken);
        }
    }

    public void RecordRequest()
    {
        lock (_gate)
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            _requestTimes.Enqueue(now);
            PruneMinuteLocked(now);
        }
    }

    public void RecordError()
    {
        lock (_gate)
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            _errorTimes.Enqueue(now);
            PruneMinuteLocked(now);
        }
    }

    public (int RequestsLastMinute, int ErrorsLastMinute) GetMinuteCounts()
    {
        lock (_gate)
        {
            PruneMinuteLocked(_timeProvider.GetUtcNow().UtcDateTime);
            return (_requestTimes.Count, _errorTimes.Count);
        }
    }

    public int GetRequestsLastMinute()
    {
        lock (_gate)
        {
            PruneMinuteLocked(_timeProvider.GetUtcNow().UtcDateTime);
            return _requestTimes.Count;
        }
    }

    private void PruneMinuteLocked(DateTime now)
    {
        while (_requestTimes.Count > 0 && (now - _requestTimes.Peek()).TotalMinutes >= 1)
            _requestTimes.Dequeue();
        while (_errorTimes.Count > 0 && (now - _errorTimes.Peek()).TotalMinutes >= 1)
            _errorTimes.Dequeue();
    }
}
