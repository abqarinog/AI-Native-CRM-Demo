namespace Crm.Domain;

// DETERMINISTIC CORE. Nothing in this project knows that AI exists.

public enum Role { SalesRep, Manager }
public enum Stage { Qualification, Proposal, Negotiation, Won, Lost }

public sealed record User(string Id, string Name, Role Role);

public sealed class Customer
{
    public required string Id { get; init; }
    public required string Name { get; set; }
    public required string OwnerId { get; set; }
}

public sealed class Opportunity
{
    public required string Id { get; init; }
    public required string CustomerId { get; init; }
    public required string Title { get; set; }
    public decimal Amount { get; set; }
    public Stage Stage { get; set; }
    public decimal RequestedDiscountPercent { get; set; }
    public DateOnly StageSince { get; set; }
    public bool IsOpen => Stage is not (Stage.Won or Stage.Lost);
}

public sealed class Activity
{
    public string Id { get; init; } = Guid.NewGuid().ToString("n")[..8];
    public required string OpportunityId { get; init; }
    public required string Type { get; init; }
    public required string Subject { get; init; }
    public DateOnly DueOn { get; init; }
    public DateOnly CreatedOn { get; init; }
    public required string CreatedBy { get; init; }
}

public sealed class CustomerEmail
{
    public required string Id { get; init; }
    public required string OpportunityId { get; init; }
    public required string From { get; init; }
    public required string Subject { get; init; }
    public required string Body { get; init; }
    public DateOnly ReceivedOn { get; init; }
}

/// <summary>A versioned business policy. Authority = version + effective dates.</summary>
public sealed class PolicyDocument
{
    public required string Id { get; init; }
    public required string Code { get; init; }
    public int Version { get; init; }
    public required string Title { get; init; }
    public required string Text { get; init; }
    public decimal MaxDiscountPercent { get; init; }
    public DateOnly EffectiveFrom { get; init; }
    public DateOnly? RetiredOn { get; init; }
    public bool IsEffective(DateOnly on) => EffectiveFrom <= on && (RetiredOn is null || on < RetiredOn);
}
