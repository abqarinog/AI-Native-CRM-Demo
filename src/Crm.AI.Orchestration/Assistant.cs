using Crm.AI.ControlPlane;
using Crm.AI.Gateway;
using Crm.AI.Knowledge;
using Crm.AI.Memory;
using Crm.AI.Observability;
using Crm.Application;
using Crm.Domain;

namespace Crm.AI.Orchestration;

/// <summary>
/// ROUTING: a small model reads the request and picks the route; code does the work behind it
/// (totals are computed by code, risk and reviews run their own pipelines, policy questions use RAG).
/// Simple keyword rules remain only as the fallback when the model is unavailable.
/// </summary>
public sealed class Assistant(CrmQueries queries, RiskAnalyzer analyzer, AccountAssessor assessor, KnowledgeRetriever knowledge,
    StructuredModel models, MemoryStore memory)
{
    private sealed record RouteDecision(string Route);
    private sealed record PolicyAnswer(string Answer, List<SourceRef> Citations);

    public async Task<AssistantReply> AskAsync(User user, string text, CancellationToken ct = default)
    {
        using var span = AiTelemetry.Start("Orchestration", "route request");
        var traceId = span?.TraceId.ToString();
        string route;
        try
        {
            route = (await models.AskAsync<RouteDecision>("router.classify", "small", PromptCatalog.Router, Schemas.Route,
                new { text }, r => r.Route is "pipeline" or "risk" or "assessment" or "knowledge" or "help", ct)).Route;
            span?.SetTag("crm.route.decided_by", "small model");
        }
        catch (ModelUnavailableException)
        {
            route = FallbackRoute(text);      // graceful degradation: keyword rules
            span?.SetTag("crm.route.decided_by", "rules (model unavailable)");
        }
        span?.SetTag("crm.route", route);
        memory.RememberTurn(user.Id, text);

        var t = text.ToLowerInvariant();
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
                return new(route, assessment.Summary, assessment.Workers
                    .Concat(assessment.NextSteps?.Select(s => new WorkerReport("Next step", "ok", s)) ?? []), traceId);
            case "knowledge":
                return await AnswerFromPoliciesAsync(user, text, traceId, ct);
            default:
                return new("help", "I can answer questions about company policy, show your pipeline total, find deals at risk, or prepare a meeting for an account. I cannot change data from here.", null, traceId);
        }
    }

    /// <summary>RAG: retrieve policies, let the model answer from them only, and check every citation is a real supplied policy.</summary>
    private async Task<AssistantReply> AnswerFromPoliciesAsync(User user, string question, string? traceId, CancellationToken ct)
    {
        var found = await knowledge.SearchAsync(question, ct);
        if (found.Documents.Count == 0)
            return new("knowledge", "I found no policy that covers that, so I will not guess.", null, traceId);
        try
        {
            var a = await models.AskAsync<PolicyAnswer>("assistant.answer", "small", PromptCatalog.Answer, Schemas.Answer, new
            {
                question,
                policies = found.Documents.Select(p => new { p.Id, p.Code, p.Version, p.Title, p.Text }),
                memory = memory.Recall(user.Id).Select(m => m.Text)
            }, r => !string.IsNullOrWhiteSpace(r.Answer) && r.Citations is not null
                    && r.Citations.All(x => found.Documents.Any(p => p.Id == x.PolicyId && p.Version == x.Version)), ct);
            return new("knowledge", a.Answer, a.Citations.Select(x => new { x.PolicyId, x.Version, title = found.Documents.First(p => p.Id == x.PolicyId).Title }), traceId);
        }
        catch (ModelUnavailableException)
        {
            var top = found.Documents[0];
            return new("knowledge", $"AI unavailable. Closest policy, {top.Id}: {top.Text}", null, traceId);
        }
    }

    private static string FallbackRoute(string text)
    {
        var t = text.ToLowerInvariant();
        return t.Contains("pipeline") || t.Contains("total") ? "pipeline"
            : t.Contains("risk") ? "risk"
            : t.Contains("prepare") || t.Contains("meeting") || t.Contains("assess") ? "assessment"
            : t.Contains("policy") || t.Contains("discount") || t.Contains("support") ? "knowledge"
            : "help";
    }
}
