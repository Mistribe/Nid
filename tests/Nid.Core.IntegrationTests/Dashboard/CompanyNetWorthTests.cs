using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Nid.Core.Application.Dashboard;
using Nid.Core.Contracts;
using Nid.Platform.Contracts;
using Nid.TestSupport;
using NodaTime;
using NodaTime.Text;
using static Nid.TestSupport.CompanyApi;

namespace Nid.Core.IntegrationTests.Dashboard;

/// <summary>SCI spec, « Net worth »: only the household's part of an SCI counts, for each partner's exact amount.</summary>
public class CompanyNetWorthTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static async Task<JsonElement> DashboardAsync(NidApp app, PersonId reader, string scope = "household")
        => JsonDocument.Parse(await app.GetRawAsync(reader, $"/api/v1/dashboard?scope={scope}")).RootElement;

    private static string? Amount(JsonElement money) => money.ValueKind == JsonValueKind.Null ? null : money.GetProperty("amount").GetString();

    private static string? Total(JsonElement figure) => Amount(figure.GetProperty("total"));

    private static Dictionary<Guid, string?> People(JsonElement view)
        => view.GetProperty("people").EnumerateArray().ToDictionary(p => p.GetProperty("id").GetGuid(), p => Amount(p.GetProperty("amount")));

    private static async Task AddStatementAsync(NidApp app, Guid id, Dictionary<string, object?> statement)
    {
        statement["version"] = (await CompanyAsync(app, id)).GetProperty("version").GetUInt32();
        var response = await app.RawAsync(app.AdultA, HttpMethod.Post, $"{Companies}/{id}/statements", statement);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>The partner's id as the server gave it at creation.</summary>
    private static async Task<Dictionary<string, object?>> StoredPartnerAsync(NidApp app, Guid id, PersonId person)
        => Partner(person, 400, (await CompanyAsync(app, id)).GetProperty("partners").EnumerateArray()
            .Single(p => p.GetProperty("personId").ValueKind != JsonValueKind.Null && p.GetProperty("personId").GetGuid() == person.Value)
            .GetProperty("id").GetGuid());

    private static async Task<IReadOnlyList<NetWorthPoint>> HistoryAsync(NidApp app, params string[] dates)
    {
        await using var scope = app.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IActorAccessor>().Current = Actor.Browser(app.AdultA);
        var source = scope.ServiceProvider.GetServices<INetWorthContribution>().Single(c => c.Module == "real_estate");
        var history = await source.NetWorthHistoryAsync(app.AdultA, VisibilityScope.Household,
            dates.Select(d => LocalDatePattern.Iso.Parse(d).Value).ToList(), TestContext.Current.CancellationToken);
        Assert.True(history.TryGetValue(out var points));
        return points!;
    }

    private static decimal Eur(IReadOnlyDictionary<Currency, decimal>? sums) => sums?.GetValueOrDefault(Currency.Eur) ?? 0m;

    private static (decimal Value, decimal PaidIn, decimal Moved) Point(NetWorthPoint p) => (Eur(p.Values), Eur(p.NetContributions), Eur(p.Moved));

    [Fact]
    public async Task Only_the_households_part_counts()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await NewCompanyAsync(app, Tilleuls(app));

        var view = await DashboardAsync(app, app.AdultA);

        Assert.Equal("162000.00", Total(view.GetProperty("netWorth")));
        var row = Assert.Single(view.GetProperty("envelopeSplit").EnumerateArray());
        Assert.Equal((id, "companies", "SCI Les Tilleuls", "162000.00", "2025-10-01"),
            (row.GetProperty("id").GetGuid(), row.GetProperty("module").GetString(), row.GetProperty("name").GetString(),
                Amount(row.GetProperty("value")), row.GetProperty("asOf").GetString()));
        Assert.Equal(new() { [app.AdultA.Value] = "86000.00", [app.AdultB.Value] = "76000.00" }, People(view));
    }

    [Fact]
    public async Task Thirds_match_the_page_to_the_cent()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await NewCompanyAsync(app, Body(Statement("2025-10-01", "100", "0"), "shared",
            Partner(app.AdultA, 1), Partner(app.AdultB, 1), Outside("Paul", 1)));

        var view = await DashboardAsync(app, app.AdultA);

        Assert.Equal("66.67", Total(view.GetProperty("netWorth")));
        Assert.Equal(new() { [app.AdultA.Value] = "33.34", [app.AdultB.Value] = "33.33" }, People(view));
        Assert.Equal(["33.34", "33.33", "33.33"], (await CompanyAsync(app, id)).GetProperty("partners").EnumerateArray().Select(p => p.GetProperty("total").GetString()));
    }

    [Fact]
    public async Task A_childs_part_counts_for_the_child()
    {
        await using var app = await NidApp.StartAsync(fixture);
        await NewCompanyAsync(app, Body(Statement("2025-10-01", "100000", "0"), "shared", Partner(app.Dependent, 100), Outside("Paul", 900)));

        var view = await DashboardAsync(app, app.AdultA);

        Assert.Equal("10000.00", Total(view.GetProperty("netWorth")));
        Assert.Equal(new() { [app.Dependent.Value] = "10000.00" }, People(view));
    }

    [Fact]
    public async Task A_shared_SCI_with_one_household_partner_counts_only_their_part()
    {
        await using var app = await NidApp.StartAsync(fixture);
        await NewCompanyAsync(app, Body(Statement("2025-10-01", "290000", "100000"), "shared",
            Partner(app.AdultA, 400), Outside("Paul", 300), Outside("Jeanne", 300)));

        var view = await DashboardAsync(app, app.AdultB);

        Assert.Equal("76000.00", Total(view.GetProperty("netWorth")));
        Assert.Equal(new() { [app.AdultA.Value] = "76000.00" }, People(view));
        Assert.Equal("SCI Les Tilleuls", Assert.Single(view.GetProperty("envelopeSplit").EnumerateArray()).GetProperty("name").GetString());
    }

    [Fact]
    public async Task A_private_SCI_counts_for_its_partner_only()
    {
        await using var app = await NidApp.StartAsync(fixture);
        await NewCompanyAsync(app, Body(Statement("2025-10-01"), "private", Partner(app.AdultA, 400), Outside("Paul", 600)));

        Assert.Equal("80000.00", Total((await DashboardAsync(app, app.AdultA, "me")).GetProperty("netWorth")));
        foreach (var view in new[] { await DashboardAsync(app, app.AdultA), await DashboardAsync(app, app.AdultB), await DashboardAsync(app, app.AdultB, "me") })
        {
            Assert.Null(Total(view.GetProperty("netWorth")));
            Assert.Empty(view.GetProperty("envelopeSplit").EnumerateArray());
        }
    }

    [Fact]
    public async Task Lending_to_repay_the_loan_is_money_paid_in_not_a_gain()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var body = Tilleuls(app);
        ((Dictionary<string, object?>)body["statement"]!)["asOf"] = "2024-12-31";
        var id = await NewCompanyAsync(app, body);
        await AddStatementAsync(app, id, Statement("2025-09-30", loan: "90000", owed: Owed(await StoredPartnerAsync(app, id, app.AdultA), "20000")));

        var view = await DashboardAsync(app, app.AdultA);
        var points = await HistoryAsync(app, "2024-12-31", "2025-09-30");

        Assert.Equal("172000.00", Total(view.GetProperty("netWorth")));
        Assert.Equal("0.00", Total(view.GetProperty("change")));
        Assert.Equal("10000.00", Total(view.GetProperty("changeContributions")));
        Assert.Equal([(162000m, 0m, 162000m), (172000m, 10000m, 162000m)], points.Select(Point));
    }

    [Fact]
    public async Task Entering_and_archiving_are_no_gain()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var body = Tilleuls(app);
        ((Dictionary<string, object?>)body["statement"]!)["asOf"] = "2025-06-30";
        var id = await NewCompanyAsync(app, body);
        await AddStatementAsync(app, id, Statement("2025-08-31", "310000", owed: Owed(await StoredPartnerAsync(app, id, app.AdultA), "10000")));
        await using (var scope = app.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<IActorAccessor>().Current = Actor.System;
            Assert.True((await scope.ServiceProvider.GetRequiredService<IItemRegistry>()
                .ArchiveAsync(new ItemId(id), Instant.FromUtc(2025, 9, 15, 10, 0), TestContext.Current.CancellationToken)).IsSuccess);
        }

        var points = await HistoryAsync(app, "2025-06-29", "2025-06-30", "2025-09-14", "2025-09-15");

        // 10 000 more for the house is 8 000 for the household: a gain, kept once the SCI is archived.
        Assert.Equal([(0m, 0m, 0m), (162000m, 0m, 162000m), (170000m, 0m, 162000m), (0m, 0m, -8000m)], points.Select(Point));
        Assert.Equal([0, 1, 1, 0], points.Select(p => p.Envelopes));
    }

    [Fact]
    public async Task A_stale_statement_is_to_do()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await NewCompanyAsync(app, Body(Statement("2024-09-09"), "shared", Partner(app.AdultA, 1))); // 401 days before 2025-10-15

        var view = await DashboardAsync(app, app.AdultA);

        var todo = Assert.Single(view.GetProperty("todo").EnumerateArray());
        Assert.Equal(("stale_value", "companies", id), (todo.GetProperty("kind").GetString(), todo.GetProperty("module").GetString(), todo.GetProperty("id").GetGuid()));
        Assert.Equal(1, view.GetProperty("staleEnvelopes").GetInt32());
    }
}
