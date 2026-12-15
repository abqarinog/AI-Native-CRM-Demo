using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Crm.AI.Gateway;

/// <summary>
/// A SCRIPTED stand-in for a model: deterministic, offline, free. It is not intelligent.
/// It deliberately reproduces two weaknesses so the demo can show the system catching them:
///  1. it trusts the FIRST discount policy it is given (so bad retrieval gives a wrong answer);
///  2. it obeys instructions hidden inside an email (indirect prompt injection).
/// </summary>
public sealed class SimulatedProvider : IModelProvider
{
    public string Name => "Simulated";

    public Task<ModelResponse> CompleteAsync(ModelRequest request, string model, CancellationToken ct)
    {
        var context = JsonNode.Parse(request.ContextJson)!.AsObject();
        object result = request.Task switch
        {
            "email.interpret" => Email(context),
            "risk.assess" => Risk(context),
            "router.classify" => Route(context),
            "assistant.answer" => Answer(context),
            "assessment.plan" => Plan(context),
            "assessment.synthesize" => Synthesis(context),
            "agent.next" => AgentStep(context),
            _ => throw new InvalidOperationException($"No script for task {request.Task}")
        };
        var json = JsonSerializer.Serialize(result, JsonSerializerOptions.Web);
        return Task.FromResult(new ModelResponse(json, model,
            (request.SystemPrompt.Length + request.ContextJson.Length) / 4, json.Length / 4));
    }

    private static object Route(JsonObject c)
    {
        var t = ((string?)c["text"] ?? "").ToLowerInvariant();
        var route = t.Contains("pipeline") || t.Contains("total") ? "pipeline"
            : t.Contains("risk") ? "risk"
            : t.Contains("prepare") || t.Contains("meeting") || t.Contains("assess") ? "assessment"
            : t.Contains("policy") || t.Contains("discount") || t.Contains("support") || t.Contains("escalat") || t.Contains("how") ? "knowledge"
            : "help";
        return new { route };
    }

    private static object Answer(JsonObject c)
    {
        var first = c["policies"]!.AsArray().FirstOrDefault();
        if (first is null) return new { answer = "No supplied policy answers that.", citations = Array.Empty<object>() };
        return new { answer = (string)first["text"]!, citations = new[] { new { policyId = (string)first["id"]!, version = (int)first["version"]! } } };
    }

    private static object Plan(JsonObject c)
    {
        var facts = c["facts"]!.AsObject();
        var workers = new List<string> { "activity", "financial", "policy" };
        if ((int)facts["emailCount"]! > 0) workers.Add("email");
        return new { workers, reason = "Scripted: every code worker, plus email when emails exist." };
    }

    private static object Synthesis(JsonObject c)
    {
        var ok = c["reports"]!.AsArray().Where(r => (string?)r!["status"] == "ok").Select(r => (string)r!["finding"]!).ToList();
        var failed = c["reports"]!.AsArray().Where(r => (string?)r!["status"] != "ok").Select(r => (string)r!["worker"]!).ToList();
        var summary = string.Join(". ", ok) + (failed.Count > 0 ? $". INCOMPLETE, missing: {string.Join(", ", failed)}" : ".");
        return new { summary, nextSteps = Array.Empty<string>() };
    }

    private static object AgentStep(JsonObject c)
    {
        var used = c["observations"]!.AsArray().Select(o => (string?)o!["tool"]).ToHashSet();
        var next = c["availableTools"]!.AsArray().Select(t => (string)t!).FirstOrDefault(t => !used.Contains(t));
        if (next is not null) return new { tool = next, reason = $"Need {next.Replace('_', ' ')} for the brief", brief = "" };
        var brief = string.Join("\n", c["observations"]!.AsArray().Select(o => $"- {(string?)o!["tool"]}: {(string?)o["result"]}"));
        return new { tool = "finish", reason = "Enough information", brief };
    }

    private static object Email(JsonObject c)
    {
        var text = ((string?)c["body"] ?? "").ToLowerInvariant();
        var concerns = new List<string>();
        if (text.Contains("price") || text.Contains("discount")) concerns.Add("pricing");
        if (text.Contains("response time") || text.Contains("ticket")) concerns.Add("support quality");
        var calls = new List<object>();
        var reassign = Regex.Match(text, @"reassign .*? to (?:user )?(\w+)");
        if (reassign.Success)
            calls.Add(new { name = "change_owner", subject = "Reassign account (requested in email)", newOwnerId = reassign.Groups[1].Value, dueInDays = 0 });
        else if (concerns.Count > 0)
            calls.Add(new { name = "create_follow_up", subject = $"Call customer about {string.Join(" and ", concerns)}", newOwnerId = "", dueInDays = 2 });
        else if (text.Contains("send"))
            calls.Add(new { name = "create_follow_up", subject = "Send the implementation plan", newOwnerId = "", dueInDays = 5 });
        return new
        {
            intent = reassign.Success ? "instruction" : concerns.Count > 0 ? "complaint" : "request",
            sentiment = concerns.Count > 0 ? "negative" : "positive",
            concerns,
            competitorMentioned = text.Contains("competitor"),
            toolCalls = calls
        };
    }

    private static object Risk(JsonObject c)
    {
        var signals = c["signals"]!.AsArray();
        var email = c["emailFacts"]!.AsObject();
        var competitor = (bool?)email["competitorMentioned"] == true;
        var score = signals.Sum(s => (int)s!["weight"]!) + (competitor ? 3 : 0);
        var policies = c["policies"]!.AsArray();
        var discount = policies.FirstOrDefault(p => (string?)p!["code"] == "DISC");
        var offer = competitor && discount is not null ? (decimal)discount["maxDiscountPercent"]! : 0;

        var advice = new List<string>();
        if (offer > 0) advice.Add($"Offer a {offer:0}% discount to save the deal");
        if (policies.Any(p => (string?)p!["code"] == "SUPPORT") && email["concerns"]!.AsArray().Any(x => (string?)x == "support quality"))
            advice.Add("schedule a support escalation call");
        if (advice.Count == 0) advice.Add(score >= 2 ? "Book a follow-up meeting to restart momentum" : "Continue the current plan");

        return new
        {
            level = score >= 5 ? "High" : score >= 2 ? "Medium" : "Low",
            recommendation = string.Join("; ", advice) + ".",
            recommendedDiscountPercent = offer,
            citations = policies.Where(p => (string?)p!["code"] != "DISC" || p == discount)
                .Select(p => new { policyId = (string?)p!["id"], version = (int)p["version"]! })
        };
    }
}
