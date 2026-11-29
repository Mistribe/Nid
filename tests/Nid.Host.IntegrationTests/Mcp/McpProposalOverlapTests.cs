using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Nid.Core.Application;
using Nid.Core.Contracts;
using Nid.Platform.Contracts;
using Nid.TestSupport;
using NodaTime;

namespace Nid.Host.IntegrationTests.Mcp;

/// <summary>#855: two adults' agents propose on the same resource; who approves second is told, then confirms.</summary>
public class McpProposalOverlapTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string Proposals = ProposalKindHelpers.Proposals;

    /// <summary>The harness's clock stands still; here an approval comes after the proposal it follows.</summary>
    private sealed class TickingClock : IClock
    {
        private long ticks;
        public Instant GetCurrentInstant() => Instant.FromUtc(2025, 10, 15, 9, 0).PlusTicks(1000 * Interlocked.Increment(ref ticks));
    }

    private Task<NidApp> StartAsync() => NidApp.StartAsync(fixture, services => services.AddSingleton<IClock>(new TickingClock()));

    private static async Task<Guid> ProposeAsync(NidApp app, PersonId person, string tool, object args)
    {
        await using var client = await McpHarness.ClientAsync(app, (await TokenApi.CreateAsync(app, person, TokenPresets.Propose)).Secret);
        var result = await client.CallToolAsync(tool, JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(args))!);
        Assert.False(result.IsError == true, McpHarness.TextOf(result));
        return JsonDocument.Parse(McpHarness.TextOf(result)).RootElement.GetProperty("proposal").GetProperty("id").GetGuid();
    }

    private static Task<Guid> InsuranceAsync(NidApp app, PersonId person, ItemId subscription, string policy)
        => ProposeAsync(app, person, "propose_set_insurance",
            new { id = subscription.Value, body = new { kind = "home", policyNumber = policy, guarantees = new[] { new { label = "Fire" } } } });

    private static Task<ItemId> JointSubscriptionAsync(NidApp app)
        => app.NewOwnedSubscriptionAsync("Home insurance", Visibility.Shared, (app.AdultA, 5_000), (app.AdultB, 5_000));

    private static async Task<JsonElement> DetailAsync(NidApp app, PersonId person, Guid proposal)
        => JsonDocument.Parse(await app.GetRawAsync(person, $"{Proposals}/{proposal}")).RootElement;

    private static async Task<(Guid Id, string? Status)[]> OverlapsAsync(NidApp app, PersonId person, Guid proposal)
        => [.. (await DetailAsync(app, person, proposal)).GetProperty("overlaps").EnumerateArray()
            .Select(o => (o.GetProperty("id").GetGuid(), o.GetProperty("status").GetString()))];

    private static async Task<(HttpStatusCode Status, string? Code)> ApproveAsync(NidApp app, PersonId person, Guid proposal, params Guid[] acknowledged)
    {
        var version = (await DetailAsync(app, person, proposal)).GetProperty("proposal").GetProperty("version").GetUInt32();
        var response = await app.RawAsync(person, HttpMethod.Post, $"{Proposals}/{proposal}/approve", new { version, acknowledged });
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        return (response.StatusCode, body.TryGetProperty("code", out var code) ? code.GetString() : null);
    }

    private static async Task<string?> PolicyAsync(NidApp app, ItemId subscription)
        => JsonDocument.Parse(await app.GetRawAsync(app.AdultA, $"/api/v1/subscriptions/{subscription.Value}")).RootElement
            .GetProperty("insurance").GetProperty("policyNumber").GetString();

    [Fact]
    public async Task The_second_adult_is_told_and_confirms()
    {
        await using var app = await StartAsync();
        var subscription = await JointSubscriptionAsync(app);
        var alice = await InsuranceAsync(app, app.AdultA, subscription, "POL-A");
        var bob = await InsuranceAsync(app, app.AdultB, subscription, "POL-B");

        Assert.Equal([(bob, "pending")], await OverlapsAsync(app, app.AdultA, alice));
        Assert.Equal((HttpStatusCode.OK, null), await ApproveAsync(app, app.AdultA, alice)); // a pending one asks nothing

        var detail = await DetailAsync(app, app.AdultB, bob);
        var overlap = Assert.Single(detail.GetProperty("overlaps").EnumerateArray());
        Assert.Equal((alice, "subscriptions.set_insurance", "approved", app.AdultA.Value),
            (overlap.GetProperty("id").GetGuid(), overlap.GetProperty("kind").GetString(), overlap.GetProperty("status").GetString(), overlap.GetProperty("decidedByPersonId").GetGuid()));

        Assert.Equal((HttpStatusCode.Conflict, ProposalCodes.Overlap), await ApproveAsync(app, app.AdultB, bob));
        var refused = (await DetailAsync(app, app.AdultB, bob)).GetProperty("proposal");
        Assert.Equal(("pending", 0), (refused.GetProperty("status").GetString(), refused.GetProperty("warnings").GetArrayLength()));
        Assert.Equal("POL-A", await PolicyAsync(app, subscription));

        Assert.Equal((HttpStatusCode.OK, null), await ApproveAsync(app, app.AdultB, bob, alice));
        Assert.Equal("POL-B", await PolicyAsync(app, subscription));
        Assert.Empty(await OverlapsAsync(app, app.AdultB, bob)); // decided: nothing left to confirm
    }

    [Fact]
    public async Task Of_two_simultaneous_approvals_one_must_confirm()
    {
        await using var app = await StartAsync();
        var subscription = await JointSubscriptionAsync(app);
        var alice = await InsuranceAsync(app, app.AdultA, subscription, "POL-A");
        var bob = await InsuranceAsync(app, app.AdultB, subscription, "POL-B");

        var answers = await Task.WhenAll(ApproveAsync(app, app.AdultA, alice), ApproveAsync(app, app.AdultB, bob));

        Assert.Single(answers, a => a.Status == HttpStatusCode.OK);
        Assert.Single(answers, a => a == (HttpStatusCode.Conflict, ProposalCodes.Overlap));
    }

    [Fact]
    public async Task One_submitter_s_proposals_and_a_job_s_never_overlap()
    {
        await using var app = await StartAsync();
        var subscription = await JointSubscriptionAsync(app);
        var first = await InsuranceAsync(app, app.AdultA, subscription, "POL-1");
        var second = await InsuranceAsync(app, app.AdultA, subscription, "POL-2");
        await using (var scope = app.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<IActorAccessor>().Current = Actor.System;
            await scope.ServiceProvider.GetRequiredService<IProposalStore>().SubmitAsync(new NewProposal("subscriptions", "subscriptions.change_price",
                subscription, app.AdultB, "2025-09-30", JsonSerializer.SerializeToElement(new { chargedOn = "2025-09-30" }), 1, [], "job", null, null), TestContext.Current.CancellationToken);
        }

        Assert.Empty(await OverlapsAsync(app, app.AdultA, first));
        Assert.Equal((HttpStatusCode.OK, null), await ApproveAsync(app, app.AdultA, first));
        Assert.Empty(await OverlapsAsync(app, app.AdultA, second));
        Assert.Equal((HttpStatusCode.OK, null), await ApproveAsync(app, app.AdultA, second));
    }

    [Fact]
    public async Task A_proposal_made_after_the_approval_does_not_overlap_it()
    {
        await using var app = await StartAsync();
        var subscription = await JointSubscriptionAsync(app);
        var alice = await InsuranceAsync(app, app.AdultA, subscription, "POL-A");
        Assert.Equal((HttpStatusCode.OK, null), await ApproveAsync(app, app.AdultA, alice));

        var bob = await InsuranceAsync(app, app.AdultB, subscription, "POL-B");

        Assert.Empty(await OverlapsAsync(app, app.AdultB, bob));
        Assert.Equal((HttpStatusCode.OK, null), await ApproveAsync(app, app.AdultB, bob));
    }

    /// <summary>The route's conflict stays one: 409 and its code, not a 422.</summary>
    [Fact]
    public async Task A_stale_version_answers_the_route_s_conflict()
    {
        await using var app = await StartAsync();
        var goal = await app.NewGoalAsync("Voyage", app.AdultA, owners: [(app.AdultA, 5_000), (app.AdultB, 5_000)]);
        var version = JsonDocument.Parse(await app.GetRawAsync(app.AdultA, $"/api/v1/goals/{goal.Value}")).RootElement.GetProperty("version").GetUInt32();
        Task<Guid> EditAsync(PersonId person, string name)
            => ProposeAsync(app, person, "propose_edit_goal", new { id = goal.Value, body = new { name, targetAmount = "10000", version } });
        var alice = await EditAsync(app.AdultA, "Vacances");
        var bob = await EditAsync(app.AdultB, "Grand voyage");
        Assert.Equal((HttpStatusCode.OK, null), await ApproveAsync(app, app.AdultA, alice));

        Assert.Equal((HttpStatusCode.Conflict, "goals.conflict"), await ApproveAsync(app, app.AdultB, bob, alice));
    }

    /// <summary>Without a target, the payload's id is the resource.</summary>
    [Fact]
    public async Task Two_proposals_on_the_same_person_overlap()
    {
        await using var app = await StartAsync();
        Task<Guid> RetireAsync(PersonId person, int age)
            => ProposeAsync(app, person, "propose_set_retirement", new { id = app.AdultA.Value, body = new { birthDate = "1984-05-20", retirementAge = age } });
        var alice = await RetireAsync(app.AdultA, 62);
        var bob = await RetireAsync(app.AdultB, 64);

        Assert.Empty(await OverlapsAsync(app, app.AdultA, alice)); // Bob's pending one is his alone
        Assert.Equal((HttpStatusCode.OK, null), await ApproveAsync(app, app.AdultA, alice));

        Assert.Equal([(alice, "approved")], await OverlapsAsync(app, app.AdultB, bob));
        Assert.Equal((HttpStatusCode.Conflict, ProposalCodes.Overlap), await ApproveAsync(app, app.AdultB, bob));
        Assert.Equal((HttpStatusCode.OK, null), await ApproveAsync(app, app.AdultB, bob, alice));
    }

    /// <summary>Decision N: another adult's pending assistant proposal does not exist for its reader, until it is approved.</summary>
    [Fact]
    public async Task A_pending_assistant_proposal_stays_its_author_s()
    {
        await using var app = await StartAsync();
        var envelope = await McpSeed.JointEnvelopeAsync(app);
        async Task<Guid> ValueAsync(Actor actor, string amount)
        {
            var submitted = await app.InvokeAsync(actor, new SubmitProposalCommand("investments.record_valuation", new ItemId(envelope),
                JsonSerializer.SerializeToElement(new { asOf = "2025-02-28", amount = new { amount, currency = "EUR" } }), null), TestContext.Current.CancellationToken);
            return ((SubmittedProposal)submitted.Response!).Proposal!.Id;
        }
        var alice = await ValueAsync(Actor.Assistant(app.AdultA), "1200.00");
        var bob = await ValueAsync(Actor.Assistant(app.AdultB), "1300.00");

        Assert.Empty(await OverlapsAsync(app, app.AdultB, bob));
        Assert.Equal((HttpStatusCode.OK, null), await ApproveAsync(app, app.AdultA, alice));
        Assert.Equal([(alice, "approved")], await OverlapsAsync(app, app.AdultB, bob));
    }

    /// <summary>A token never decides: it is not shown what only a decision needs.</summary>
    [Fact]
    public async Task A_token_sees_no_overlap()
    {
        await using var app = await StartAsync();
        var subscription = await JointSubscriptionAsync(app);
        var alice = await InsuranceAsync(app, app.AdultA, subscription, "POL-A");
        await InsuranceAsync(app, app.AdultB, subscription, "POL-B");
        var read = await TokenApi.CreateAsync(app, app.AdultA, TokenPresets.Read);

        var detail = await (await app.BearerAsync(read.Secret, HttpMethod.Get, $"{Proposals}/{alice}")).Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);

        Assert.Equal(0, detail.GetProperty("overlaps").GetArrayLength());
    }
}
