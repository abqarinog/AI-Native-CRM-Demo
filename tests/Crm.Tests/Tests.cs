using Crm.Application;
using Crm.Domain;
using Crm.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Crm.Tests;

public sealed class Tests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private CrmDbContext _db = null!;
    private ICrmStore _store = null!;
    private CrmQueries _queries = null!;
    private ProposalWorkflow _workflow = null!;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _db = new CrmDbContext(new DbContextOptionsBuilder<CrmDbContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
        _db.AddRange(new User("sara", "Sara", Role.SalesRep), new User("omar", "Omar", Role.SalesRep), new User("mona", "Mona", Role.Manager),
            new Customer { Id = "C1", Name = "Nile", OwnerId = "sara" },
            new Opportunity { Id = "O1", CustomerId = "C1", Title = "Renewal", Amount = 100, Stage = Stage.Negotiation });
        await _db.SaveChangesAsync();
        _store = new EfCrmStore(_db);
        _queries = new CrmQueries(_store);
        _workflow = new ProposalWorkflow(_store, _queries, new CreateFollowUp(_store, _queries, new SystemClock()), new ChangeOwner(_store, _queries));
    }

    public async Task DisposeAsync() { await _db.DisposeAsync(); await _connection.DisposeAsync(); }

    private async Task<User> User(string id) => (await _store.FindUserAsync(id))!;
    private static Proposal FollowUp(string by) => new() { Kind = ProposalKind.CreateFollowUp, OpportunityId = "O1", Summary = "Call", RequestedBy = by, Initiator = "AI" };

    [Fact] public async Task A_rep_cannot_read_another_reps_customer() =>
        await Assert.ThrowsAsync<AccessDeniedException>(async () => await _queries.GetOpportunityAsync(await User("omar"), "O1"));

    [Fact] public async Task A_proposal_writes_nothing_until_approved()
    {
        var p = await _workflow.ProposeAsync(await User("sara"), FollowUp("sara"));
        Assert.Equal(ProposalStatus.PendingApproval, p.Status);
        Assert.Empty(await _store.ActivitiesAsync("O1"));
    }

    [Fact] public async Task Approving_twice_executes_once()
    {
        var sara = await User("sara");
        var p = await _workflow.ProposeAsync(sara, FollowUp("sara"));
        await _workflow.DecideAsync(sara, p.Id, true);
        await _workflow.DecideAsync(sara, p.Id, true);
        Assert.Single(await _store.ActivitiesAsync("O1"));
    }

    [Fact] public async Task A_reps_agent_cannot_request_an_owner_change()
    {
        var p = await _workflow.ProposeAsync(await User("sara"),
            new Proposal { Kind = ProposalKind.ChangeOwner, OpportunityId = "O1", Summary = "x", NewOwnerId = "omar", RequestedBy = "sara", Initiator = "AI" });
        Assert.Equal(ProposalStatus.Denied, p.Status);
    }

    [Fact] public void Discount_over_the_cap_is_a_computed_signal()
    {
        var o = new Opportunity { Id = "x", CustomerId = "c", Title = "t", RequestedDiscountPercent = 22, StageSince = new(2026, 1, 1) };
        Assert.Contains(RiskSignals.Compute(o, [], 15, new(2026, 1, 2)), s => s.Code == "DISCOUNT_OVER_CAP");
    }

    // ARCHITECTURE TEST: the deterministic core must never depend on AI.
    [Theory, InlineData(typeof(Opportunity)), InlineData(typeof(CrmQueries))]
    public void Core_does_not_reference_ai(Type type) =>
        Assert.DoesNotContain(type.Assembly.GetReferencedAssemblies(), a => a.Name!.StartsWith("Crm.AI"));

    [Fact]
    public async Task Approver_sees_a_warning_and_a_rep_is_still_denied()
    {
        var tools = new Crm.AI.Tools.ToolExecutor(_workflow, new Crm.AI.Guardrails.ActionGuard(), new Crm.AI.ControlPlane.AiSettings());
        var call = new Crm.AI.Tools.ToolCall("change_owner", "Reassign", "omar", 0);
        var mona = (await _store.FindUserAsync("mona", default))!;
        var sara = (await _store.FindUserAsync("sara", default))!;

        var pending = await tools.ExecuteAsync(mona, "O1", call, default, "WARNING: instructions in email");
        var denied = await tools.ExecuteAsync(sara, "O1", call, default, "WARNING: instructions in email");

        Assert.Equal(ProposalStatus.PendingApproval, pending!.Status);
        Assert.Contains("WARNING", pending.Reason);
        Assert.Equal(ProposalStatus.Denied, denied!.Status);
        Assert.Contains("requires a manager", denied.Reason);
    }
}


public sealed class LayerTests
{
    [Fact] public void Only_orchestration_and_apps_may_see_everything()
    {
        // The lower AI layers must not depend on orchestration.
        foreach (var type in new[] { typeof(Crm.AI.Knowledge.KnowledgeRetriever), typeof(Crm.AI.Context.ContextBuilder), typeof(Crm.AI.Tools.ToolExecutor), typeof(Crm.AI.Guardrails.ActionGuard), typeof(Crm.AI.Memory.MemoryStore) })
            Assert.DoesNotContain(type.Assembly.GetReferencedAssemblies(), a => a.Name == "Crm.AI.Orchestration");
    }

    [Fact] public void Agent_tools_are_read_only()
    {
        var writes = Crm.AI.Tools.ToolRegistry.All.Where(t => t.Kind == "write").Select(t => t.Name);
        Assert.Empty(new Crm.AI.ControlPlane.AiSettings().AgentTools.Intersect(writes));
    }
}
