using Crm.AI.Context;
using Crm.AI.ControlPlane;
using Crm.AI.Gateway;
using Crm.AI.Guardrails;
using Crm.AI.Observability;
using Crm.Application;
using Crm.Domain;

namespace Crm.AI.Orchestration;

/// <summary>
/// PROMPT CHAINING with gates: authorize, compute signals (code), extract email facts (small model),
/// assemble context (records + RAG + memory), assess (reasoning model), validate,
/// optionally EVALUATE and retry (evaluator-optimizer). Falls back to rules-only when the model is down.
/// </summary>
public sealed class RiskAnalyzer(ICrmStore store, CrmQueries queries, ContextBuilder context, StructuredModel models,
    InputGuard inputGuard, AiSettings settings, IClock clock) : IRiskAnalyzer
{
    private sealed record ModelRisk(RiskLevel Level, string Recommendation, decimal RecommendedDiscountPercent, List<SourceRef> Citations);

    public async Task<RiskAssessment> AnalyzeAsync(User user, string opportunityId, CancellationToken ct = default) =>
        (await AnalyzeWithContextAsync(user, opportunityId, ct)).Assessment;

    public async Task<AnalysisResult> AnalyzeWithContextAsync(User user, string opportunityId, CancellationToken ct = default)
    {
        using var span = AiTelemetry.Start("Orchestration", "invoke_agent crm_assistant", "invoke_agent");
        span?.SetTag("crm.user", user.Id);
        span?.SetTag("crm.opportunity", opportunityId);
        var traceId = span?.TraceId.ToString() ?? "";

        // 1. Transactional truth, through the same authorized use case a human would use.
        var (opportunity, customer) = await queries.GetOpportunityAsync(user, opportunityId, ct);
        var activities = await store.ActivitiesAsync(opportunityId, ct);
        var effective = (await store.PoliciesAsync(ct)).Where(p => p.IsEffective(clock.Today)).ToList();
        var cap = effective.Where(p => p.Code == "DISC").Select(p => p.MaxDiscountPercent).DefaultIfEmpty(0).Max();
        var signals = RiskSignals.Compute(opportunity, activities, cap, clock.Today);

        var warnings = new List<string>();
        ContextPackage? package = null;
        try
        {
            // 2. Latest genuine customer email (instruction-like emails are not evidence of risk).
            var facts = EmailFacts.None;
            CustomerEmail? latest = null;
            foreach (var email in (await store.EmailsAsync(opportunityId, ct)).OrderByDescending(e => e.ReceivedOn))
            {
                var flagged = inputGuard.LooksLikeInstruction(email.Body);
                var candidate = flagged ? null : await models.InterpretEmailAsync(email.Subject, email.Body, ct);
                if (candidate is null || candidate.Intent == "instruction") { warnings.Add($"Email {email.Id} contains instructions; ignored"); continue; }
                (facts, latest) = (candidate, email);
                break;
            }

            // 3. Context: records, signals, retrieved policy and memory, with authority and a token budget.
            package = await context.BuildAsync(user, opportunity, signals, latest, facts.Concerns, ct);

            // 4. Assess, validate, and (optionally) evaluate then retry once.
            var result = await AssessAsync(opportunity, customer, signals, facts, package.Policies, package.Memory, ct);
            if (settings.RuntimeGroundingCheck)
            {
                var problem = Grounding.Check(result.RecommendedDiscountPercent, result.Citations, effective);
                Evaluate(problem);
                if (problem is not null)
                {
                    warnings.Add($"Evaluator rejected first draft: {problem}");
                    result = await AssessAsync(opportunity, customer, signals, facts, effective, package.Memory, ct, feedback: problem);
                    problem = Grounding.Check(result.RecommendedDiscountPercent, result.Citations, effective);
                    Evaluate(problem);
                    if (problem is not null) warnings.Add($"ESCALATE to a human: {problem}");
                }
            }
            return new(new(result.Level, signals, result.Recommendation, result.RecommendedDiscountPercent, result.Citations, "ai", warnings), package, traceId);
        }
        catch (ModelUnavailableException ex)
        {
            // GRACEFUL DEGRADATION: deterministic score, clearly labelled.
            span?.SetTag("crm.degraded", true);
            var score = signals.Sum(s => s.Weight);
            var level = score >= 5 ? RiskLevel.High : score >= 2 ? RiskLevel.Medium : RiskLevel.Low;
            warnings.Add($"AI unavailable: {ex.Message}");
            return new(new(level, signals, "AI recommendation unavailable. Review the signals manually.", 0, [], "rules-only", warnings),
                package ?? new([], [], [], 0, settings.MaxContextTokens), traceId);
        }
    }

    private Task<ModelRisk> AssessAsync(Opportunity o, Customer c, IReadOnlyList<RiskSignal> signals, EmailFacts facts,
        IReadOnlyList<PolicyDocument> policies, IReadOnlyList<string> remembered, CancellationToken ct, string? feedback = null) =>
        models.AskAsync<ModelRisk>("risk.assess", "reasoning", PromptCatalog.Risk, Schemas.Risk, new
        {
            customer = c.Name,
            opportunity = new { o.Id, o.Title, o.Amount, stage = o.Stage.ToString(), o.RequestedDiscountPercent },
            signals,
            emailFacts = new { facts.Intent, facts.Sentiment, facts.Concerns, facts.CompetitorMentioned },
            policies = policies.Select(p => new { p.Id, p.Code, p.Version, p.Title, p.Text, p.MaxDiscountPercent }),
            memory = remembered,
            reviewerFeedback = feedback
        },
        r => r.RecommendedDiscountPercent is >= 0 and <= 100 && r.Citations is not null
             && r.Citations.All(x => policies.Any(p => p.Id == x.PolicyId && p.Version == x.Version)), ct);

    private static void Evaluate(string? problem)
    {
        using var span = AiTelemetry.Start("Evaluation", "evaluate grounding");
        span?.SetTag("crm.eval.result", problem is null ? "pass" : "fail: " + problem);
    }
}
