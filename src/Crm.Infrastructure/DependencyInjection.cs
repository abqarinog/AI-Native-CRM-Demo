using Crm.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Crm.Infrastructure;

public static class InfrastructureModule
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection s, string provider, string connectionString)
    {
        s.AddDbContext<CrmDbContext>(o =>
        {
            if (provider.Equals("SqlServer", StringComparison.OrdinalIgnoreCase)) o.UseSqlServer(connectionString);
            else o.UseSqlite(connectionString);
        });
        return s.AddScoped<ICrmStore, EfCrmStore>();
    }
}
