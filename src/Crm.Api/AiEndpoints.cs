using Crm.AI.ControlPlane;
using Crm.AI.Gateway;
using Crm.AI.Knowledge;
using Crm.AI.Memory;
using Crm.AI.Observability;
using Crm.AI.Orchestration;
using Crm.AI.Tools;
using Crm.Application;
using Crm.Infrastructure;

namespace Crm.Api;

/// <summary>AI front door: every endpoint runs as the current user.</summary>
public static class AiEndpoints
{
    public sealed record TextRequest(string Text);
    public sealed record ControlPlaneState(bool FilterByEffectiveDate, bool RuntimeGroundingCheck, bool SimulateOutage, string Provider, int RetrievalTopK = 3);

    private static string Valid(string? text) =>
        string.IsNullOrWhiteSpace(text) || text.Length > 500 ? throw new ArgumentException("Enter 1-500 characters") : text;

    public static void MapAi(this WebApplication app)
    {
        var api = app.MapGroup("/api");

        // Orchestration patterns
        api.MapPost("/opportunities/{id}/risk", async (string id, HttpContext http, ICrmStore store, RiskAnalyzer analyzer) =>
            await analyzer.AnalyzeWithContextAsync(await http.RequireUserAsync(store), id));
        api.MapPost("/opportunities/{id}/assessment", async (string id, HttpContext http, ICrmStore store, AccountAssessor assessor) =>
            await assessor.AssessAsync(await http.RequireUserAsync(store), id));
        api.MapPost("/opportunities/{id}/agent", async (string id, HttpContext http, ICrmStore store, AgentLoop agent) =>
            await agent.PrepareMeetingAsync(await http.RequireUserAsync(store), id));
        api.MapPost("/emails/{id}/process", async (string id, HttpContext http, ICrmStore store, EmailProcessor processor) =>
            await processor.ProcessAsync(await http.RequireUserAsync(store), id));
        api.MapPost("/assistant/ask", async (TextRequest body, HttpContext http, ICrmStore store, Assistant assistant) =>
        {
            var text = Valid(body.Text);
            return await assistant.AskAsync(await http.RequireUserAsync(store), text);
        });

        // Knowledge (RAG), memory, tools
        api.MapPost("/knowledge/search", async (TextRequest body, HttpContext http, ICrmStore store, KnowledgeRetriever knowledge) =>
        {
            await http.RequireUserAsync(store);
            return await knowledge.SearchAsync(Valid(body.Text));
        });
        api.MapGet("/memory", async (HttpContext http, ICrmStore store, MemoryStore memory) =>
            memory.Recall((await http.RequireUserAsync(store)).Id));
        api.MapPost("/memory", async (TextRequest body, HttpContext http, ICrmStore store, MemoryStore memory) =>
        {
            var user = await http.RequireUserAsync(store);
            memory.RememberPreference(user.Id, Valid(body.Text));
            return memory.Recall(user.Id);
        });
        api.MapGet("/tools", () => ToolRegistry.All);

        // Human in the loop
        api.MapGet("/proposals", async (HttpContext http, ICrmStore store, ProposalWorkflow workflow) =>
            await workflow.ListAsync(await http.RequireUserAsync(store)));
        api.MapPost("/proposals/{id}/{decision:regex(^(approve|reject)$)}", async (string id, string decision, HttpContext http, ICrmStore store, ProposalWorkflow workflow) =>
            await workflow.DecideAsync(await http.RequireUserAsync(store), id, decision == "approve"));

        // Observability
        api.MapGet("/traces/{traceId}", async (string traceId, HttpContext http, ICrmStore store, TraceCollector traces) =>
        {
            await http.RequireUserAsync(store);
            return traces.Get(traceId);
        });

        // Control plane: what is configured and which versions are running
        api.MapGet("/control-plane/registry", (AiSettings s, GatewayOptions g) => new
        {
            g.Provider, g.Models,
            Prompts = PromptCatalog.All.Select(p => new { p.Version, p.Text }),
            Budgets = new { s.MaxContextTokens, s.MaxToolCalls, s.MaxAgentSteps, s.MaxRetries, s.RetrievalTopK },
            s.EmailTools, s.AgentTools
        });

        // Demo switches exist only in Development.
        if (!app.Environment.IsDevelopment()) return;

        api.MapGet("/control-plane", (AiSettings s, GatewayOptions g) =>
            new ControlPlaneState(s.FilterByEffectiveDate, s.RuntimeGroundingCheck, g.SimulateOutage, g.Provider, s.RetrievalTopK));
        api.MapPut("/control-plane", async (ControlPlaneState body, HttpContext http, ICrmStore store, AiSettings s, GatewayOptions g) =>
        {
            await http.RequireUserAsync(store);
            (s.FilterByEffectiveDate, s.RuntimeGroundingCheck, g.SimulateOutage) = (body.FilterByEffectiveDate, body.RuntimeGroundingCheck, body.SimulateOutage);
            s.RetrievalTopK = Math.Clamp(body.RetrievalTopK, 1, 5);
            return new ControlPlaneState(s.FilterByEffectiveDate, s.RuntimeGroundingCheck, g.SimulateOutage, g.Provider, s.RetrievalTopK);
        });
        api.MapPost("/demo/reset", async (HttpContext http, ICrmStore store, CrmDbContext db, IClock clock, MemoryStore memory) =>
        {
            await http.RequireUserAsync(store);
            await Seed.ResetAsync(db, clock.Today);
            memory.Reset();
            return Results.Ok();
        });
    }
}
