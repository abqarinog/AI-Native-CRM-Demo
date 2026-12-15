using Crm.AI.ControlPlane;
using Crm.AI.Guardrails;
using Crm.AI.Knowledge;
using Crm.AI.Memory;
using Crm.AI.Observability;
using Crm.Application;
using Crm.Domain;

namespace Crm.AI.Tools;

public sealed record ToolCall(string Name, string Subject, string NewOwnerId, int DueInDays);
public sealed record ToolDefinition(string Name, string Kind, bool NeedsApproval, string Description);

/// <summary>The catalogue of everything the model can ask for. Nothing else exists for it.</summary>
public static class ToolRegistry
{
    public static readonly IReadOnlyList<ToolDefinition> All =
    [
        new("get_opportunity",  "read",  false, "Opportunity and customer, through the authorized use case"),
        new("get_activities",   "read",  false, "Activity history of an opportunity"),
        new("search_knowledge", "read",  false, "Policy search (RAG)"),
        new("recall_memory",    "read",  false, "The current user's preferences and recent turns"),
        new("create_follow_up", "write", true,  "Proposes a follow-up activity"),
        new("change_owner",     "write", true,  "Proposes an account owner change (manager only)")
    ];
}

/// <summary>Read tools run as the CURRENT USER, so the agent sees only what the user may see.</summary>
public sealed class ReadTools(CrmQueries queries, ICrmStore store, KnowledgeRetriever knowledge, MemoryStore memory, ActionGuard guard)
{
    public async Task<string> RunAsync(string tool, User user, string opportunityId, IEnumerable<string> allowList, CancellationToken ct = default)
    {
        using var span = AiTelemetry.Start("Tools", $"execute_tool {tool}", "execute_tool");
        span?.SetTag("gen_ai.tool.name", tool);
        if (!guard.Allows(tool, allowList)) return "refused: not in the allow-list";

        var (o, c) = await queries.GetOpportunityAsync(user, opportunityId, ct);   // authorize first, for every tool
        return tool switch
        {
            "get_opportunity" => $"{c.Name}, {o.Title}: {o.Stage}, {o.Amount:N0}, discount requested {o.RequestedDiscountPercent}%",
            "get_activities" => string.Join("; ", (await store.ActivitiesAsync(opportunityId, ct)).Select(a => $"{a.Type} {a.Subject} ({a.CreatedOn:yyyy-MM-dd})")),
            "search_knowledge" => string.Join("; ", (await knowledge.SearchAsync($"discount support renewal {c.Name}", ct)).Documents.Select(d => $"{d.Id}: {d.Text}")),
            "recall_memory" => string.Join("; ", memory.Recall(user.Id).Select(m => m.Text)),
            _ => "unknown tool"
        };
    }
}

/// <summary>A write tool never writes: it creates a PROPOSAL under the user's permissions, and a human decides.</summary>
public sealed class ToolExecutor(ProposalWorkflow workflow, ActionGuard guard, AiSettings settings)
{
    public async Task<Proposal?> ExecuteAsync(User user, string opportunityId, ToolCall call, CancellationToken ct = default,
        string? warning = null)
    {
        using var span = AiTelemetry.Start("Tools", $"execute_tool {call.Name}", "execute_tool");
        span?.SetTag("gen_ai.tool.name", call.Name);

        if (call.Name is not ("create_follow_up" or "change_owner") || !guard.Allows(call.Name, settings.EmailTools))
        {
            span?.SetTag("crm.tool.outcome", "not in allow-list");
            return null;
        }
        var kind = call.Name == "change_owner" ? ProposalKind.ChangeOwner : ProposalKind.CreateFollowUp;
        var proposal = await workflow.ProposeAsync(user, new Proposal
        {
            Kind = kind, OpportunityId = opportunityId, RequestedBy = user.Id, Initiator = "AI",
            Summary = call.Subject.Length > 200 ? call.Subject[..200] : call.Subject,
            NewOwnerId = kind == ProposalKind.ChangeOwner ? call.NewOwnerId : null,
            Reason = warning,   // shown to the approver; a policy denial overrides it
            DueInDays = Math.Clamp(call.DueInDays, 0, 90)
        }, ct);
        span?.SetTag("crm.tool.outcome", proposal.Status.ToString());
        if (proposal.Reason is not null) span?.SetTag("crm.tool.reason", proposal.Reason);
        return proposal;
    }
}
