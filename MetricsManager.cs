using System.Collections.Concurrent;
using System.Text.Json.Serialization;

public class MetricsService
{
    private long _successCount;
    private long _errorCount;
    private long _duplicateCount;
    private long _compensationCount;

    private readonly ConcurrentDictionary<string, (long totalMs, long count)> _latency =
        new();

    public void IncrementSuccess() => Interlocked.Increment(ref _successCount);
    public void IncrementError() => Interlocked.Increment(ref _errorCount);
    public void IncrementDuplicate() => Interlocked.Increment(ref _duplicateCount);
    public void IncrementCompensation() => Interlocked.Increment(ref _compensationCount);

    public void RecordLatency(string eventType, long ms)
    {
        _latency.AddOrUpdate(eventType,
            _ => (ms, 1),
            (_, existing) => (existing.totalMs + ms, existing.count + 1));
    }

    public object GetSnapshot()
    {
        var latencySnapshot = new Dictionary<string, double>();
        foreach (var kvp in _latency)
        {
            var avg = kvp.Value.count > 0 ? (double)kvp.Value.totalMs / kvp.Value.count : 0;
            latencySnapshot[kvp.Key] = avg;
        }

        return new
        {
            SuccessTransitions = _successCount,
            ErrorTransitions = _errorCount,
            DuplicateEvents = _duplicateCount,
            Compensations = _compensationCount,
            AverageLatencyMsPerEvent = latencySnapshot
        };
    }
}