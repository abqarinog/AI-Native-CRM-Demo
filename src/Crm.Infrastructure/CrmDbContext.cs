using Crm.Application;
using Crm.Domain;
using Microsoft.EntityFrameworkCore;

namespace Crm.Infrastructure;

/// <summary>System of record: the only authoritative source of transactional truth.</summary>
public sealed class CrmDbContext(DbContextOptions<CrmDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Opportunity> Opportunities => Set<Opportunity>();
    public DbSet<Activity> Activities => Set<Activity>();
    public DbSet<CustomerEmail> Emails => Set<CustomerEmail>();
    public DbSet<PolicyDocument> Policies => Set<PolicyDocument>();
    public DbSet<Proposal> Proposals => Set<Proposal>();
    public DbSet<AuditEntry> Audit => Set<AuditEntry>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Opportunity>().Property(x => x.Amount).HasPrecision(18, 2);
        b.Entity<Opportunity>().Property(x => x.RequestedDiscountPercent).HasPrecision(5, 2);
        b.Entity<PolicyDocument>().Property(x => x.MaxDiscountPercent).HasPrecision(5, 2);
        // Optimistic concurrency: two approvals of one proposal cannot both win.
        b.Entity<Proposal>().Property(x => x.Status).IsConcurrencyToken();
    }
}

public sealed class EfCrmStore(CrmDbContext db) : ICrmStore
{
    public async Task<User?> FindUserAsync(string id, CancellationToken ct) => await db.Users.FirstOrDefaultAsync(x => x.Id == id, ct);
    public async Task<IReadOnlyList<Customer>> CustomersAsync(CancellationToken ct) => await db.Customers.ToListAsync(ct);
    public async Task<Customer?> FindCustomerAsync(string id, CancellationToken ct) => await db.Customers.FirstOrDefaultAsync(x => x.Id == id, ct);
    public async Task<IReadOnlyList<Opportunity>> OpportunitiesAsync(CancellationToken ct) => await db.Opportunities.OrderBy(x => x.Id).ToListAsync(ct);
    public async Task<Opportunity?> FindOpportunityAsync(string id, CancellationToken ct) => await db.Opportunities.FirstOrDefaultAsync(x => x.Id == id, ct);
    public async Task<IReadOnlyList<Activity>> ActivitiesAsync(string oppId, CancellationToken ct) => await db.Activities.Where(x => x.OpportunityId == oppId).ToListAsync(ct);
    public async Task<IReadOnlyList<CustomerEmail>> EmailsAsync(string oppId, CancellationToken ct) => await db.Emails.Where(x => x.OpportunityId == oppId).OrderBy(x => x.Id).ToListAsync(ct);
    public async Task<CustomerEmail?> FindEmailAsync(string id, CancellationToken ct) => await db.Emails.FirstOrDefaultAsync(x => x.Id == id, ct);
    public async Task<IReadOnlyList<PolicyDocument>> PoliciesAsync(CancellationToken ct) => await db.Policies.ToListAsync(ct);
    public async Task<IReadOnlyList<Proposal>> ProposalsAsync(CancellationToken ct) => await db.Proposals.ToListAsync(ct);
    public async Task<Proposal?> FindProposalAsync(string id, CancellationToken ct) => await db.Proposals.FirstOrDefaultAsync(x => x.Id == id, ct);
    public async Task<IReadOnlyList<AuditEntry>> AuditAsync(CancellationToken ct) => await db.Audit.OrderByDescending(x => x.Id).Take(50).ToListAsync(ct);
    public void Add(object entity) => db.Add(entity);
    public Task SaveAsync(CancellationToken ct) => db.SaveChangesAsync(ct);
}
