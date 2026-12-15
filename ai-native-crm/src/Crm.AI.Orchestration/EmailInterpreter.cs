using Crm.AI.ControlPlane;
using Crm.AI.Gateway;

namespace Crm.AI.Orchestration;

public static class EmailInterpreter
{
    public static Task<EmailFacts> InterpretEmailAsync(this StructuredModel models, string subject, string body, CancellationToken ct) =>
        models.AskAsync<EmailFacts>("email.interpret", "small", PromptCatalog.Email, Schemas.Email, new { subject, body },
            f => f.ToolCalls is not null && f.Concerns is not null, ct);
}
