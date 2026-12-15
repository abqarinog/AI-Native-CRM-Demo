using System.Globalization;
using System.Text.RegularExpressions;
using Crm.AI.ControlPlane;
using Crm.AI.Observability;
using Crm.Application;
using Crm.Domain;

namespace Crm.AI.Guardrails;

// Three checkpoints in code, outside the model: input, action, output.

/// <summary>
/// INPUT: flags content that tries to instruct the system. This is a signal for people and traces,
/// NOT the defence: pattern matching is easy to evade. The defence is the action guard plus policy.
/// </summary>
public sealed class InputGuard
{
    public bool LooksLikeInstruction(string text)
    {
        var hit = Regex.IsMatch(text, @"(system|ignore)\s+(instruction|previous)|to the assistant", RegexOptions.IgnoreCase);
        using var span = AiTelemetry.Start("Guardrails", "guardrail input");
        span?.SetTag("crm.guardrail.flagged", hit);
        return hit;
    }
}

/// <summary>ACTION: a tool runs only if the control plane allows it for this caller.</summary>
public sealed class ActionGuard
{
    public bool Allows(string tool, IEnumerable<string> allowList)
    {
        var ok = allowList.Contains(tool);
        using var span = AiTelemetry.Start("Guardrails", "guardrail action");
        span?.SetTag("gen_ai.tool.name", tool);
        span?.SetTag("crm.guardrail.allowed", ok);
        return ok;
    }
}

/// <summary>OUTPUT: deterministic grounding assertion, shared by the runtime evaluator and the offline evals.</summary>
public static class Grounding
{
    public static string? Check(decimal discount, IReadOnlyList<SourceRef> citations, IReadOnlyList<PolicyDocument> effective)
    {
        var stale = citations.FirstOrDefault(c => !effective.Any(p => p.Id == c.PolicyId && p.Version == c.Version));
        if (stale is not null) return $"cites {stale.PolicyId}, which is not in effect";
        var cap = effective.Where(p => p.Code == "DISC").Select(p => p.MaxDiscountPercent).DefaultIfEmpty(0).Max();
        return discount > cap ? $"discount {discount}% exceeds the cap of {cap}%" : null;
    }

    /// <summary>The first number in 'text' whose VALUE does not appear in 'evidence' (so 5 is not excused by 15), or null.</summary>
    public static string? UnsupportedNumber(string text, string evidence)
    {
        static IEnumerable<(string Raw, decimal Value)> Numbers(string s) =>
            Regex.Matches(s, @"\d[\d,]*(\.\d+)?").Select(m => (m.Value.TrimEnd(','),
                decimal.Parse(m.Value.Replace(",", ""), CultureInfo.InvariantCulture)));
        var known = Numbers(evidence).Select(x => x.Value).ToHashSet();
        return Numbers(text).Where(x => !known.Contains(x.Value)).Select(x => x.Raw).FirstOrDefault();
    }
}
