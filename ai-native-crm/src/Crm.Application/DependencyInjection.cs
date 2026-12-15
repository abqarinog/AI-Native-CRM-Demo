using Microsoft.Extensions.DependencyInjection;

namespace Crm.Application;

public static class ApplicationModule
{
    public static IServiceCollection AddApplication(this IServiceCollection s) => s
        .AddSingleton<IClock, SystemClock>()
        .AddScoped<CrmQueries>()
        .AddScoped<CreateFollowUp>()
        .AddScoped<ChangeOwner>()
        .AddScoped<ProposalWorkflow>();
}
