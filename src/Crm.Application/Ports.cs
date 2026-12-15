using Crm.Domain;

namespace Crm.Application;

// PORTS. Use cases depend on these; infrastructure and the AI runtime implement them.

public interface ICrmStore
{
    Task<User?> FindUserAsync(string id, CancellationToken ct = default);
    Task<IReadOnlyList<Customer>> CustomersAsync(CancellationToken ct = default);
    Task<Customer?> FindCustomerAsync(string id, CancellationToken ct = default);
    Task<IReadOnlyList<Opportunity>> OpportunitiesAsync(CancellationToken ct = default);
    Task<Opportunity?> FindOpportunityAsync(string id, CancellationToken ct = default);
    Task<IReadOnlyList<Activity>> ActivitiesAsync(string opportunityId, CancellationToken ct = default);
    Task<IReadOnlyList<CustomerEmail>> EmailsAsync(string opportunityId, CancellationToken ct = default);
    Task<CustomerEmail?> FindEmailAsync(string id, CancellationToken ct = default);
    Task<IReadOnlyList<PolicyDocument>> PoliciesAsync(CancellationToken ct = default);
    Task<IReadOnlyList<Proposal>> ProposalsAsync(CancellationToken ct = default);
    Task<Proposal?> FindProposalAsync(string id, CancellationToken ct = default);
    Task<IReadOnlyList<AuditEntry>> AuditAsync(CancellationToken ct = default);
    void Add(object entity);
    Task SaveAsync(CancellationToken ct = default);
}

public interface IClock { DateOnly Today { get; } }
public sealed class SystemClock : IClock { public DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow); }

/// <summary>Can be a rules engine today and an LLM tomorrow. The caller does not care.</summary>
public interface IRiskAnalyzer
{
    Task<RiskAssessment> AnalyzeAsync(User user, string opportunityId, CancellationToken ct = default);
}
