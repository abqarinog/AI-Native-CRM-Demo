using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Crm.AI.Observability;

namespace Crm.AI.Gateway;

public sealed record EmbeddingResult(float[][] Vectors, string Model, int Tokens);

/// <summary>
/// Real embeddings through OpenAI (fixed host, key from OPENAI_API_KEY only, never logged).
/// Lives in the gateway because it is model access, like chat completions.
/// </summary>
public sealed class OpenAiEmbeddingClient(IHttpClientFactory factory, GatewayOptions options)
{
    public const string Endpoint = "https://api.openai.com/v1/embeddings";

    public async Task<EmbeddingResult> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct)
    {
        if (options.SimulateOutage) throw new ModelProviderException("Simulated provider outage", HttpStatusCode.ServiceUnavailable, retryable: true);
        var key = Environment.GetEnvironmentVariable("OPENAI_API_KEY");
        if (string.IsNullOrWhiteSpace(key))
            throw new ModelProviderException("OPENAI_API_KEY is not set", HttpStatusCode.Unauthorized, retryable: false);

        using var span = AiTelemetry.Start("Knowledge", $"embeddings {options.EmbeddingModel}", "embeddings", ActivityKind.Client);
        span?.SetTag("gen_ai.provider.name", "openai");
        span?.SetTag("gen_ai.request.model", options.EmbeddingModel);
        span?.SetTag("crm.embedding.inputs", texts.Count);

        var body = new JsonObject
        {
            ["model"] = options.EmbeddingModel,
            ["input"] = new JsonArray(texts.Select(t => (JsonNode)JsonValue.Create(t)!).ToArray()),
            ["encoding_format"] = "float"
        };
        using var message = new HttpRequestMessage(HttpMethod.Post, Endpoint) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(options.TimeoutSeconds));
        using var response = await factory.CreateClient("openai").SendAsync(message, timeout.Token);
        var text = await response.Content.ReadAsStringAsync(timeout.Token);
        if (!response.IsSuccessStatusCode)
        {
            span?.SetStatus(ActivityStatusCode.Error, ((int)response.StatusCode).ToString());
            throw new ModelProviderException(OpenAiProvider.Describe(response.StatusCode, text), response.StatusCode, retryable: false);
        }
        var result = Parse(text, texts.Count, options.EmbeddingModel);
        span?.SetTag("gen_ai.usage.input_tokens", result.Tokens);
        return result;
    }

    public static EmbeddingResult Parse(string json, int expected, string model)
    {
        var root = JsonNode.Parse(json)!.AsObject();
        var data = (root["data"]?.AsArray() ?? []).OrderBy(d => (int?)d?["index"] ?? 0).ToList();
        if (data.Count != expected)
            throw new ModelProviderException($"OpenAI returned {data.Count} embeddings for {expected} inputs", HttpStatusCode.OK, retryable: false);
        var vectors = data.Select(d => Normalize(d!["embedding"]!.AsArray().Select(x => (float)x!).ToArray())).ToArray();
        return new(vectors, (string?)root["model"] ?? model, (int?)root["usage"]?["total_tokens"] ?? 0);
    }

    private static float[] Normalize(float[] v)
    {
        var norm = MathF.Sqrt(v.Sum(x => x * x));
        return norm == 0 ? v : v.Select(x => x / norm).ToArray();
    }
}
