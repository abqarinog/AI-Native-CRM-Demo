using Crm.AI.Guardrails;
using Xunit;

namespace Crm.Tests;

public sealed class GroundingTests
{
    [Theory]
    [InlineData("Offer 15% on the 120,000 renewal", "DISC 15 percent; amount 120000", null)]
    [InlineData("The discount requested is 22%", "discount requested 22.0%", null)]
    [InlineData("Offer 5% now", "the maximum is 15 percent", "5")]          // substring of 15 is NOT evidence
    [InlineData("Call within 48 hours", "two business days", "48")]
    [InlineData("The deal is worth 12,000", "amount 120000", "12,000")]
    public void Numbers_must_exist_by_value(string text, string evidence, string? expected) =>
        Assert.Equal(expected, Grounding.UnsupportedNumber(text, evidence));
}
