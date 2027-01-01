using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Nid.Core.Application.Dashboard;
using Nid.Core.Contracts;
using Nid.Platform.Contracts;
using Nid.RealEstate.Contracts;
using Nid.TestSupport;
using NodaTime;
using NodaTime.Text;
using static Nid.TestSupport.LoanApi;
using static Nid.TestSupport.PropertyApi;

namespace Nid.RealEstate.IntegrationTests;

/// <summary>Archiving a property or a loan on a past day, the first not counted: the past unchanged, nothing counted from that day on.</summary>
public class ArchiveTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static async Task<HttpResponseMessage> ArchiveAsync(NidApp app, string items, Guid id, string on, Guid[]? loans = null, PersonId? actor = null)
        => await app.RawAsync(actor ?? app.AdultA, HttpMethod.Post, $"{items}/{id}/archive", items == Properties ? new { on, loans } : new { on });

    private static async Task OkAsync(Task<HttpResponseMessage> call) => Assert.Equal(HttpStatusCode.OK, (await call).StatusCode);

    private static Task<HttpResponseMessage> UnarchiveAsync(NidApp app, string items, Guid id)
        => app.RawAsync(app.AdultA, HttpMethod.Post, $"{items}/{id}/unarchive", new { });

    private static async Task<JsonElement> GetAsync(NidApp app, string url)
    {
        var response = await app.RawAsync(app.AdultA, HttpMethod.Get, url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await JsonAsync(response);
    }

    private static async Task<Guid> LinkedAsync(NidApp app, Guid property, Dictionary<string, object?> loan)
    {
        loan["propertyId"] = property;
        return await NewAsync(app, loan);
    }

    private static async Task<Guid> HouseAsync(NidApp app, string value = "300000")
    {
        var id = await NewPropertyAsync(app, Home(app));
        await CreatedAsync(await app.RawAsync(app.AdultA, HttpMethod.Post, $"{Properties}/{id}/valuations", new { asOf = "2024-12-31", amount = value }));
        return id;
    }

    private static async Task LeaseAsync(NidApp app, Guid property, string startsOn)
        => await CreatedAsync(await app.RawAsync(app.AdultA, HttpMethod.Post, $"{Properties}/{property}/tenancies",
            new { label = "Bail", startsOn, rentMonthly = "750" }));

    /// <summary>The module's net worth at each date, and the gain (neither paid in nor moved) since the date before.</summary>
    private static async Task<List<(decimal Value, decimal Gain)>> HistoryAsync(NidApp app, params string[] dates)
    {
        await using var scope = app.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IActorAccessor>().Current = Actor.Browser(app.AdultA);
        var source = scope.ServiceProvider.GetServices<INetWorthContribution>().Single(c => c.Module == "real_estate");
        var read = await source.NetWorthHistoryAsync(app.AdultA, VisibilityScope.Household,
            dates.Select(d => LocalDatePattern.Iso.Parse(d).Value).ToList(), TestContext.Current.CancellationToken);
        Assert.True(read.TryGetValue(out var points));
        return points!.Select((p, i) => (Eur(p.Values), i == 0 ? 0m : MonthChanges.NetWorthParts("real_estate", points![i - 1], p)
            .Where(x => x.Key == "real_estate.value").Sum(x => Eur(x.Now) - Eur(x.Before)))).ToList();
    }

    private static decimal Eur(IReadOnlyDictionary<Currency, decimal>? sums) => sums?.GetValueOrDefault(Currency.Eur) ?? 0m;

    private static async Task<IReadOnlyList<ExpectedCharge>> ChargesAsync(NidApp app, LocalDate from, LocalDate to)
    {
        await using var scope = app.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IActorAccessor>().Current = Actor.Browser(app.AdultA);
        var result = await scope.ServiceProvider.GetServices<IExpectedCharges>().Single(c => c.GetType().Name == "RealEstateExpectedCharges")
            .ChargesAsync(app.AdultA, VisibilityScope.Me, from, to, TestContext.Current.CancellationToken);
        return result.TryGetValue(out var charges) ? charges : throw new InvalidOperationException();
    }

    [Fact]
    public async Task The_past_stays_and_nothing_counts_from_the_day_on_until_undone()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var home = await HouseAsync(app);
        var loan = await LinkedAsync(app, home, Short(app));
        string[] dates = ["2025-03-31", "2025-06-30", "2025-08-31", "2025-09-01", "2025-10-15"];
        var before = await HistoryAsync(app, dates);

        await OkAsync(ArchiveAsync(app, Properties, home, "2025-09-01", [loan]));

        var after = await HistoryAsync(app, dates);
        Assert.Equal(before.Take(3), after.Take(3));
        Assert.Equal(296000m, after[2].Value); // eight payments of 1 000 made on 12 000
        Assert.All(after.Skip(3), p => Assert.Equal((0m, 0m), p)); // gone, and neither a gain nor a loss
        var detail = await PropertyAsync(app, home);
        Assert.Equal(("2025-09-01", false, true), (S(detail, "archivedOn"), detail.GetProperty("canWrite").GetBoolean(), detail.GetProperty("canArchive").GetBoolean()));
        Assert.Equal(loan, Only(detail, "loans").GetProperty("id").GetGuid()); // as on its last counted day
        Assert.Equal("2025-09-01", S(await DetailAsync(app, loan), "archivedOn"));

        await OkAsync(UnarchiveAsync(app, Properties, home));
        await OkAsync(UnarchiveAsync(app, Loans, loan));

        Assert.Equal(before, await HistoryAsync(app, dates));
        detail = await PropertyAsync(app, home);
        Assert.Equal((JsonValueKind.Null, true), (detail.GetProperty("archivedOn").ValueKind, detail.GetProperty("canWrite").GetBoolean()));
    }

    [Fact]
    public async Task An_unticked_loan_keeps_counting()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var home = await HouseAsync(app);
        await LinkedAsync(app, home, Short(app));
        await OkAsync(ArchiveAsync(app, Properties, home, "2025-09-01"));

        var after = Assert.Single(await HistoryAsync(app, "2025-09-30"));
        Assert.Equal(-3000m, after.Value);
    }

    [Theory]
    [InlineData("2025-10-16", "core.date_in_future")] // today is 2025-10-15
    [InlineData("2020-06-15", "realestate.archive_too_early")] // the purchase day
    public async Task A_date_out_of_bounds_is_refused(string on, string code)
    {
        await using var app = await NidApp.StartAsync(fixture);
        var home = await HouseAsync(app);

        Assert.Equal((HttpStatusCode.UnprocessableEntity, code, "on"), await RefusalAsync(await ArchiveAsync(app, Properties, home, on)));
        Assert.Equal(JsonValueKind.Null, (await PropertyAsync(app, home)).GetProperty("archivedOn").ValueKind);
    }

    [Fact]
    public async Task A_refused_loan_leaves_everything_untouched()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var home = await HouseAsync(app);
        var fine = await LinkedAsync(app, home, Golden(app));
        var late = await LinkedAsync(app, home, Short(app)); // released on 2025-01-01
        var unrelated = await NewAsync(app, Short(app, "Autre"));
        var hidden = await NewAsync(app, Golden(app, "Secret", "private", app.AdultB), app.AdultB);

        foreach (var (loan, on, code) in new[]
                 {
                     (late, "2024-12-01", "realestate.archive_too_early"), (unrelated, "2025-09-01", "realestate.invalid_loan"),
                     (hidden, "2025-09-01", "realestate.invalid_loan"), (Guid.NewGuid(), "2025-09-01", "realestate.invalid_loan"),
                 })
            Assert.Equal((HttpStatusCode.UnprocessableEntity, code, "loans[1]"), await RefusalAsync(await ArchiveAsync(app, Properties, home, on, [fine, loan])));

        Assert.Equal(JsonValueKind.Null, (await PropertyAsync(app, home)).GetProperty("archivedOn").ValueKind);
        Assert.Equal(JsonValueKind.Null, (await DetailAsync(app, fine)).GetProperty("archivedOn").ValueKind);
    }

    [Fact]
    public async Task An_archived_item_is_read_only_until_unarchived()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var home = await HouseAsync(app);
        var loan = await LinkedAsync(app, home, Golden(app));
        await OkAsync(ArchiveAsync(app, Properties, home, "2025-09-01", [loan]));

        HttpResponseMessage[] refused =
        [
            await ArchiveAsync(app, Properties, home, "2025-08-01"),
            await ArchiveAsync(app, Loans, loan, "2025-08-01"),
            await app.RawAsync(app.AdultA, HttpMethod.Post, $"{Properties}/{home}/valuations", new { asOf = "2025-02-01", amount = "310000" }),
            await app.RawAsync(app.AdultA, HttpMethod.Post, $"{Properties}/{home}/flows", new { occurredOn = "2025-02-01", kind = "expense", amount = "10", category = "works" }),
            await app.RawAsync(app.AdultA, HttpMethod.Post, $"{Properties}/{home}/tenancies", new { label = "Bail", startsOn = "2025-01-01", rentMonthly = "750" }),
            await app.RawAsync(app.AdultA, HttpMethod.Post, $"{Loans}/{loan}/repayments", new { onDate = "2025-02-15", amount = "1000", effect = "reduce_term" }),
        ];
        foreach (var response in refused)
            Assert.Equal((HttpStatusCode.Conflict, "realestate.archived"), ((await RefusalAsync(response)) is var r ? (r.Status, r.Code) : default));

        var version = (await GetAsync(app, $"{Loans}/{loan}/deletion")).GetProperty("version").GetUInt32();
        Assert.True((await app.RawAsync(app.AdultA, HttpMethod.Delete, $"{Loans}/{loan}?version={version}")).IsSuccessStatusCode); // still deletable
    }

    [Fact]
    public async Task Another_adults_items_need_the_write_right()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var home = await HouseAsync(app);              // A's, shared for reading
        var secret = await NewPropertyAsync(app, Home(app, "Secret", "private"));

        Assert.Equal(HttpStatusCode.Forbidden, (await ArchiveAsync(app, Properties, home, "2025-09-01", actor: app.AdultB)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ArchiveAsync(app, Properties, secret, "2025-09-01", actor: app.AdultB)).StatusCode);
    }

    [Fact]
    public async Task The_lists_show_archived_rows_on_request_and_never_add_them_up()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var sold = await HouseAsync(app);
        await NewPropertyAsync(app, Home(app, "Garage"));
        var loan = await LinkedAsync(app, sold, Golden(app));
        await OkAsync(ArchiveAsync(app, Properties, sold, "2025-09-01", [loan]));

        string[] Names(JsonElement list, string member) => list.GetProperty(member).EnumerateArray().Select(i => S(i, "name")!).Order().ToArray();
        var running = await GetAsync(app, $"{Properties}?scope=household");
        var all = await GetAsync(app, $"{Properties}?scope=household&archived=true");
        Assert.Equal(["Garage"], Names(running, "items"));
        Assert.Equal(["Garage", "Maison"], Names(all, "items"));
        // The garage alone is added up, without an estimate; the archived house's 300 000 is not.
        Assert.DoesNotContain("300000", all.GetProperty("groups").GetRawText());
        Assert.Empty((await GetAsync(app, $"{Loans}?scope=household")).GetProperty("items").EnumerateArray());
        Assert.Equal("2025-09-01", S(Only(await GetAsync(app, $"{Loans}?scope=household&ended=true"), "items"), "archivedOn"));
        Assert.Equal(1, (await GetAsync(app, $"{Properties}/overview?scope=household")).GetProperty("count").GetInt32());
    }

    [Fact]
    public async Task Charges_and_rents_stop_the_day_before()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var home = await HouseAsync(app);
        var loan = await LinkedAsync(app, home, Short(app)); // due on the 15th
        await LeaseAsync(app, home, "2025-01-01");
        await CreatedAsync(await app.RawAsync(app.AdultA, HttpMethod.Post, $"{Properties}/{home}/recurring-costs", new
        {
            category = "condo_fees", amount = "90", every = new { count = 1, unit = "month" }, startsOn = "2025-01-20",
        }));
        Assert.Equal(9, (await ChargesAsync(app, new LocalDate(2025, 8, 1), new LocalDate(2025, 10, 31))).Count);

        await OkAsync(ArchiveAsync(app, Properties, home, "2025-09-16", [loan]));

        var charges = await ChargesAsync(app, new LocalDate(2025, 8, 1), new LocalDate(2025, 10, 31));
        Assert.All(charges, c => Assert.True(c.DueOn < new LocalDate(2025, 9, 16)));
        // August whole; September: the instalment of the 15th and the rent of 15 days out of 30.
        Assert.Equal(5, charges.Count);
        Assert.Equal([375m, 750m], charges.Where(c => c.Credit).Select(c => c.Amount.Amount).Order());
    }

    [Fact]
    public async Task A_private_archived_loan_is_no_longer_warned_about()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var home = await HouseAsync(app);
        var loan = await LinkedAsync(app, home, Golden(app, visibility: "private"));
        Assert.Contains("visibility_mismatch", (await GetAsync(app, $"{Properties}/overview?scope=household")).GetRawText());

        await OkAsync(ArchiveAsync(app, Loans, loan, "2025-09-01"));

        Assert.DoesNotContain("visibility_mismatch", (await GetAsync(app, $"{Properties}/overview?scope=household")).GetRawText());
        Assert.DoesNotContain("visibility_mismatch", (await PropertyAsync(app, home)).GetRawText());
    }
}
