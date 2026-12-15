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
    public Dictionary<string, string> Models { get; set; } = new() { ["small"] = "gpt-5-mini", ["reasoning"] = "gpt-5" };
    public int TimeoutSeconds { get; set; } = 60;
    /// <summary>Demo switch: behave as if the provider is down.</summary>
    public bool SimulateOutage { get; set; }
}

public sealed class ModelUnavailableException(string message, Exception? inner = null) : Exception(message, inner);
