using System.Text.Json.Nodes;
using Crm.AI.ControlPlane;
using Crm.AI.Gateway;
using Xunit;

namespace Crm.Tests;

public sealed class ReviewLoopTests
{
    private sealed class Fake(params string[] outputs) : IModelProvider
    {
        public string Name => "Fake";
        public List<string> Contexts { get; } = [];
        public Task<ModelResponse> CompleteAsync(ModelRequest r, string model, CancellationToken ct)
        {
            Contexts.Add(r.ContextJson);
            return Task.FromResult(new ModelResponse(outputs[Math.Min(Contexts.Count - 1, outputs.Length - 1)], model, 1, 1));
        }
    }
    private sealed record Out(string Summary);
    private static readonly Prompt P = new("t-v1", "test");

    private static StructuredModel Build(Fake f, int retries = 1)
    {
        var o = new GatewayOptions { Provider = "Fake", Models = new() { ["small"] = "m" } };
        return new StructuredModel(new ModelGateway([f], o), new AiSettings { MaxRetries = retries });
    }

    [Fact]
    public async Task Rejected_draft_is_retried_with_the_reason_in_the_context()
    {
        var fake = new Fake("""{"summary":"bad 99"}""", """{"summary":"good"}""");
        var result = await Build(fake).AskWithReviewAsync<Out>("t.task", "small", P, "{}", new { x = 1 },
            o => o.Summary.Contains("99") ? "the number '99' is not in any report" : null);
        Assert.Equal("good", result.Summary);
        Assert.Equal(2, fake.Contexts.Count);
        Assert.Null((string?)JsonNode.Parse(fake.Contexts[0])!["reviewerFeedback"]);
        Assert.Contains("99", (string?)JsonNode.Parse(fake.Contexts[1])!["reviewerFeedback"]);
        Assert.Equal(1, (int?)JsonNode.Parse(fake.Contexts[1])!["x"]);   // original context is preserved
    }

    [Fact]
    public async Task Still_failing_after_the_retry_budget_is_rejected_not_accepted()
    {
        var fake = new Fake("""{"summary":"bad 99"}""");
        await Assert.ThrowsAsync<ModelUnavailableException>(() => Build(fake).AskWithReviewAsync<Out>("t.task", "small", P, "{}", new { },
            o => "always wrong"));
        Assert.Equal(2, fake.Contexts.Count);   // first try + one retry, then stop
    }
}
