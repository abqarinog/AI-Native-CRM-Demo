using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Crm.AI.Gateway;
using Xunit;

namespace Crm.Tests;

/// <summary>Offline contract tests for the real OpenAI adapter. No network and no real key are used.</summary>
[Collection("env")]
public sealed class OpenAiProviderTests : IDisposable
{
    private readonly string? _old = Environment.GetEnvironmentVariable("OPENAI_API_KEY");
    public OpenAiProviderTests() => Environment.SetEnvironmentVariable("OPENAI_API_KEY", "test-key-not-real");
    public void Dispose() => Environment.SetEnvironmentVariable("OPENAI_API_KEY", _old);

    private sealed class Handler(HttpStatusCode code, string body) : HttpMessageHandler
    {
        public int Calls; public string? Sent; public string? Auth;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Calls++; Sent = await r.Content!.ReadAsStringAsync(ct); Auth = r.Headers.Authorization?.Parameter;
            return new HttpResponseMessage(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }
    private sealed class Factory(Handler h) : IHttpClientFactory { public HttpClient CreateClient(string name) => new(h); }

    private static readonly ModelRequest Req = new("risk.assess", "reasoning", "system text", "{\"a\":1}", """{"type":"object","additionalProperties":false,"required":["x"],"properties":{"x":{"type":"string"}}}""");
    private const string Ok = """{"status":"completed","model":"gpt-5-2025","output":[{"type":"reasoning"},{"type":"message","content":[{"type":"output_text","text":"{\"x\":\"hi\"}"}]}],"usage":{"input_tokens":120,"output_tokens":30}}""";

    [Fact]
    public async Task Sends_strict_schema_store_false_and_bearer_key_then_parses_text_and_usage()
    {
        var h = new Handler(HttpStatusCode.OK, Ok);
        var r = await new OpenAiProvider(new Factory(h), new GatewayOptions()).CompleteAsync(Req, "gpt-5-mini", default);
        var sent = JsonNode.Parse(h.Sent!)!;
        Assert.Equal("{\"x\":\"hi\"}", r.Json);
        Assert.Equal((120, 30), (r.InputTokens, r.OutputTokens));
        Assert.False((bool)sent["store"]!);
        Assert.True((bool)sent["text"]!["format"]!["strict"]!);
        Assert.Equal("risk_assess", (string?)sent["text"]!["format"]!["name"]);
        Assert.Equal("low", (string?)sent["reasoning"]!["effort"]);
        Assert.Equal("system text", (string?)sent["instructions"]);
        Assert.Equal("test-key-not-real", h.Auth);
        Assert.DoesNotContain("test-key-not-real", h.Sent);
    }

    [Fact]
    public async Task Non_reasoning_models_get_no_reasoning_setting()
    {
        var h = new Handler(HttpStatusCode.OK, Ok);
        await new OpenAiProvider(new Factory(h), new GatewayOptions()).CompleteAsync(Req, "gpt-4.1-mini", default);
        Assert.Null(JsonNode.Parse(h.Sent!)!["reasoning"]);
    }

    [Fact]
    public async Task Expired_key_gives_a_clear_reason_and_is_not_retried()
    {
        var h = new Handler(HttpStatusCode.Unauthorized, """{"error":{"message":"Your API key has expired.","code":"expired_secret_key"}}""");
        var gateway = new ModelGateway([new OpenAiProvider(new Factory(h), new GatewayOptions { Provider = "OpenAI" })], new GatewayOptions { Provider = "OpenAI" });
        var ex = await Assert.ThrowsAsync<ModelUnavailableException>(() => gateway.CompleteAsync(Req));
        Assert.Equal(1, h.Calls);
        Assert.Contains("rejected the API key", ex.Message);
        Assert.Contains("expired", ex.Message);
    }

    [Fact]
    public async Task Rate_limit_is_retried_once_then_reported()
    {
        var h = new Handler(HttpStatusCode.TooManyRequests, """{"error":{"message":"slow down"}}""");
        var gateway = new ModelGateway([new OpenAiProvider(new Factory(h), new GatewayOptions { Provider = "OpenAI" })], new GatewayOptions { Provider = "OpenAI" });
        await Assert.ThrowsAsync<ModelUnavailableException>(() => gateway.CompleteAsync(Req));
        Assert.Equal(2, h.Calls);
    }

    [Theory]
    [InlineData("""{"status":"incomplete","output":[]}""", "incomplete")]
    [InlineData("""{"status":"completed","output":[{"type":"message","content":[{"type":"refusal","refusal":"no"}]}]}""", "refused")]
    [InlineData("""{"status":"completed","output":[]}""", "no text")]
    public void Unusable_responses_are_rejected(string json, string expected) =>
        Assert.Contains(expected, Assert.Throws<ModelProviderException>(() => OpenAiProvider.Parse(json, "m")).Message);
}

[CollectionDefinition("env", DisableParallelization = true)]
public sealed class EnvCollection;
