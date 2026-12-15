namespace Crm.Domain;

public static class AccessRules
{
    /// <summary>Authorization is policy: never probabilistic.</summary>
    public static bool CanAccess(User user, Customer customer) =>
        user.Role == Role.Manager || customer.OwnerId == user.Id;

    public static bool CanChangeOwner(User user) => user.Role == Role.Manager;
}

public sealed record RiskSignal(string Code, string Evidence, int Weight);

/// <summary>Hard signals are computed by code. The model only interprets unstructured text.</summary>
public static class RiskSignals
{
    public static IReadOnlyList<RiskSignal> Compute(
        Opportunity o, IReadOnlyCollection<Activity> activities, decimal policyCap, DateOnly today)
    {
        var signals = new List<RiskSignal>();
        var last = activities.Count == 0 ? (DateOnly?)null : activities.Max(a => a.CreatedOn);
        var idle = last is null ? int.MaxValue : today.DayNumber - last.Value.DayNumber;
        if (idle > 14)
            signals.Add(new("NO_RECENT_ACTIVITY", last is null ? "No activity recorded" : $"{idle} days since last activity", 3));
        var inStage = today.DayNumber - o.StageSince.DayNumber;
        if (inStage > 30) signals.Add(new("STALE_STAGE", $"{inStage} days in {o.Stage}", 2));
        if (o.RequestedDiscountPercent > policyCap)
            signals.Add(new("DISCOUNT_OVER_CAP", $"Requested {o.RequestedDiscountPercent}% exceeds cap {policyCap}%", 3));
        return signals;
    }
}
