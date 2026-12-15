using Crm.AI.Context;
using Crm.Application;

using Crm.AI.Tools;
namespace Crm.AI.Orchestration;

public sealed record EmailFacts(string Intent, string Sentiment, List<string> Concerns, bool CompetitorMentioned, List<ToolCall> ToolCalls)
{
    public static EmailFacts None => new("none", "neutral", [], false, []);
}
public sealed record AnalysisResult(RiskAssessment Assessment, ContextPackage Context, string TraceId);
public sealed record EmailResult(EmailFacts Facts, IReadOnlyList<Proposal> Proposals, string TraceId);
public sealed record WorkerReport(string Worker, string Status, string Finding);
public sealed record AccountAssessment(IReadOnlyList<WorkerReport> Workers, string Summary, string TraceId,
    IReadOnlyList<string>? NextSteps = null, string Mode = "ai");
public sealed record AssistantReply(string Route, string Answer, object? Data, string? TraceId);
public sealed record AgentStepView(int Step, string Tool, string Reason, string Observation);
public sealed record AgentResult(IReadOnlyList<AgentStepView> Steps, string Brief, string StoppedBecause, string TraceId);
