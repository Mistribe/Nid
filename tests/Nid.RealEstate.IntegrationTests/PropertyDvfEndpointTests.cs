using System.Net;
using System.Text.Json;
using Nid.RealEstate.Contracts;
using Nid.TestSupport;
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
}
