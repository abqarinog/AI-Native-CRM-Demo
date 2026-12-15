namespace Crm.Application;

// STRUCTURED OUTPUT CONTRACTS at the model boundary: enums and ids, not free text.

public enum RiskLevel { Low, Medium, High }

public sealed record SourceRef(string PolicyId, int Version);

public sealed record RiskAssessment(
    RiskLevel Level,
    IReadOnlyList<Domain.RiskSignal> Signals,      // each signal carries evidence
    string Recommendation,
    decimal RecommendedDiscountPercent,
    IReadOnlyList<SourceRef> Citations,            // policy id + version
    string Mode = "ai",                            // "ai" or "rules-only" (degraded)
    IReadOnlyList<string>? Warnings = null);

// Durable workflow state: it survives restarts while waiting for a human.
public enum ProposalKind { CreateFollowUp, ChangeOwner }
public enum ProposalStatus { PendingApproval, Executed, Rejected, Denied }

public sealed class Proposal
{
    public string Id { get; init; } = Guid.NewGuid().ToString("n")[..8];
    public ProposalKind Kind { get; init; }
    public ProposalStatus Status { get; set; } = ProposalStatus.PendingApproval;
    public required string OpportunityId { get; init; }
    public required string Summary { get; init; }
    public string? NewOwnerId { get; init; }
    public int DueInDays { get; init; }
    public required string RequestedBy { get; init; }
    public required string Initiator { get; init; }       // "AI" or "Human"
    public string? DecidedBy { get; set; }
    public string? Reason { get; set; }
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
}

public sealed class AuditEntry
{
    public int Id { get; set; }
    public DateTime At { get; init; } = DateTime.UtcNow;
    public required string Action { get; init; }
    public required string UserId { get; init; }
    public required string Initiator { get; init; }
    public required string Outcome { get; init; }
    public required string Detail { get; init; }
}
