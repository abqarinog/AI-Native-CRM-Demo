using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Crm.AI.Gateway;

/// <summary>Opt-in real provider. The key is read from the OPENAI_API_KEY environment variable only.</summary>
public sealed class OpenAiProvider(IHttpClientFactory factory) : IModelProvider
{
    public string Name => "OpenAI";

    public async Task<ModelResponse> CompleteAsync(ModelRequest request, string model, CancellationToken ct)
    {
        var key = Environment.GetEnvironmentVariable("OPENAI_API_KEY")
                  ?? throw new InvalidOperationException("OPENAI_API_KEY is not set");
        var body = new JsonObject
        {
            ["model"] = model,
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = request.SystemPrompt },
                new JsonObject { ["role"] = "user", ["content"] = request.ContextJson }),
            ["response_format"] = new JsonObject
            {
                ["type"] = "json_schema",
                ["json_schema"] = new JsonObject
                {
                    ["name"] = request.Task.Replace('.', '_'), ["strict"] = true,
                    ["schema"] = JsonNode.Parse(request.JsonSchema)
                }
            }
        };
        using var message = new HttpRequestMessage(HttpMethod.Post, "https://api.openai.com/v1/chat/completions") { Content = JsonContent.Create(body) };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var response = await factory.CreateClient("openai").SendAsync(message, ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"OpenAI returned {(int)response.StatusCode}");
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        var usage = json.GetProperty("usage");
        return new ModelResponse(
            json.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "{}",
            model, usage.GetProperty("prompt_tokens").GetInt32(), usage.GetProperty("completion_tokens").GetInt32());
    }
}
