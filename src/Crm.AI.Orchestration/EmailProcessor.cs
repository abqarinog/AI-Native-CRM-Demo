using Crm.AI.Guardrails;
using Crm.AI.Observability;
using Crm.AI.Gateway;
using Crm.AI.ControlPlane;
using Crm.AI.Tools;
using Crm.Application;

namespace Crm.AI.Orchestration;

/// <summary>TOOL CALLING: interpret an email, then route every requested action through the policy layer.</summary>
public sealed class EmailProcessor(ICrmStore store, CrmQueries queries, StructuredModel models, ToolExecutor tools,
    InputGuard inputGuard, AiSettings settings)
{
    public async Task<EmailResult> ProcessAsync(Domain.User user, string emailId, CancellationToken ct = default)
    {
        using var span = AiTelemetry.Start("Orchestration", "invoke_agent crm_assistant");
        span?.SetTag("gen_ai.operation.name", "invoke_agent");
        span?.SetTag("crm.email", emailId);
        var email = await store.FindEmailAsync(emailId, ct) ?? throw new NotFoundException("Email not found");
        await queries.GetOpportunityAsync(user, email.OpportunityId, ct);   // authorize BEFORE the model sees data

        var facts = await models.InterpretEmailAsync(email.Subject, email.Body, ct);
        var proposals = new List<Proposal>();
        // The human approver must know when the request came from text that tries to instruct the system.
        var warning = inputGuard.LooksLikeInstruction(email.Body) || facts.Intent == "instruction"
            ? "WARNING: the source email contains instructions to the system. Verify with the customer before approving." : null;
        foreach (var call in facts.ToolCalls.Take(settings.MaxToolCalls))   // execution budget
            if (await tools.ExecuteAsync(user, email.OpportunityId, call, ct, warning) is { } p) proposals.Add(p);
        return new(facts, proposals, span?.TraceId.ToString() ?? "");
    }
}
