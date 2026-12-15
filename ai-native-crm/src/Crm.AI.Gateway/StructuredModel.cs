using System.Diagnostics;
using System.Text.Json;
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
}
