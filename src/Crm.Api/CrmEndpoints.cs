using Crm.Application;

namespace Crm.Api;

/// <summary>BUSINESS front door: classic, deterministic REST. No AI involved.</summary>
public static class CrmEndpoints
{
    public sealed record FollowUpRequest(string Subject, int DueInDays);

    public static void MapCrm(this WebApplication app)
    {
        var api = app.MapGroup("/api");

        api.MapGet("/opportunities", async (HttpContext http, ICrmStore store, CrmQueries queries) =>
        {
            var user = await http.RequireUserAsync(store);
            return (await queries.ListOpportunitiesAsync(user)).Select(x => new
            {
                x.Opportunity.Id, Customer = x.Customer.Name, x.Customer.OwnerId, x.Opportunity.Title,
                x.Opportunity.Amount, x.Opportunity.Stage, x.Opportunity.RequestedDiscountPercent
            });
        });

        api.MapGet("/opportunities/{id}", async (string id, HttpContext http, ICrmStore store, CrmQueries queries) =>
        {
            var user = await http.RequireUserAsync(store);
            await queries.GetOpportunityAsync(user, id);
            return new { Activities = await store.ActivitiesAsync(id), Emails = await store.EmailsAsync(id) };
        });

        api.MapGet("/pipeline", async (HttpContext http, ICrmStore store, CrmQueries queries) =>
            new { Total = await queries.PipelineTotalAsync(await http.RequireUserAsync(store)) });

        // Same use case the AI tool ends in.
        api.MapPost("/opportunities/{id}/follow-ups", async (string id, FollowUpRequest body, HttpContext http, ICrmStore store, CreateFollowUp useCase) =>
            await useCase.ExecuteAsync(await http.RequireUserAsync(store), id, body.Subject, body.DueInDays, "Human"));

        api.MapGet("/audit", async (HttpContext http, ICrmStore store) =>
        {
            var user = await http.RequireUserAsync(store);
            var entries = await store.AuditAsync();
            return user.Role == Domain.Role.Manager ? entries : entries.Where(e => e.UserId == user.Id);
        });
    }
}
