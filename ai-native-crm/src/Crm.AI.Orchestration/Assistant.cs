using Crm.AI.Observability;
using Crm.AI.Gateway;
using Crm.AI.ControlPlane;
using Crm.AI.Knowledge;
using Crm.AI.Memory;
using Crm.Application;
using Crm.Domain;

namespace Crm.AI.Orchestration;

/// <summary>ROUTING: rules first, a small model only when rules cannot decide.</summary>
public sealed class Assistant(CrmQueries queries, RiskAnalyzer analyzer, AccountAssessor assessor, StructuredModel models, MemoryStore memory)
{
    private sealed record RouteDecision(string Route);

    public async Task<AssistantReply> AskAsync(User user, string text, CancellationToken ct = default)
    {
        using var span = AiTelemetry.Start("Orchestration", "route request");
        var traceId = span?.TraceId.ToString();
        var t = text.ToLowerInvariant();
        var route = t.Contains("pipeline") || t.Contains("total") ? "pipeline"
            : t.Contains("risk") ? "risk"
            : t.Contains("prepare") || t.Contains("meeting") || t.Contains("assess") ? "assessment"
            : null;
        span?.SetTag("crm.route.decided_by", route is null ? "small model" : "rules");
        if (route is null)
        {
            try
            {
                route = (await models.AskAsync<RouteDecision>("router.classify", "small", PromptCatalog.Router, Schemas.Route,
                    new { text }, r => r.Route is "pipeline" or "risk" or "assessment" or "help", ct)).Route;
            }
            catch (ModelUnavailableException) { route = "help"; }
        }
        span?.SetTag("crm.route", route);
        memory.RememberTurn(user.Id, text);

        var mine = (await queries.ListOpportunitiesAsync(user, ct)).Where(x => x.Opportunity.IsOpen).ToList();
        var named = mine.Where(x => t.Contains(x.Opportunity.Id.ToLowerInvariant()) || t.Contains(x.Customer.Name.ToLowerInvariant())).Take(1).ToList();
        switch (route)
        {
            case "pipeline":
                return new(route, $"Open pipeline: {await queries.PipelineTotalAsync(user, ct):N0} (computed by code, no model involved)", null, traceId);
            case "risk":
                var results = new List<object>();
                foreach (var (o, c) in named.Count > 0 ? named : mine)
                {
                    var a = (await analyzer.AnalyzeWithContextAsync(user, o.Id, ct)).Assessment;
                    if (a.Level != RiskLevel.Low || named.Count > 0)
                        results.Add(new { o.Id, customer = c.Name, level = a.Level.ToString(), a.Recommendation, a.Mode });
                }
                return new(route, results.Count == 0 ? "No deals at risk." : $"{results.Count} deal(s) need attention.", results, traceId);
            case "assessment":
                var target = named.Concat(mine).FirstOrDefault().Opportunity;
                if (target is null) return new(route, "You have no open opportunities.", null, traceId);
                var assessment = await assessor.AssessAsync(user, target.Id, ct);
                return new(route, assessment.Summary, assessment.Workers, traceId);
            default:
                return new("help", "Ask about pipeline total, deals at risk, or preparing for a meeting.", null, traceId);
        }
    }
}
