using Crm.Domain;

namespace Crm.Application;

public sealed class AccessDeniedException(string message) : Exception(message);
public sealed class NotFoundException(string message) : Exception(message);

/// <summary>Every read of customer data goes through here, for humans and for AI alike.</summary>
public sealed class CrmQueries(ICrmStore store)
{
    public async Task<(Opportunity Opportunity, Customer Customer)> GetOpportunityAsync(
        User user, string id, CancellationToken ct = default)
    {
        var o = await store.FindOpportunityAsync(id, ct) ?? throw new NotFoundException($"Opportunity {id} not found");
        var c = await store.FindCustomerAsync(o.CustomerId, ct) ?? throw new NotFoundException("Customer not found");
        if (!AccessRules.CanAccess(user, c)) throw new AccessDeniedException($"{user.Name} cannot access {c.Name}");
        return (o, c);
    }

    public async Task<IReadOnlyList<(Opportunity Opportunity, Customer Customer)>> ListOpportunitiesAsync(
        User user, CancellationToken ct = default)
    {
        var customers = (await store.CustomersAsync(ct)).Where(c => AccessRules.CanAccess(user, c)).ToDictionary(c => c.Id);
        return (await store.OpportunitiesAsync(ct)).Where(o => customers.ContainsKey(o.CustomerId))
            .Select(o => (o, customers[o.CustomerId])).ToList();
    }

    /// <summary>Exact aggregation: plain code. A model would add error, not value.</summary>
    public async Task<decimal> PipelineTotalAsync(User user, CancellationToken ct = default) =>
        (await ListOpportunitiesAsync(user, ct)).Where(x => x.Opportunity.IsOpen).Sum(x => x.Opportunity.Amount);
}

/// <summary>ONE use case, TWO front doors: the REST API and the AI tool both end here.</summary>
public sealed class CreateFollowUp(ICrmStore store, CrmQueries queries, IClock clock)
{
    public async Task<Activity> ExecuteAsync(
        User user, string opportunityId, string subject, int dueInDays, string initiator, CancellationToken ct = default)
    {
        var (o, _) = await queries.GetOpportunityAsync(user, opportunityId, ct);
        if (!o.IsOpen) throw new InvalidOperationException("Cannot add a follow-up to a closed opportunity");
        if (string.IsNullOrWhiteSpace(subject) || subject.Length > 200)
            throw new ArgumentException("Subject must be 1-200 characters");
        if (dueInDays is < 0 or > 90) throw new ArgumentException("Due date must be within 90 days");

        var activity = new Activity
        {
            OpportunityId = o.Id, Type = "FollowUp", Subject = subject,
            CreatedOn = clock.Today, DueOn = clock.Today.AddDays(dueInDays), CreatedBy = user.Id
        };
        store.Add(activity);
        store.Add(new AuditEntry { Action = "CreateFollowUp", UserId = user.Id, Initiator = initiator, Outcome = "Executed", Detail = $"{o.Id}: {subject}" });
        await store.SaveAsync(ct);
        return activity;
    }
}

public sealed class ChangeOwner(ICrmStore store, CrmQueries queries)
{
    public async Task ExecuteAsync(User user, string opportunityId, string newOwnerId, string initiator, CancellationToken ct = default)
    {
        if (!AccessRules.CanChangeOwner(user)) throw new AccessDeniedException("Only a manager can change ownership");
        var (_, customer) = await queries.GetOpportunityAsync(user, opportunityId, ct);
        _ = await store.FindUserAsync(newOwnerId, ct) ?? throw new NotFoundException($"User {newOwnerId} not found");
        customer.OwnerId = newOwnerId;
        store.Add(new AuditEntry { Action = "ChangeOwner", UserId = user.Id, Initiator = initiator, Outcome = "Executed", Detail = $"{customer.Id} -> {newOwnerId}" });
        await store.SaveAsync(ct);
    }
}

/// <summary>Human-in-the-loop: AI proposes, a human approves, deterministic code executes.</summary>
public sealed class ProposalWorkflow(ICrmStore store, CrmQueries queries, CreateFollowUp createFollowUp, ChangeOwner changeOwner)
{
    public async Task<Proposal> ProposeAsync(User user, Proposal proposal, CancellationToken ct = default)
    {
        // POLICY ENFORCEMENT before anything is queued. Prompts are not a security boundary.
        string? denial = null;
        try
        {
            await queries.GetOpportunityAsync(user, proposal.OpportunityId, ct);
            if (proposal.Kind == ProposalKind.ChangeOwner && !AccessRules.CanChangeOwner(user))
                denial = "Ownership change requires a manager; it cannot be requested by this user's agent";
        }
        catch (AccessDeniedException ex) { denial = ex.Message; }

        if (denial is not null) { proposal.Status = ProposalStatus.Denied; proposal.Reason = denial; }
        store.Add(proposal);
        store.Add(new AuditEntry
        {
            Action = $"Propose{proposal.Kind}", UserId = user.Id, Initiator = proposal.Initiator,
            Outcome = proposal.Status.ToString(), Detail = denial ?? proposal.Summary
        });
        await store.SaveAsync(ct);
        return proposal;
    }

    public async Task<IReadOnlyList<Proposal>> ListAsync(User user, CancellationToken ct = default)
    {
        var visible = (await queries.ListOpportunitiesAsync(user, ct)).Select(x => x.Opportunity.Id).ToHashSet();
        return (await store.ProposalsAsync(ct))
            .Where(p => user.Role == Role.Manager || p.RequestedBy == user.Id || visible.Contains(p.OpportunityId))
            .OrderByDescending(p => p.CreatedAt).ToList();
    }

    public async Task<Proposal> DecideAsync(User approver, string proposalId, bool approve, CancellationToken ct = default)
    {
        var p = await store.FindProposalAsync(proposalId, ct) ?? throw new NotFoundException("Proposal not found");
        await queries.GetOpportunityAsync(approver, p.OpportunityId, ct);
        if (p.Kind == ProposalKind.ChangeOwner && !AccessRules.CanChangeOwner(approver))
            throw new AccessDeniedException("Only a manager can approve an ownership change");
        if (p.Status != ProposalStatus.PendingApproval) return p;   // idempotent: a second click changes nothing

        // Claim the proposal first, so a concurrent approval cannot execute it twice.
        p.Status = approve ? ProposalStatus.Executed : ProposalStatus.Rejected;
        p.DecidedBy = approver.Id;
        if (!approve)
        {
            store.Add(new AuditEntry { Action = $"Reject{p.Kind}", UserId = approver.Id, Initiator = "Human", Outcome = "Rejected", Detail = p.Summary });
            await store.SaveAsync(ct);
        }
        else if (p.Kind == ProposalKind.CreateFollowUp)
            // The use case saves the claim and the activity in one transaction.
            await createFollowUp.ExecuteAsync(approver, p.OpportunityId, p.Summary, p.DueInDays, $"{p.Initiator}, approved by {approver.Id}", ct);
        else
            await changeOwner.ExecuteAsync(approver, p.OpportunityId, p.NewOwnerId!, $"{p.Initiator}, approved by {approver.Id}", ct);
        return p;
    }
}
