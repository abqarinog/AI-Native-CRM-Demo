using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Crm.AI.Gateway;
using Crm.AI.Knowledge;
using Xunit;

namespace Crm.Tests;

/// <summary>Offline contract tests for the real embeddings path. No network and no real key are used.</summary>
[Collection("env")]
public sealed class OpenAiEmbeddingTests : IDisposable
{
    private readonly string? _old = Environment.GetEnvironmentVariable("OPENAI_API_KEY");
    public OpenAiEmbeddingTests() => Environment.SetEnvironmentVariable("OPENAI_API_KEY", "test-key-not-real");
    public void Dispose() => Environment.SetEnvironmentVariable("OPENAI_API_KEY", _old);

    private sealed class Handler(HttpStatusCode code, Func<string, string> body) : HttpMessageHandler
    {
        public int Calls; public string? Sent;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Calls++; Sent = await r.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(code) { Content = new StringContent(body(Sent), Encoding.UTF8, "application/json") };
        }
    }
    private sealed class Factory(Handler h) : IHttpClientFactory { public HttpClient CreateClient(string name) => new(h); }

    // Fake API: out-of-order data, vector direction depends on the text so we can check mapping.
    private static string Echo(string sent)
    {
        var inputs = JsonNode.Parse(sent)!["input"]!.AsArray().Select(x => (string)x!).ToList();
        var data = inputs.Select((t, i) => new JsonObject { ["index"] = i, ["embedding"] = new JsonArray(t.Length, 1, 0) }).Reverse().ToArray();
        return new JsonObject { ["model"] = "text-embedding-3-small", ["data"] = new JsonArray(data), ["usage"] = new JsonObject { ["total_tokens"] = 7 } }.ToJsonString();
    }

    private static (OpenAiEmbedder, Handler) Make(HttpStatusCode code, Func<string, string> body, GatewayOptions? o = null)
    {
        o ??= new GatewayOptions { Provider = "OpenAI" };
        var h = new Handler(code, body);
        return (new OpenAiEmbedder(new OpenAiEmbeddingClient(new Factory(h), o), new HashingEmbedder(), o), h);
    }

    [Fact]
    public async Task Batches_inputs_in_one_call_reorders_by_index_and_normalizes()
    {
        var (embedder, h) = Make(HttpStatusCode.OK, Echo);
        var batch = await embedder.EmbedAsync(["a", "abcd"]);
        var sent = JsonNode.Parse(h.Sent!)!;
        Assert.Equal(1, h.Calls);
        Assert.Equal("text-embedding-3-small", (string?)sent["model"]);
        Assert.True(batch.Semantic);
        Assert.Null(batch.Warning);
        Assert.All(batch.Vectors, v => Assert.Equal(1f, MathF.Sqrt(v.Sum(x => x * x)), 3));
        Assert.True(batch.Vectors[1][0] > batch.Vectors[0][0]);   // "abcd" (len 4) mapped to the second vector, not swapped
    }

    [Fact]
    public async Task Cache_means_chunks_are_embedded_once()
    {
        var (embedder, h) = Make(HttpStatusCode.OK, Echo);
        await embedder.EmbedAsync(["query one", "chunk a", "chunk b"]);
        await embedder.EmbedAsync(["query two", "chunk a", "chunk b"]);
        Assert.Equal(2, h.Calls);
        Assert.Equal(["query two"], JsonNode.Parse(h.Sent!)!["input"]!.AsArray().Select(x => (string)x!).ToList());
    }

    [Fact]
    public async Task Failure_falls_back_for_the_whole_batch_with_a_warning()
    {
        var (embedder, _) = Make(HttpStatusCode.Unauthorized, _ => """{"error":{"message":"Your API key has expired."}}""");
        var batch = await embedder.EmbedAsync(["discount", "renewal"]);
        Assert.False(batch.Semantic);
        Assert.Equal(HashingEmbedder.Label, batch.Embedder);
        Assert.Contains("expired", batch.Warning);
        Assert.All(batch.Vectors, v => Assert.Equal(256, v.Length));   // all vectors from ONE space
    }

    [Fact]
    public async Task Simulated_outage_falls_back_without_calling_the_network()
    {
        var (embedder, h) = Make(HttpStatusCode.OK, Echo, new GatewayOptions { Provider = "OpenAI", SimulateOutage = true });
        var batch = await embedder.EmbedAsync(["x"]);
        Assert.Equal(0, h.Calls);
        Assert.NotNull(batch.Warning);
    }

    [Fact]
    public async Task Outage_forces_fallback_even_when_everything_is_cached()
    {
        var o = new GatewayOptions { Provider = "OpenAI" };
        var (embedder, _) = Make(HttpStatusCode.OK, Echo, o);
        await embedder.EmbedAsync(["cached text"]);
        o.SimulateOutage = true;
        Assert.NotNull((await embedder.EmbedAsync(["cached text"])).Warning);
    }

    [Fact]
    public void Wrong_number_of_vectors_is_rejected() =>
        Assert.Throws<ModelProviderException>(() => OpenAiEmbeddingClient.Parse("""{"data":[]}""", 2, "m"));

    [Fact]
    public async Task Offline_embedder_is_deterministic_and_not_semantic()
    {
        var a = await new HashingEmbedder().EmbedAsync(["discount policy"]);
        var b = await new HashingEmbedder().EmbedAsync(["discount policy"]);
        Assert.Equal(a.Vectors[0], b.Vectors[0]);
        Assert.False(a.Semantic);
    }
}
