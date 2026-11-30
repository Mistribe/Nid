using System.Net;
using System.Text.Json;
using Nid.Assets.Contracts;
using Nid.Core.Contracts;
using Nid.TestSupport;
using static Nid.Assets.IntegrationTests.AssetApi;

namespace Nid.Assets.IntegrationTests;

/// <summary>#651: a vehicle's next inspection and service, on its page and in the calendar. Today is <see cref="NidApp.GoldenCaseToday"/> (2025-10-15).</summary>
public class VehicleDueDatesTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static Dictionary<string, object?> Car(NidApp app, string registeredOn = "2023-05-01", string visibility = "shared")
    {
        var body = Body(app, "Citadine", "vehicle", visibility: visibility);
        body["registeredOn"] = registeredOn;
        return body;
    }

    private static async Task<HttpResponseMessage> EditAsync(NidApp app, ItemId id, string? inspection, string? service, string registeredOn = "2023-05-01")
        => await app.RawAsync(app.AdultA, HttpMethod.Put, $"{Route}/{id.Value}", new Dictionary<string, object?>
        {
            ["name"] = "Citadine", ["kind"] = "vehicle", ["purchasePrice"] = "1000", ["purchasedOn"] = "2025-01-10", ["registeredOn"] = registeredOn,
            ["nextInspectionOn"] = inspection, ["nextServiceOn"] = service,
            ["version"] = (await GetAsync(app, id)).GetProperty("version").GetUInt32(),
        });

    private static (string On, string Basis, bool Overdue) Inspection(JsonElement view)
    {
        var next = view.GetProperty("nextInspection");
        return (next.GetProperty("on").GetString()!, next.GetProperty("basis").GetString()!, next.GetProperty("overdue").GetBoolean());
    }

    [Fact]
    public async Task The_dates_are_set_then_cleared_back_to_the_suggestion()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await CreateAsync(app, Car(app));
        var view = await GetAsync(app, id);
        Assert.Equal(("2027-05-01", "registration", false), Inspection(view));
        Assert.Equal(JsonValueKind.Null, view.GetProperty("nextServiceOn").ValueKind);

        Assert.Equal(HttpStatusCode.OK, (await EditAsync(app, id, "2026-12-01", "2026-01-20")).StatusCode);
        view = await GetAsync(app, id);
        Assert.Equal(("2026-12-01", "household", false), Inspection(view));
        Assert.Equal("2027-05-01", view.GetProperty("nextInspection").GetProperty("suggestedOn").GetString());
        Assert.Equal("2026-01-20", view.GetProperty("nextServiceOn").GetString());

        Assert.Equal(HttpStatusCode.OK, (await EditAsync(app, id, null, null)).StatusCode);
        view = await GetAsync(app, id);
        Assert.Equal(("2027-05-01", "registration", false), Inspection(view));
        Assert.Equal(JsonValueKind.Null, view.GetProperty("nextServiceOn").ValueKind);
    }

    [Fact]
    public async Task A_date_on_another_asset_is_refused()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var body = Body(app);
        body["nextServiceOn"] = "2026-01-20";

        await AssertRefusedAsync(await app.RawAsync(app.AdultA, HttpMethod.Post, Route, body), HttpStatusCode.UnprocessableEntity, AssetsCodes.VehicleOnly, "nextServiceOn");
    }

    [Fact]
    public async Task Recording_an_inspection_moves_the_date_past_an_older_household_date()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await CreateAsync(app, Car(app, registeredOn: "2019-03-01"));
        Assert.Equal(("2023-03-01", "registration", true), Inspection(await GetAsync(app, id)));
        Assert.Equal(HttpStatusCode.OK, (await EditAsync(app, id, "2025-09-01", null, registeredOn: "2019-03-01")).StatusCode);
        Assert.Equal(("2025-09-01", "household", true), Inspection(await GetAsync(app, id)));

        var recorded = await app.RawAsync(app.AdultA, HttpMethod.Post, $"{Route}/{id.Value}/costs",
            new { occurredOn = "2025-10-01", amount = "80", category = AssetCostCategories.Inspection });
        Assert.Equal(HttpStatusCode.Created, recorded.StatusCode);

        Assert.Equal(("2027-10-01", "last_inspection", false), Inspection(await GetAsync(app, id)));
    }

    private sealed record Event(string On, string Kind, Guid? Id, string Module, string Name, string? Label, object? Amount);
    private sealed record Calendar(List<Event> Events);
    private sealed record Created(string Url);

    [Fact]
    public async Task Both_dates_are_milestones_of_the_calendar_and_its_feed_for_the_vehicle_readers_only()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await CreateAsync(app, Car(app, visibility: "private"));
        Assert.Equal(HttpStatusCode.OK, (await EditAsync(app, id, null, "2026-01-20")).StatusCode);

        var timeline = await app.GetAsync<Calendar>(app.AdultA, "/api/v1/calendar/timeline?scope=me&horizon=3&modules=assets");
        Assert.Equal(
            [("2026-01-20", UpcomingKinds.VehicleService), ("2027-05-01", UpcomingKinds.VehicleInspection)],
            timeline.Events.Select(e => (e.On, e.Kind)).ToList());
        Assert.All(timeline.Events, e => Assert.Equal((id.Value, CalendarModules.Assets, "Citadine", (object?)null), (e.Id!.Value, e.Module, e.Name, e.Amount)));

        var page = await app.GetAsync<Calendar>(app.AdultA, "/api/v1/calendar?scope=me&from=2026-01-01&to=2026-01-31&modules=assets");
        Assert.Equal(UpcomingKinds.VehicleService, Assert.Single(page.Events).Kind);

        // Another adult does not read the private vehicle.
        var other = await app.GetAsync<Calendar>(app.AdultB, "/api/v1/calendar/timeline?scope=me&horizon=3");
        Assert.DoesNotContain(other.Events, e => e.Id == id.Value);

        var created = await app.RawAsync(app.AdultA, HttpMethod.Post, "/api/v1/core/me/calendar", new { scope = "me", amounts = false });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var url = (await JsonAsync(created)).GetProperty("url").GetString()!;
        var path = new Uri(url, UriKind.RelativeOrAbsolute).IsAbsoluteUri ? new Uri(url).PathAndQuery : url;
        var feed = (await (await app.RawAnonymousAsync(HttpMethod.Get, path)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Replace("\r\n ", "");
        Assert.Contains("SUMMARY:Entretien du véhicule · Citadine", feed);
        Assert.Contains("/other-assets/" + id.Value, feed);
    }
}
