namespace Crm.AI.Gateway;

/// <summary>Provider-independent request. Callers name a model ALIAS, never a vendor model.</summary>
public sealed record ModelRequest(string Task, string ModelAlias, string SystemPrompt, string ContextJson, string JsonSchema);
public sealed record ModelResponse(string Json, string Model, int InputTokens, int OutputTokens);

public interface IModelProvider
{
    string Name { get; }
    Task<ModelResponse> CompleteAsync(ModelRequest request, string model, CancellationToken ct);
}

public sealed class GatewayOptions
{
    public string Provider { get; set; } = "Simulated";
    public Dictionary<string, string> Models { get; set; } = new() { ["small"] = "gpt-5.4-mini", ["reasoning"] = "gpt-5.4", ["judge"] = "gpt-5.5" };
    public int TimeoutSeconds { get; set; } = 60;
    public string EmbeddingModel { get; set; } = "text-embedding-3-small";
    public int MaxOutputTokens { get; set; } = 2000;
    /// <summary>For reasoning models only (gpt-5 family, o-series): low keeps the demo fast.</summary>
    public string ReasoningEffort { get; set; } = "low";
    /// <summary>Demo switch: behave as if the provider is down.</summary>
    public bool SimulateOutage { get; set; }
}

public sealed class ModelUnavailableException(string message, Exception? inner = null) : Exception(message, inner);
