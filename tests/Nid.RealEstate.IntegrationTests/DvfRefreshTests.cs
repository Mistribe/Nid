using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nid.Core.Contracts;
using Nid.Platform.Contracts;
using Nid.RealEstate.Application.Dvf;
using Nid.RealEstate.Contracts;
using Nid.TestSupport;
using NodaTime;
using Duration = NodaTime.Duration;
using static Nid.TestSupport.LoanApi;
using static Nid.TestSupport.PropertyApi;

namespace Nid.RealEstate.IntegrationTests;

/// <summary>#11 §5.6: after a load replaced a département's sales, its opted-in properties get a suggestion when the value moved.</summary>
public class DvfRefreshTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string Kind = DvfSuggestionProposal.KindName;
    private const string Proposals = ProposalKindHelpers.Proposals;
    private const string Lyon = "10 rue de l'Exemple, 69002 Lyon";
    private const string Marseille = "1 place de l'Exemple, 13001 Marseille";
    private const double MetresPerDegree = 6_371_008.8 * Math.PI / 180;
    private static readonly Instant Now = Instant.FromUtc(2026, 12, 1, 4, 0);
    private static readonly Instant Published = Instant.FromUtc(2026, 10, 20, 11, 47, 28);
    private static readonly Instant Republished = Published + Duration.FromDays(30);
    private static readonly GeocodeMatch InLyon = new(45.75m, 4.83m, "10 Rue de l'Exemple 69002 Lyon", 0.9m, "69382");
    private static readonly GeocodeMatch InMarseille = new(43.29m, 5.37m, "1 Place de l'Exemple 13001 Marseille", 0.9m, "13201");

    private sealed class FixedClock(Instant now) : IClock
    {
        public Instant GetCurrentInstant() => now;
    }

    /// <summary>
    /// The vector's header, then ten flats of 50 m² sold on <paramref name="year"/>-05-15, €/m² <paramref name="from"/> up by 100, 30 m to
    /// 300 m north of the demo flat: with 3000, PR 3's vector (173 000).
    /// </summary>
    private static string[] TenFlats(int year, decimal from = 3000m)
    {
        var header = File.ReadLines(Path.Combine(AppContext.BaseDirectory, "vectors", "dvf", "demo.csv")).First();
        return [header, .. Enumerable.Range(0, 10).Select(i => string.Create(CultureInfo.InvariantCulture,
            $"R{i},{year}-05-15,000001,Vente,{(from + 100m * i) * 50m:0.00},1,,RUE DU TEST,,69002,69382,Ville,69,,,69382000A0001,,,,,,,,,,,,,0,,Appartement,50,2,,,,,,4.83,{45.75 + 30 * (i + 1) / MetresPerDegree:0.0000000}"))];
    }

    /// <summary>DVF on, only 2026 served: the ten flats.</summary>
    private async Task<NidApp> StartAsync()
    {
        var app = await NidApp.StartAsync(fixture, services => services.AddSingleton<IClock>(new FixedClock(Now)));
        (await app.RawAsync(app.AdultA, HttpMethod.Patch, "/api/v1/admin/household", new { dvfEnabled = true })).EnsureSuccessStatusCode();
        app.Dvf.FailWith = null;
        app.Dvf.Serve(2026, Published, TenFlats(2026));
        return app;
    }

    /// <summary>A flat opted in by adult A, located at <paramref name="at"/>; 50 m² unless <paramref name="surface"/> is null.</summary>
    private static async Task<Guid> FlatAsync(NidApp app, string address = Lyon, GeocodeMatch? at = null, string type = "primary_residence", string? surface = "50")
    {
        app.Geocoder.Unavailable = false;
        app.Geocoder.Answer = at ?? InLyon;
        var body = Home(app, "Appartement");
        body["type"] = type;
        body["postalAddress"] = address;
        if (surface is not null)
            body["surfaceM2"] = surface;
        var id = await NewPropertyAsync(app, body);
        (await app.RawAsync(app.AdultA, HttpMethod.Put, $"{Properties}/{id}/dvf", new { dwelling = "flat" })).EnsureSuccessStatusCode();
        return id;
    }

    private static async Task PatchAsync(NidApp app, Guid id, object change)
    {
        var body = JsonSerializer.SerializeToElement(change).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
        body["version"] = await VersionAsync(app, id);
        var response = await app.RawAsync(app.AdultA, HttpMethod.Patch, $"{Properties}/{id}", body);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    private static async Task<DvfRunView> CollectAsync(NidApp app)
    {
        await using var scope = app.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IActorAccessor>().Current = Actor.System;
        return (await scope.ServiceProvider.GetRequiredService<DvfCollector>().CollectAsync(TestContext.Current.CancellationToken)).Ok();
    }

    /// <summary>As <paramref name="reader"/> (adult A by default): the list leaves out the pending ones its reader cannot decide.</summary>
    private static async Task<List<JsonElement>> ProposalsAsync(NidApp app, Guid id, string status = "pending", PersonId? reader = null)
        => [.. (await JsonAsync(await app.RawAsync(reader ?? app.AdultA, HttpMethod.Get, $"{Proposals}?status={status}&targetItemId={id}")))
            .GetProperty("items").EnumerateArray()];

    /// <summary>Every pending suggestion on the property, whoever can decide it.</summary>
    private static async Task<IReadOnlyList<JsonElement>> PendingAsync(NidApp app, Guid id)
    {
        await using var scope = app.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IActorAccessor>().Current = Actor.System;
        return await scope.ServiceProvider.GetRequiredService<IProposalSubmitter>().PendingAsync(Kind, new ItemId(id), TestContext.Current.CancellationToken);
    }

    private static string Amount(JsonElement proposal) => S(proposal.GetProperty("payload").GetProperty("amount"), "amount")!;

    [Fact]
    public async Task A_first_load_suggests_for_a_property_without_valuation()
    {
        await using var app = await StartAsync();
        var id = await FlatAsync(app);

        var run = await CollectAsync(app);

        Assert.Equal(("succeeded", 1, "Suggested: 1."), (run.Status, run.Files, run.Message));
        var proposal = Assert.Single(await ProposalsAsync(app, id));
        Assert.Equal((Kind, "173000.00", app.AdultA.Value, "job"),
            (S(proposal, "kind"), Amount(proposal), proposal.GetProperty("createdByPersonId").GetGuid(), S(proposal, "createdVia")));
    }

    [Fact]
    public async Task Nothing_published_suggests_nothing()
    {
        await using var app = await StartAsync();
        var id = await FlatAsync(app);
        await CollectAsync(app);
        var first = Assert.Single(await ProposalsAsync(app, id)).GetProperty("id").GetGuid();

        var run = await CollectAsync(app);

        Assert.Equal(("succeeded", 0, (string?)null), (run.Status, run.Files, run.Message));
        Assert.Equal(first, Assert.Single(await ProposalsAsync(app, id)).GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Within_three_percent_of_the_latest_valuation_suggests_nothing()
    {
        await using var app = await StartAsync();
        var id = await FlatAsync(app);
        await CreatedAsync(await app.RawAsync(app.AdultA, HttpMethod.Post, $"{Properties}/{id}/valuations", new { asOf = "2026-06-01", amount = "170000" }));

        var run = await CollectAsync(app);

        Assert.Equal(("succeeded", 1, (string?)null), (run.Status, run.Files, run.Message));
        Assert.Empty(await PendingAsync(app, id));
    }

    [Fact]
    public async Task Beyond_three_percent_suggests()
    {
        await using var app = await StartAsync();
        var id = await FlatAsync(app);
        await CreatedAsync(await app.RawAsync(app.AdultA, HttpMethod.Post, $"{Properties}/{id}/valuations", new { asOf = "2026-06-01", amount = "160000" }));

        var run = await CollectAsync(app);

        Assert.Equal("Suggested: 1.", run.Message);
        Assert.Equal("173000.00", Amount(Assert.Single(await ProposalsAsync(app, id))));
    }

    [Fact]
    public async Task A_pending_suggestion_of_the_same_amount_is_kept()
    {
        await using var app = await StartAsync();
        var id = await FlatAsync(app);
        await CollectAsync(app);
        var first = Assert.Single(await ProposalsAsync(app, id)).GetProperty("id").GetGuid();
        // Sold a month later: other comparables, the same value; without the check it would supersede the pending one.
        app.Dvf.Serve(2026, Republished, [.. TenFlats(2026).Select(l => l.Replace("2026-05-15", "2026-06-15", StringComparison.Ordinal))]);

        var run = await CollectAsync(app);

        Assert.Equal(("succeeded", 1, (string?)null), (run.Status, run.Files, run.Message));
        Assert.Equal(first, Assert.Single(await ProposalsAsync(app, id)).GetProperty("id").GetGuid());
        Assert.Empty(await ProposalsAsync(app, id, "superseded"));
    }

    [Fact]
    public async Task A_pending_suggestion_of_another_amount_is_superseded()
    {
        await using var app = await StartAsync();
        var id = await FlatAsync(app);
        await CollectAsync(app);
        var first = Assert.Single(await ProposalsAsync(app, id)).GetProperty("id").GetGuid();
        app.Dvf.Serve(2026, Republished, TenFlats(2026, 3500m));

        var run = await CollectAsync(app);

        Assert.Equal(("succeeded", 1, "Suggested: 1."), (run.Status, run.Files, run.Message));
        Assert.Equal(first, Assert.Single(await ProposalsAsync(app, id, "superseded")).GetProperty("id").GetGuid());
        Assert.NotEqual("173000.00", Amount(Assert.Single(await ProposalsAsync(app, id))));
    }

    [Fact]
    public async Task A_new_departement_elsewhere_leaves_the_others_alone()
    {
        await using var app = await StartAsync();
        var id = await FlatAsync(app);
        await CollectAsync(app);
        var proposal = Assert.Single(await ProposalsAsync(app, id));
        (await app.RawAsync(app.AdultA, HttpMethod.Post, $"{Proposals}/{proposal.GetProperty("id").GetGuid()}/reject",
            new { version = proposal.GetProperty("version").GetUInt32() })).EnsureSuccessStatusCode();
        await FlatAsync(app, Marseille, InMarseille, "rental");

        var run = await CollectAsync(app);

        Assert.Equal(("succeeded", 1, (string?)null), (run.Status, run.Files, run.Message));
        Assert.Empty(await PendingAsync(app, id));
    }

    [Fact]
    public async Task Another_adult_suggests_when_the_one_who_opted_in_no_longer_writes()
    {
        await using var app = await StartAsync();
        var id = await FlatAsync(app);
        await PatchAsync(app, id, new { owners = new[] { new { personId = app.AdultB.Value, shareBp = 10_000 } } });

        var run = await CollectAsync(app);

        Assert.Equal("Suggested: 1.", run.Message);
        Assert.Equal(app.AdultB.Value, Assert.Single(await ProposalsAsync(app, id, reader: app.AdultB)).GetProperty("createdByPersonId").GetGuid());
    }

    [Fact]
    public async Task Nobody_who_can_review_skips_and_says_so()
    {
        await using var app = await StartAsync();
        var id = await FlatAsync(app);
        await using (var core = PostgresFixture.NewCoreContext(app.ConnectionString))
            await core.HouseholdSettings.ExecuteUpdateAsync(x => x.SetProperty(h => h.MaxAdults, 3), TestContext.Current.CancellationToken);
        PersonInfo guest;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<IActorAccessor>().Current = Actor.System;
            guest = (await scope.ServiceProvider.GetRequiredService<IPersonRegistry>()
                .PreRegisterAdultAsync("Invité", "invite@example.test", TestContext.Current.CancellationToken)).Ok();
        }
        await PatchAsync(app, id, new { owners = new[] { new { personId = guest.Id.Value, shareBp = 10_000 } } });

        var run = await CollectAsync(app);

        Assert.Equal(("succeeded", "No one can review: 1."), (run.Status, run.Message));
        Assert.Empty(await PendingAsync(app, id));
    }

    [Fact]
    public async Task A_refused_property_does_not_stop_the_others()
    {
        await using var app = await StartAsync();
        var refused = await FlatAsync(app);
        await PatchAsync(app, refused, new { clearSurfaceM2 = true });
        var id = await FlatAsync(app);

        var run = await CollectAsync(app);

        Assert.Equal(("succeeded", "Suggested: 1."), (run.Status, run.Message));
        Assert.Single(await ProposalsAsync(app, id));
        Assert.Empty(await PendingAsync(app, refused));
    }

    [Fact]
    public async Task A_property_that_throws_does_not_stop_the_others()
    {
        await using var app = await StartAsync();
        var broken = await FlatAsync(app);
        var id = await FlatAsync(app);
        // A stored cadence nothing parses: reading this property whole throws, its candidate row still lists.
        await using (var realEstate = PostgresFixture.NewRealEstateContext(app.ConnectionString))
        {
            await realEstate.Database.ExecuteSqlRawAsync("alter table realestate.property drop constraint ck_property_cadence", TestContext.Current.CancellationToken);
            await realEstate.Properties.Where(p => p.ItemId == broken).ExecuteUpdateAsync(x => x.SetProperty(p => p.ValuationCadence, "garbage"), TestContext.Current.CancellationToken);
        }

        var run = await CollectAsync(app);

        Assert.Equal(("succeeded", "Suggested: 1."), (run.Status, run.Message));
        Assert.Single(await ProposalsAsync(app, id));
        Assert.Empty(await PendingAsync(app, broken));
    }
}
