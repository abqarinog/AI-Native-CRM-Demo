using System.Text.RegularExpressions;
using Crm.AI.ControlPlane;
using Crm.AI.Gateway;
using Crm.AI.Guardrails;
using Crm.AI.Knowledge;
using Crm.AI.Observability;
using Crm.Application;
using Crm.Domain;

namespace Crm.AI.Orchestration;

/// <summary>
/// ORCHESTRATOR-WORKER, model-planned: the orchestrator model chooses which workers this account needs, the workers run in
/// parallel (some are code, two are models), and a model writes the summary, which is then checked against the evidence.
/// </summary>
public sealed class AccountAssessor(ICrmStore store, CrmQueries queries, KnowledgeRetriever retriever, RiskAnalyzer risk,
    StructuredModel models, IClock clock)
{
    private sealed record Plan(List<string> Workers, string Reason);
    private sealed record Synthesis(string Summary, List<string> NextSteps);

    private static readonly (string Name, string Description)[] Catalog =
    [
        ("activity", "Counts and dates of recent calls, meetings and follow-ups (code)"),
        ("financial", "Deal amount, stage and requested discount (code)"),
        ("policy", "Company policies that apply to this account, with their status (code + retrieval)"),
        ("email", "A model reads every customer email for concerns and intent"),
        ("risk", "A model assesses the chance the deal is lost, using computed signals and policy")
    ];

    public async Task<AccountAssessment> AssessAsync(User user, string opportunityId, CancellationToken ct = default)
    {
        using var span = AiTelemetry.Start("Orchestration", "invoke_agent account_orchestrator");
        span?.SetTag("gen_ai.operation.name", "invoke_agent");
        var (o, c) = await queries.GetOpportunityAsync(user, opportunityId, ct);

        // Data is read first (a DbContext is not thread-safe); then workers run in parallel.
        var activities = await store.ActivitiesAsync(opportunityId, ct);
        var emails = await store.EmailsAsync(opportunityId, ct);
        var policies = (await retriever.SearchAsync("discount renewal support ticket response", ct)).Documents;

        // 1. The orchestrator decides which workers are needed (validated: known names only).
        var (plan, reason, planMode) = await PlanAsync(o, activities.Count, emails.Count, ct);
        span?.SetTag("crm.plan", string.Join(",", plan));

        // 2. Workers, in parallel.
        var workers = new List<Task<WorkerReport>>();
        if (plan.Contains("activity")) workers.Add(Worker("Activity (code)", () => Task.FromResult(activities.Count == 0 ? "No activity recorded"
            : $"{activities.Count} activities, last on {activities.Max(a => a.CreatedOn):yyyy-MM-dd}")));
        if (plan.Contains("financial")) workers.Add(Worker("Financial (code)", () => Task.FromResult(
            $"{o.Amount:N0} at {o.Stage}, discount requested {o.RequestedDiscountPercent}%")));
        if (plan.Contains("policy")) workers.Add(Worker("Contract and policy", () => Task.FromResult(policies.Count == 0 ? "No policy found"
            : "Applicable: " + string.Join(", ", policies.Select(p => $"{p.Id}{(p.IsEffective(clock.Today) ? "" : " (RETIRED)")}")))));
        if (plan.Contains("email") && emails.Count > 0) workers.Add(Worker("Email (model)", async () =>
        {
            var facts = await Task.WhenAll(emails.Select(e => models.InterpretEmailAsync(e.Subject, e.Body, ct)));
            var concerns = facts.Where(f => f.Intent != "instruction").SelectMany(f => f.Concerns).Distinct().ToList();
            var suspicious = facts.Count(f => f.Intent == "instruction");
            return (concerns.Count == 0 ? "No concerns" : "Concerns: " + string.Join(", ", concerns))
                   + (suspicious > 0 ? $"; {suspicious} email(s) contain instructions" : "");
        }));
        if (plan.Contains("risk")) workers.Add(Worker("Risk (model)", async () =>
        {
            var a = await risk.AnalyzeAsync(user, opportunityId, ct);
            // A rules-only fallback is NOT a model assessment: report it as missing so the summary says "incomplete".
            if (a.Mode != "ai") throw new ModelUnavailableException($"AI unavailable; rules-only level is {a.Level}");
            return $"{a.Level} risk: {a.Recommendation}";
        }));

        var reports = await Task.WhenAll(workers);
        // Without a planner the model workers never ran: list them as missing so the summary cannot look complete.
        if (planMode == "rules")
            reports = [.. reports, new("Email (model)", "failed", "AI unavailable: emails were not read"),
                new("Risk (model)", "failed", "AI unavailable: risk was not assessed")];
        var planReport = new WorkerReport("Plan (" + planMode + ")", "ok", $"{string.Join(", ", plan)}. {reason}");

        // 3. A model writes the summary; code checks it contains no number the workers did not report.
        var (summary, nextSteps, mode) = await SummarizeAsync(c, o, reports, ct);
        span?.SetTag("crm.assessment.mode", mode);
        return new([planReport, .. reports], summary, span?.TraceId.ToString() ?? "", nextSteps, mode);
    }

    private async Task<(List<string> Workers, string Reason, string Mode)> PlanAsync(Opportunity o, int activityCount, int emailCount, CancellationToken ct)
    {
        var names = Catalog.Select(x => x.Name).ToHashSet();
        try
        {
            var p = await models.AskAsync<Plan>("assessment.plan", "small", PromptCatalog.Plan, Schemas.Plan, new
            {
                availableWorkers = Catalog.Select(x => new { name = x.Name, description = x.Description }),
                facts = new { activityCount, emailCount, stage = o.Stage.ToString(), amount = o.Amount, requestedDiscountPercent = o.RequestedDiscountPercent }
            }, x => x.Workers is { Count: > 0 } && x.Workers.All(names.Contains), ct);
            return (p.Workers.Distinct().ToList(), p.Reason, "model");
        }
        catch (ModelUnavailableException)
        {
            // Graceful degradation: no planner, so run every code worker (cheap, safe) and say so.
            return (["activity", "financial", "policy"], "Planner unavailable: ran the code workers only.", "rules");
        }
    }

    private async Task<(string Summary, IReadOnlyList<string> NextSteps, string Mode)> SummarizeAsync(
        Customer c, Opportunity o, WorkerReport[] reports, CancellationToken ct)
    {
        var evidence = string.Join(" ", reports.Select(r => r.Finding)) + $" {o.Id} {o.Title} {o.Amount:0} {o.RequestedDiscountPercent:0.##}";
        try
        {
            var s = await models.AskWithReviewAsync<Synthesis>("assessment.synthesize", "reasoning", PromptCatalog.Synthesis, Schemas.Synthesis, new
            {
                customer = c.Name,
                opportunity = new { o.Id, o.Title, o.Amount, stage = o.Stage.ToString(), o.RequestedDiscountPercent },
                reports = reports.Select(r => new { r.Worker, r.Status, r.Finding })
            }, x => ReviewSummary(x, reports, evidence), ct);
            return (s.Summary, s.NextSteps ?? [], "ai");
        }
        catch (ModelUnavailableException)
        {
            var ok = reports.Where(r => r.Status == "ok").Select(r => r.Finding);
            var failed = reports.Where(r => r.Status != "ok").Select(r => r.Worker).ToList();
            return ($"{c.Name} / {o.Title}: " + string.Join(". ", ok) + (failed.Count > 0 ? $". INCOMPLETE, missing: {string.Join(", ", failed)}" : "."),
                [], "rules-only");
        }
    }

    /// <summary>The evaluator: the summary may not contain a number that no worker reported, and must admit missing parts.</summary>
    private static string? ReviewSummary(Synthesis s, WorkerReport[] reports, string evidence)
    {
        if (string.IsNullOrWhiteSpace(s.Summary)) return "the summary is empty";
        if (Grounding.UnsupportedNumber(s.Summary + " " + string.Join(" ", s.NextSteps ?? []), evidence) is { } invented)
            return $"the number '{invented}' is not in any worker report";
        var failed = reports.Where(r => r.Status != "ok").ToList();
        if (failed.Count > 0 && !Regex.IsMatch(s.Summary, "incomplete|missing|unavailable|could not", RegexOptions.IgnoreCase))
            return "a worker failed (" + string.Join(", ", failed.Select(f => f.Worker)) + ") but the summary does not say the review is incomplete";
        return null;
    }

    private static async Task<WorkerReport> Worker(string name, Func<Task<string>> work)
    {
        using var span = AiTelemetry.Start("Orchestration", $"worker {name}");
        try { return new(name, "ok", await work()); }
        catch (ModelUnavailableException ex) { return new(name, "failed", ex.Message); }
    }
}
