using System.Collections.Concurrent;
using System.Diagnostics;

namespace Crm.AI.Observability;

/// <summary>OBSERVABILITY: every layer opens its spans here and says which layer it is.</summary>
public static class AiTelemetry
{
    public const string SourceName = "Crm.AI";
    private static readonly ActivitySource Source = new(SourceName);

    public static Activity? Start(string layer, string name, string? operation = null, ActivityKind kind = ActivityKind.Internal)
    {
        var span = Source.StartActivity(name, kind);
        span?.SetTag("crm.layer", layer);
        if (operation is not null) span?.SetTag("gen_ai.operation.name", operation);
        return span;
    }
}

public sealed record SpanView(string Id, string ParentId, string Name, double StartMs, double DurationMs, Dictionary<string, string> Tags);

/// <summary>Keeps recent AI spans in memory for the execution inspector. Production exports them over OTLP.</summary>
public sealed class TraceCollector : IDisposable
{
    private readonly ConcurrentDictionary<string, ConcurrentQueue<Activity>> _traces = new();
    private readonly ConcurrentQueue<string> _order = new();
    private readonly ActivityListener _listener;

    public TraceCollector()
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == AiTelemetry.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = a =>
            {
                var id = a.TraceId.ToString();
                _traces.GetOrAdd(id, key => { _order.Enqueue(key); return new(); }).Enqueue(a);
                while (_order.Count > 100 && _order.TryDequeue(out var old)) _traces.TryRemove(old, out _);
            }
        };
        ActivitySource.AddActivityListener(_listener);
    }

    public IReadOnlyList<SpanView> Get(string traceId)
    {
        if (!_traces.TryGetValue(traceId, out var spans)) return [];
        var ordered = spans.OrderBy(a => a.StartTimeUtc).ToList();
        var origin = ordered[0].StartTimeUtc;
        return ordered.Select(a => new SpanView(a.SpanId.ToString(), a.ParentSpanId.ToString(), a.DisplayName,
            (a.StartTimeUtc - origin).TotalMilliseconds, a.Duration.TotalMilliseconds,
            a.TagObjects.ToDictionary(t => t.Key, t => t.Value?.ToString() ?? ""))).ToList();
    }

    public void Dispose() => _listener.Dispose();
}
