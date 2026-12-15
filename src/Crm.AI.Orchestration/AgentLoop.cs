using Crm.AI.ControlPlane;
using Crm.AI.Gateway;
using Crm.AI.Observability;
using Crm.AI.Tools;
using Crm.Application;
using Crm.Domain;

namespace Crm.AI.Orchestration;

/// <summary>
/// AGENT LOOP (reason, act, observe): the MODEL chooses the next tool, the HARNESS sets the bounds:
/// a step budget, a read-only allow-list, no repeated calls, and the user's own permissions.
/// </summary>
public sealed class AgentLoop(CrmQueries queries, ReadTools tools, StructuredModel models, AiSettings settings)
{
    private sealed record Step(string Tool, string Reason, string Brief);
    private sealed record Observation(string Tool, string Result);

    public async Task<AgentResult> PrepareMeetingAsync(User user, string opportunityId, CancellationToken ct = default)
    {
        using var span = AiTelemetry.Start("Orchestration", "invoke_agent meeting_agent", "invoke_agent");
        var traceId = span?.TraceId.ToString() ?? "";
        await queries.GetOpportunityAsync(user, opportunityId, ct);   // authorize BEFORE the model is involved

        var observations = new List<Observation>();
        var steps = new List<AgentStepView>();
        var stopped = $"step budget of {settings.MaxAgentSteps} spent";
        var brief = "";
        try
        {
            for (var i = 1; i <= settings.MaxAgentSteps; i++)
            {
                var next = await models.AskAsync<Step>("agent.next", "reasoning", PromptCatalog.Agent, Schemas.AgentStep,
                    new { goal = $"Prepare for a meeting about {opportunityId}", availableTools = settings.AgentTools, observations },
                    s => s.Tool == "finish" || settings.AgentTools.Contains(s.Tool), ct);
                if (next.Tool == "finish") { brief = next.Brief; stopped = "the model finished"; steps.Add(new(i, "finish", next.Reason, "")); break; }
                if (observations.Any(o => o.Tool == next.Tool)) { stopped = "repeated tool call"; break; }
                var result = await tools.RunAsync(next.Tool, user, opportunityId, settings.AgentTools, ct);
                observations.Add(new(next.Tool, result));
                steps.Add(new(i, next.Tool, next.Reason, result));
            }
        }
        catch (ModelUnavailableException ex) { stopped = ex.Message; }

        if (brief.Length == 0) brief = string.Join("\n", observations.Select(o => $"- {o.Tool}: {o.Result}"));
        span?.SetTag("crm.agent.steps", steps.Count);
        span?.SetTag("crm.agent.stopped", stopped);
        return new(steps, brief, stopped, traceId);
    }
}
