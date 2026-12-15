using System.Diagnostics;
using Crm.AI.Observability;

namespace Crm.AI.Gateway;

/// <summary>Routing, timeouts, bounded retry and telemetry live here, not scattered through the code.</summary>
public sealed class ModelGateway(IEnumerable<IModelProvider> providers, GatewayOptions options)
{
    public async Task<ModelResponse> CompleteAsync(ModelRequest request, CancellationToken ct = default)
    {
        var provider = providers.FirstOrDefault(p => p.Name.Equals(options.Provider, StringComparison.OrdinalIgnoreCase))
                       ?? throw new InvalidOperationException($"Unknown model provider '{options.Provider}'");
        var model = provider.Name == "Simulated" ? $"simulated-{request.ModelAlias}" : options.Models[request.ModelAlias];

        using var span = AiTelemetry.Start("Model gateway", $"chat {model}", "chat", ActivityKind.Client);
        span?.SetTag("gen_ai.provider.name", provider.Name.ToLowerInvariant());
        span?.SetTag("gen_ai.request.model", model);
        span?.SetTag("crm.task", request.Task);

        Exception? last = null;
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            if (options.SimulateOutage) { last = new HttpRequestException("Simulated provider outage"); continue; }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(options.TimeoutSeconds));
            try
            {
                var response = await provider.CompleteAsync(request, model, timeout.Token);
                span?.SetTag("gen_ai.usage.input_tokens", response.InputTokens);
                span?.SetTag("gen_ai.usage.output_tokens", response.OutputTokens);
                return response;
            }
            catch (ModelProviderException ex) when (!ct.IsCancellationRequested)
            {
                last = ex;
                if (!ex.Retryable) break; // a bad key or refusal will not fix itself: do not retry
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or OperationCanceledException)
            {
                last = ex;
            }
        }
        span?.SetStatus(ActivityStatusCode.Error, last?.Message);
        throw new ModelUnavailableException(
            last is ModelProviderException pe ? $"The model provider is unavailable: {pe.Message}" : "The model provider is unavailable", last);
    }
}
