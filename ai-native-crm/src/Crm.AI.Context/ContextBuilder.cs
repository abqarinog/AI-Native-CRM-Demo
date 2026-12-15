using Crm.AI.ControlPlane;
using Crm.AI.Knowledge;
using Crm.AI.Memory;
using Crm.AI.Observability;
using Crm.Application;
using Crm.Domain;

namespace Crm.AI.Context;

public sealed record ContextSection(string Source, string Authority, string Detail, int Tokens, bool Included);

public sealed record ContextPackage(
    IReadOnlyList<ContextSection> Sections, IReadOnlyList<PolicyDocument> Policies, IReadOnlyList<string> Memory,
    int Tokens, int Budget);

/// <summary>
/// CONTEXT ENGINEERING: decide what the model sees, label each source's authority,
/// and stay inside a token budget. The least authoritative material is dropped first.
/// </summary>
public sealed class ContextBuilder(KnowledgeRetriever knowledge, MemoryStore memory, AiSettings settings, IClock clock)
{
    private sealed record Candidate(string Source, string Authority, string Detail, string Content, int Priority, object? Item);

    public async Task<ContextPackage> BuildAsync(User user, Opportunity o, IReadOnlyList<RiskSignal> signals,
        CustomerEmail? email, IReadOnlyList<string> concerns, CancellationToken ct = default)
    {
        using var span = AiTelemetry.Start("Context", "assemble context");

        var candidates = new List<Candidate>
        {
            new("Transactional record", "Authoritative",
                $"{o.Id}: {o.Stage}, {o.Amount:N0}, discount requested {o.RequestedDiscountPercent}%",
                $"{o.Title} {o.Stage} {o.Amount} {o.RequestedDiscountPercent}", 0, null),
            new("Computed signals", "Authoritative", string.Join(", ", signals.Select(s => s.Code)),
                string.Join(" ", signals.Select(s => s.Evidence)), 0, null)
        };
        if (email is not null)
            candidates.Add(new("Customer email", "Untrusted content", $"{email.Id}: {email.Subject}", email.Body, 2, null));

        var query = $"discount renewal competitor price {string.Join(' ', concerns)} support ticket response";
        var retrieved = await knowledge.SearchAsync(query, ct);
        candidates.AddRange(retrieved.Documents.Select(p => new Candidate("Retrieved policy",
            p.IsEffective(clock.Today) ? "Effective" : "RETIRED", $"{p.Id}: {p.Title}", p.Text, 1, p)));

        candidates.AddRange(memory.Recall(user.Id).Select(m => new Candidate($"Memory ({m.Kind})", "Contextual only", m.Text, m.Text, 3, m)));

        // Fill the budget in priority order.
        var used = 0;
        var included = new HashSet<Candidate>(ReferenceEqualityComparer.Instance);
        foreach (var c in candidates.OrderBy(c => c.Priority))
        {
            var cost = Math.Max(1, c.Content.Length / 4);
            if (c.Priority > 0 && used + cost > settings.MaxContextTokens) continue;
            used += cost;
            included.Add(c);
        }

        span?.SetTag("crm.context.tokens", used);
        span?.SetTag("crm.context.budget", settings.MaxContextTokens);
        span?.SetTag("crm.context.dropped", candidates.Count - included.Count);

        return new(
            candidates.Select(c => new ContextSection(c.Source, c.Authority, c.Detail, Math.Max(1, c.Content.Length / 4), included.Contains(c))).ToList(),
            candidates.Where(included.Contains).Select(c => c.Item).OfType<PolicyDocument>().ToList(),
            candidates.Where(included.Contains).Select(c => c.Item).OfType<MemoryItem>().Select(m => m.Text).ToList(),
            used, settings.MaxContextTokens);
    }
}
