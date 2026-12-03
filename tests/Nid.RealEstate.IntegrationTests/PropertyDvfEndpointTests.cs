using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Nid.Core.Contracts;
using Nid.Platform.Contracts;
using Nid.RealEstate.Application;
using Nid.RealEstate.Contracts;
using Nid.TestSupport;
using NodaTime;
using static Nid.TestSupport.LoanApi;
using static Nid.TestSupport.PropertyApi;

namespace Nid.RealEstate.IntegrationTests;

/// <summary>#11: a property's DVF opt-in and location; its address leaves the server only when the household and the property opted in.</summary>
public class PropertyDvfEndpointTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string Address = "10 rue de l'Exemple, 69002 Lyon";
    private static readonly GeocodeMatch Match = new(45.75m, 4.83m, "10 Rue de l'Exemple 69002 Lyon", 0.9m, "69382");

    private static string Dvf(Guid id) => $"{Properties}/{id}/dvf";

    private static async Task<Guid> HomeAsync(NidApp app, string type = "primary_residence")
    {
        var body = Home(app);
        body["type"] = type;
        body["postalAddress"] = Address;
        return await NewPropertyAsync(app, body);
    }

    private static async Task SwitchAsync(NidApp app, bool on)
        => (await app.RawAsync(app.AdultA, HttpMethod.Patch, "/api/v1/admin/household", new { dvfEnabled = on })).EnsureSuccessStatusCode();

    private static void Online(NidApp app, GeocodeMatch? answer)
    {
        app.Geocoder.Unavailable = false;
        app.Geocoder.Answer = answer;
    }

    private static async Task<JsonElement> OkAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await JsonAsync(response);
    }

    private static async Task<JsonElement> GetAsync(NidApp app, Guid id) => await OkAsync(await app.RawAsync(app.AdultA, HttpMethod.Get, Dvf(id)));

    private static async Task<JsonElement> OptInAsync(NidApp app, Guid id, string dwelling = "flat")
        => await OkAsync(await app.RawAsync(app.AdultA, HttpMethod.Put, Dvf(id), new { dwelling }));

    private static async Task PatchAsync(NidApp app, Guid id, object change)
    {
        var body = JsonSerializer.SerializeToElement(change).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
        body["version"] = await VersionAsync(app, id);
        Assert.Equal(HttpStatusCode.OK, (await app.RawAsync(app.AdultA, HttpMethod.Patch, $"{Properties}/{id}", body)).StatusCode);
    }

    private static string? Label(JsonElement view)
        => view.GetProperty("location") is { ValueKind: JsonValueKind.Object } l ? S(l, "label") : null;

    [Fact]
    public async Task Off_by_default_says_disabled()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await HomeAsync(app);

        var view = await GetAsync(app, id);
        Assert.False(view.GetProperty("available").GetBoolean());
        Assert.Equal("disabled", S(view, "reason"));
        var refused = await RefusalAsync(await app.RawAsync(app.AdultA, HttpMethod.Put, Dvf(id), new { dwelling = "flat" }));
        Assert.Equal((HttpStatusCode.UnprocessableEntity, DvfCodes.Disabled), (refused.Status, refused.Code));
        Assert.Empty(app.Geocoder.Calls);
    }

    [Fact]
    public async Task Opt_in_geocodes_once()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await HomeAsync(app);
        await SwitchAsync(app, true);
        Online(app, Match);

        var view = await OptInAsync(app, id);
        Assert.True(view.GetProperty("optedIn").GetBoolean());
        Assert.Equal("flat", S(view, "dwelling"));
        Assert.Equal(Match.Label, Label(view));
        Assert.Equal(JsonValueKind.Null, view.GetProperty("reason").ValueKind);

        view = await OptInAsync(app, id, "house");
        Assert.Equal("house", S(view, "dwelling"));
        Assert.Equal(Match.Label, Label(await GetAsync(app, id)));
        Assert.Equal(new[] { Address }, app.Geocoder.Calls);
    }

    [Fact]
    public async Task Parking_is_not_eligible()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await HomeAsync(app, "parking");
        await SwitchAsync(app, true);
        Online(app, Match);

        var refused = await RefusalAsync(await app.RawAsync(app.AdultA, HttpMethod.Put, Dvf(id), new { dwelling = "flat" }));
        Assert.Equal((HttpStatusCode.UnprocessableEntity, DvfCodes.NotEligible), (refused.Status, refused.Code));
        var view = await GetAsync(app, id);
        Assert.False(view.GetProperty("eligible").GetBoolean());
        Assert.Equal("not_eligible", S(view, "reason"));
        Assert.Empty(app.Geocoder.Calls);
    }

    [Fact]
    public async Task Unknown_dwelling_is_refused()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await HomeAsync(app);
        await SwitchAsync(app, true);

        var refused = await RefusalAsync(await app.RawAsync(app.AdultA, HttpMethod.Put, Dvf(id), new { dwelling = "castle" }));
        Assert.Equal((HttpStatusCode.UnprocessableEntity, DvfCodes.InvalidDwelling), (refused.Status, refused.Code));
        Assert.Empty(app.Geocoder.Calls);
    }

    [Fact]
    public async Task Low_score_leaves_the_property_unlocated()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await HomeAsync(app);
        await SwitchAsync(app, true);
        Online(app, Match with { Score = 0.4m });

        var view = await OptInAsync(app, id);
        Assert.Equal("not_found", S(view, "reason"));
        Assert.Null(Label(view));
        await OptInAsync(app, id);
        Assert.Single(app.Geocoder.Calls);
    }

    [Fact]
    public async Task Geocoder_down_still_saves_the_opt_in()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await HomeAsync(app);
        await SwitchAsync(app, true);

        var view = await OptInAsync(app, id);
        Assert.True(view.GetProperty("optedIn").GetBoolean());
        Assert.Equal("pending", S(view, "reason"));

        Online(app, Match);
        view = await OptInAsync(app, id);
        Assert.Equal(Match.Label, Label(view));
        Assert.Equal(2, app.Geocoder.Calls.Count);
    }

    [Fact]
    public async Task Address_change_relocates()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await HomeAsync(app);
        await SwitchAsync(app, true);
        Online(app, Match);
        await OptInAsync(app, id);

        Online(app, Match with { Label = "12 Rue de l'Exemple 69002 Lyon" });
        await PatchAsync(app, id, new { postalAddress = "12 rue de l'Exemple, 69002 Lyon" });

        Assert.Equal(new[] { Address, "12 rue de l'Exemple, 69002 Lyon" }, app.Geocoder.Calls);
        var view = await GetAsync(app, id);
        Assert.Equal("12 Rue de l'Exemple 69002 Lyon", Label(view));
        Assert.Equal(JsonValueKind.Null, view.GetProperty("reason").ValueKind);
    }

    [Fact]
    public async Task Address_change_with_dvf_off_calls_nothing()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await HomeAsync(app);
        await SwitchAsync(app, true);
        Online(app, Match);
        await OptInAsync(app, id);
        await SwitchAsync(app, false);

        await PatchAsync(app, id, new { postalAddress = "12 rue de l'Exemple, 69002 Lyon" });

        Assert.Single(app.Geocoder.Calls);
        Assert.Equal("disabled", S(await GetAsync(app, id), "reason"));
    }

    [Fact]
    public async Task Cleared_address_clears_the_location()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await HomeAsync(app);
        await SwitchAsync(app, true);
        Online(app, Match);
        await OptInAsync(app, id);

        await PatchAsync(app, id, new { clearPostalAddress = true });

        var view = await GetAsync(app, id);
        Assert.Equal(JsonValueKind.Null, view.GetProperty("location").ValueKind);
        Assert.Equal("no_address", S(view, "reason"));
        Assert.True(view.GetProperty("optedIn").GetBoolean());
        Assert.Single(app.Geocoder.Calls);
    }

    [Fact]
    public async Task Opt_out_clears_the_location()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await HomeAsync(app);
        await SwitchAsync(app, true);
        Online(app, Match);
        await OptInAsync(app, id);

        var view = await OkAsync(await app.RawAsync(app.AdultA, HttpMethod.Delete, Dvf(id)));
        Assert.False(view.GetProperty("optedIn").GetBoolean());
        Assert.Equal(JsonValueKind.Null, view.GetProperty("location").ValueKind);
        Assert.Equal(JsonValueKind.Null, view.GetProperty("dwelling").ValueKind);
    }

    [Fact]
    public async Task Opt_out_during_the_geocoder_call_stays()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await HomeAsync(app);
        await SwitchAsync(app, true);
        Online(app, Match);
        app.Geocoder.DuringCall = async () =>
        {
            app.Geocoder.DuringCall = null;
            Assert.Equal(HttpStatusCode.OK, (await app.RawAsync(app.AdultA, HttpMethod.Delete, Dvf(id))).StatusCode);
        };

        await OptInAsync(app, id);

        var view = await GetAsync(app, id);
        Assert.False(view.GetProperty("optedIn").GetBoolean());
        Assert.Equal(JsonValueKind.Null, view.GetProperty("location").ValueKind);
        Assert.Single(app.Geocoder.Calls);
    }

    [Fact]
    public async Task Dwelling_changed_during_the_geocoder_call_stays()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await HomeAsync(app);
        await SwitchAsync(app, true);
        Online(app, Match);
        app.Geocoder.DuringCall = async () =>
        {
            app.Geocoder.DuringCall = null;
            await OptInAsync(app, id, "house");
        };

        await OptInAsync(app, id);

        var view = await GetAsync(app, id);
        Assert.Equal("house", S(view, "dwelling"));
        Assert.Equal(Match.Label, Label(view));
    }

    [Fact]
    public async Task Address_change_without_opt_in_calls_nothing()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await HomeAsync(app);
        await SwitchAsync(app, true);
        Online(app, Match);

        await PatchAsync(app, id, new { postalAddress = "12 rue de l'Exemple, 69002 Lyon" });

        Assert.Empty(app.Geocoder.Calls);
    }

    [Fact]
    public async Task Type_changed_to_parking_is_not_eligible()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await HomeAsync(app);
        await SwitchAsync(app, true);
        Online(app, Match);
        await OptInAsync(app, id);

        await PatchAsync(app, id, new { type = "parking", postalAddress = "12 rue de l'Exemple, 69002 Lyon" });

        var view = await GetAsync(app, id);
        Assert.False(view.GetProperty("eligible").GetBoolean());
        Assert.Equal("not_eligible", S(view, "reason"));
        Assert.Single(app.Geocoder.Calls);
    }

    [Fact]
    public async Task Reader_cannot_opt_in()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await HomeAsync(app);
        await SwitchAsync(app, true);
        Online(app, Match);

        Assert.Equal(HttpStatusCode.OK, (await app.RawAsync(app.AdultB, HttpMethod.Get, Dvf(id))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.RawAsync(app.AdultB, HttpMethod.Put, Dvf(id), new { dwelling = "flat" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.RawAsync(app.AdultB, HttpMethod.Delete, Dvf(id))).StatusCode);
        Assert.Empty(app.Geocoder.Calls);
    }

    private sealed class FixedClock(Instant now) : IClock
    {
        public Instant GetCurrentInstant() => now;
    }

    private static readonly Instant Now = Instant.FromUtc(2026, 12, 1, 4, 0);
    private const double MetresPerDegree = 6_371_008.8 * Math.PI / 180;

    private static string Suggestion(Guid id) => $"{Dvf(id)}/suggestion";

    /// <summary>Flats of 50 m², €/m² 3000, 3100 …, from 30 m to 300 m north of the demo point, in May 2026.</summary>
    private static List<DvfSale> Sales(int count)
        => [.. Enumerable.Range(0, count).Select(i => new DvfSale($"M{i}", new LocalDate(2026, 5, 15), "69382", Dwelling.Flat, 50m, 2, (3000m + 100m * i) * 50m,
            Match.Latitude + (decimal)(30 * (i + 1) / MetresPerDegree), Match.Longitude))];

    private static async Task StoreAsync(NidApp app, int count)
    {
        await using var scope = app.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IActorAccessor>().Current = Actor.System;
        await scope.ServiceProvider.GetRequiredService<IDvfSaleStore>().ReplaceAsync("69", 2026, Sales(count), Now, TestContext.Current.CancellationToken);
    }

    private async Task<(NidApp App, Guid Id)> LocatedFlatAsync(int sales)
    {
        var app = await NidApp.StartAsync(fixture, services => services.AddSingleton<IClock>(new FixedClock(Now)));
        await SwitchAsync(app, true);
        Online(app, Match);
        var body = Home(app, "Appartement");
        body["postalAddress"] = Address;
        body["surfaceM2"] = "50";
        var id = await NewPropertyAsync(app, body);
        await OptInAsync(app, id);
        await StoreAsync(app, sales);
        return (app, id);
    }

    private static async Task<int> PendingAsync(NidApp app, Guid id)
        => (await JsonAsync(await app.RawAsync(app.AdultA, HttpMethod.Get, $"{ProposalKindHelpers.Proposals}?status=pending&targetItemId={id}")))
            .GetProperty("items").GetArrayLength();

    [Fact]
    public async Task Recalculer_proposes_and_says_when_it_was_already_pending()
    {
        var (app, id) = await LocatedFlatAsync(10);
        await using var _ = app;
        var geocoded = app.Geocoder.Calls.Count; // the opt-in located the address once

        Assert.True((await OkAsync(await app.RawAsync(app.AdultA, HttpMethod.Post, Suggestion(id)))).GetProperty("created").GetBoolean());
        Assert.Equal(1, await PendingAsync(app, id));
        Assert.False((await OkAsync(await app.RawAsync(app.AdultA, HttpMethod.Post, Suggestion(id)))).GetProperty("created").GetBoolean());
        Assert.Equal(1, await PendingAsync(app, id));
        Assert.Equal(geocoded, app.Geocoder.Calls.Count);
    }

    [Fact]
    public async Task Recalculer_refuses_with_the_reason()
    {
        var (app, id) = await LocatedFlatAsync(3);
        await using var _ = app;
        var geocoded = app.Geocoder.Calls.Count;

        var refused = await RefusalAsync(await app.RawAsync(app.AdultA, HttpMethod.Post, Suggestion(id)));
        Assert.Equal((HttpStatusCode.UnprocessableEntity, DvfCodes.TooFewSales), (refused.Status, refused.Code));
        Assert.Equal(0, await PendingAsync(app, id));
        Assert.Equal(geocoded, app.Geocoder.Calls.Count);
    }

    [Fact]
    public async Task A_reader_cannot_recalculate()
    {
        var (app, id) = await LocatedFlatAsync(10);
        await using var _ = app;

        Assert.Equal(HttpStatusCode.Forbidden, (await app.RawAsync(app.AdultB, HttpMethod.Post, Suggestion(id))).StatusCode);
        Assert.Equal(0, await PendingAsync(app, id));
    }
}
