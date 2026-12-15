using System.Collections.Concurrent;
using Crm.AI.Observability;

namespace Crm.AI.Memory;

public sealed record MemoryItem(string Kind, string Text);   // "short-term" or "long-term"

/// <summary>
/// MEMORY is CONTEXTUAL only: it personalizes and never overrides records.
/// Short-term = the last turns of the conversation. Long-term = preferences the user stated.
/// Both are per user; in-process here, a database in production.
/// </summary>
public sealed class MemoryStore
{
    private readonly ConcurrentDictionary<string, ConcurrentQueue<string>> _turns = new();
    private readonly ConcurrentDictionary<string, ConcurrentQueue<string>> _preferences = new();

    public MemoryStore() => Reset();

    public void RememberTurn(string userId, string text) => Add(_turns, userId, text, 5);
    public void RememberPreference(string userId, string text) => Add(_preferences, userId, text, 5);

    public IReadOnlyList<MemoryItem> Recall(string userId)
    {
        using var span = AiTelemetry.Start("Memory", "recall memory");
        var items = Get(_preferences, userId).Select(t => new MemoryItem("long-term", t))
            .Concat(Get(_turns, userId).Select(t => new MemoryItem("short-term", t))).ToList();
        span?.SetTag("crm.memory.items", items.Count);
        return items;
    }

    public void Reset()
    {
        _turns.Clear();
        _preferences.Clear();
        RememberPreference("sara", "Focus on enterprise renewals");
    }

    private static void Add(ConcurrentDictionary<string, ConcurrentQueue<string>> map, string user, string text, int keep)
    {
        var q = map.GetOrAdd(user, _ => new());
        q.Enqueue(text.Length > 200 ? text[..200] : text);
        while (q.Count > keep) q.TryDequeue(out _);
    }

    private static IEnumerable<string> Get(ConcurrentDictionary<string, ConcurrentQueue<string>> map, string user) =>
        map.TryGetValue(user, out var q) ? q : [];
}
