using Crm.AI.Context;
using Crm.AI.ControlPlane;
using Crm.AI.Gateway;
using Crm.AI.Guardrails;
using Crm.AI.Knowledge;
using Crm.AI.Memory;
using Crm.AI.Observability;
using Crm.AI.Tools;
using Crm.Application;
using Microsoft.Extensions.DependencyInjection;

namespace Crm.AI.Orchestration;

/// <summary>Composition root of the AI runtime: one line per layer.</summary>
public static class AiRuntimeModule
{
    public static IServiceCollection AddAiRuntime(this IServiceCollection s, AiSettings settings) => s
        // Control plane and observability
        .AddSingleton(settings).AddSingleton<TraceCollector>()
        // Model gateway: typed output gate
        .AddScoped<StructuredModel>()
        // Knowledge (RAG), memory, context
        .AddSingleton<HashingEmbedder>().AddSingleton<OpenAiEmbedder>()
        .AddSingleton<IEmbedder>(p => p.GetRequiredService<GatewayOptions>().Provider.Equals("OpenAI", StringComparison.OrdinalIgnoreCase)
            ? p.GetRequiredService<OpenAiEmbedder>() : p.GetRequiredService<HashingEmbedder>())
        .AddScoped<KnowledgeRetriever>()
        .AddSingleton<MemoryStore>().AddScoped<ContextBuilder>()
        // Guardrails and tools
        .AddSingleton<InputGuard>().AddSingleton<ActionGuard>()
        .AddScoped<ReadTools>().AddScoped<ToolExecutor>()
        // Orchestration patterns
        .AddScoped<RiskAnalyzer>().AddScoped<IRiskAnalyzer>(p => p.GetRequiredService<RiskAnalyzer>())
        .AddScoped<EmailProcessor>().AddScoped<AccountAssessor>().AddScoped<Assistant>().AddScoped<AgentLoop>();
}
