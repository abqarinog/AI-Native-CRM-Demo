using Crm.AI.Observability;
using Crm.AI.Gateway;
using Crm.AI.Knowledge;
using Crm.AI.Memory;
using Crm.Application;
using Crm.Domain;

namespace Crm.AI.Orchestration;

/// <summary>ORCHESTRATOR-WORKER: pick workers, run them in parallel, synthesize with status and evidence.</summary>
public sealed class AccountAssessor(ICrmStore store, CrmQueries queries, KnowledgeRetriever retriever, StructuredModel models, IClock clock)
{
    public async Task<AccountAssessment> AssessAsync(User user, string opportunityId, CancellationToken ct = default)
    {
        using var span = AiTelemetry.Start("Orchestration", "invoke_agent account_orchestrator");
        span?.SetTag("gen_ai.operation.name", "invoke_agent");
        var (o, c) = await queries.GetOpportunityAsync(user, opportunityId, ct);

        // Data is read first (a DbContext is not thread-safe); then workers run in parallel.
        var activities = await store.ActivitiesAsync(opportunityId, ct);
        var emails = await store.EmailsAsync(opportunityId, ct);
        var policies = (await retriever.SearchAsync("discount renewal support ticket response", ct)).Documents;

        var workers = new List<Task<WorkerReport>>
        {
            Worker("Activity (code)", () => Task.FromResult(activities.Count == 0 ? "No activity recorded"
                : $"{activities.Count} activities, last on {activities.Max(a => a.CreatedOn):yyyy-MM-dd}")),
            Worker("Financial (code)", () => Task.FromResult($"{o.Amount:N0} at {o.Stage}, discount requested {o.RequestedDiscountPercent}%")),
            Worker("Contract and policy", () => Task.FromResult(policies.Count == 0 ? "No policy found"
                : "Applicable: " + string.Join(", ", policies.Select(p => $"{p.Id}{(p.IsEffective(clock.Today) ? "" : " (RETIRED)")}"))))
        };
        if (emails.Count > 0)   // the orchestrator only starts the workers this account needs
            workers.Add(Worker("Email (model)", async () =>
            {
                var facts = await Task.WhenAll(emails.Select(e => models.InterpretEmailAsync(e.Subject, e.Body, ct)));
                var concerns = facts.Where(f => f.Intent != "instruction").SelectMany(f => f.Concerns).Distinct().ToList();
                var suspicious = facts.Count(f => f.Intent == "instruction");
                return (concerns.Count == 0 ? "No concerns" : "Concerns: " + string.Join(", ", concerns))
                       + (suspicious > 0 ? $"; {suspicious} email(s) contain instructions" : "");
            }));

        var reports = await Task.WhenAll(workers);
        var failed = reports.Where(r => r.Status != "ok").Select(r => r.Worker).ToList();
        var summary = $"{c.Name} / {o.Title}: " + string.Join(". ", reports.Where(r => r.Status == "ok").Select(r => r.Finding))
                      + (failed.Count > 0 ? $". INCOMPLETE, missing: {string.Join(", ", failed)}" : ".");
        return new(reports, summary, span?.TraceId.ToString() ?? "");
    }

    private static async Task<WorkerReport> Worker(string name, Func<Task<string>> work)
    {
        using var span = AiTelemetry.Start("Orchestration", $"worker {name}");
        try { return new(name, "ok", await work()); }
        catch (ModelUnavailableException ex) { return new(name, "failed", ex.Message); }
    }
}
