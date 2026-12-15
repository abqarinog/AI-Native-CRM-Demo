using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Crm.AI.ControlPlane;

namespace Crm.AI.Gateway;

/// <summary>THE GATE between model text and typed software: invalid output is rejected, never accepted.</summary>
public sealed class StructuredModel(ModelGateway gateway, AiSettings settings)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true
    };

    public async Task<T> AskAsync<T>(string task, string alias, Prompt prompt, string schema, object context,
        Func<T, bool> isValid, CancellationToken ct = default)
    {
        var request = new ModelRequest(task, alias, prompt.Text, JsonSerializer.Serialize(context, Json), schema);
        Activity.Current?.SetTag("crm.prompt." + task, prompt.Version);
        for (var attempt = 0; attempt <= settings.MaxRetries; attempt++)
        {
            var response = await gateway.CompleteAsync(request, ct);
            try
            {
                var value = JsonSerializer.Deserialize<T>(response.Json, Json);
                if (value is not null && isValid(value)) return value;
            }
            catch (JsonException) { /* fall through to retry */ }
        }
        throw new ModelUnavailableException($"Model output for {task} failed validation");
    }

    /// <summary>
    /// EVALUATOR-OPTIMIZER: like AskAsync, but 'review' returns the PROBLEM (or null when fine). The problem is fed back to
    /// the model as 'reviewerFeedback' on the next attempt, so the retry is a correction, not a blind repeat.
    /// </summary>
    public async Task<T> AskWithReviewAsync<T>(string task, string alias, Prompt prompt, string schema, object context,
        Func<T, string?> review, CancellationToken ct = default)
    {
        var node = JsonSerializer.SerializeToNode(context, Json)!.AsObject();
        node["reviewerFeedback"] = null;
        Activity.Current?.SetTag("crm.prompt." + task, prompt.Version);
        string? problem = null;
        for (var attempt = 0; attempt <= settings.MaxRetries; attempt++)
        {
            node["reviewerFeedback"] = problem;
            var response = await gateway.CompleteAsync(new ModelRequest(task, alias, prompt.Text, node.ToJsonString(), schema), ct);
            try
            {
                var value = JsonSerializer.Deserialize<T>(response.Json, Json);
                problem = value is null ? "empty output" : review(value);
                if (value is not null && problem is null) return value;
            }
            catch (JsonException ex) { problem = "output was not valid JSON for the schema: " + ex.Message; }
            Activity.Current?.AddEvent(new ActivityEvent("review.rejected", tags: new ActivityTagsCollection { ["crm.review.problem"] = problem }));
        }
        throw new ModelUnavailableException($"Model output for {task} failed review: {problem}");
    }
}
