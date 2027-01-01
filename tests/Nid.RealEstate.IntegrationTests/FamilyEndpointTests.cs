using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Nid.Core.Contracts;
using Nid.Platform.Infrastructure.Audit;
using Nid.RealEstate.Contracts;
using Nid.TestSupport;
using static Nid.TestSupport.CompanyApi;
using static Nid.TestSupport.LoanApi;

namespace Nid.RealEstate.IntegrationTests;

/// <summary>Succession spec over HTTP, on « Les Tilleuls »: Alice is adult A, Bob adult B, Léa the child, Paul outside the household.</summary>
public class FamilyEndpointTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static Dictionary<string, object?> Child(string name, bool ofCouple = false, params object[] gifts) => new() { ["link"] = "child", ["name"] = name, ["ofCouple"] = ofCouple, ["gifts"] = gifts };

    private static Dictionary<string, object?> Child(PersonId person, bool ofCouple = false, params object[] gifts) => new() { ["link"] = "child", ["personId"] = person.Value, ["ofCouple"] = ofCouple, ["gifts"] = gifts };

    private static Dictionary<string, object?> Single(string? otherAssets, params object[] relatives)
        => new() { ["union"] = "none", ["relatives"] = relatives, ["otherAssets"] = otherAssets };

    private static Dictionary<string, object?> MarriedToAlice(NidApp app, string? birthDate, string? otherAssets = null) => new()
    {
        ["union"] = "married", ["regime"] = "community", ["sharesOfCouple"] = true, ["otherAssets"] = otherAssets,
        ["relatives"] = new object[] { new { link = "partner", personId = app.AdultA.Value, birthDate }, Child(app.Dependent, ofCouple: true) },
    };

    private static Guid PartnerId(JsonElement company, PersonId? person)
        => company.GetProperty("partners").EnumerateArray().Single(p => person is { } who
            ? p.GetProperty("personId").ValueKind == JsonValueKind.String && p.GetProperty("personId").GetGuid() == who.Value
            : p.GetProperty("personId").ValueKind == JsonValueKind.Null).GetProperty("id").GetGuid();

    private static string Url(Guid company, Guid partner, string what) => $"{Companies}/{company}/partners/{partner}/{what}";

    private static async Task<HttpResponseMessage> PutAsync(NidApp app, Guid id, Guid partner, Dictionary<string, object?> body, PersonId? actor = null, uint? version = null)
    {
        body["version"] = version ?? (await CompanyAsync(app, id)).GetProperty("version").GetUInt32();
        return await app.RawAsync(actor ?? app.AdultA, HttpMethod.Put, Url(id, partner, "family"), body);
    }

    private static async Task SavedAsync(NidApp app, Guid id, Guid partner, Dictionary<string, object?> body)
    {
        var response = await PutAsync(app, id, partner, body);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<JsonElement> ReadAsync(NidApp app, Guid id, Guid partner, string what, PersonId? actor = null)
    {
        var response = await app.RawAsync(actor ?? app.AdultA, HttpMethod.Get, Url(id, partner, what));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await JsonAsync(response);
    }

    private static string[] Texts(JsonElement element, string list) => element.GetProperty(list).EnumerateArray().Select(w => w.GetString()!).ToArray();

    [Fact]
    public async Task Pauls_situation_reads_back_and_gives_the_spec_example()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await NewCompanyAsync(app, Tilleuls(app));
        var paul = PartnerId(await CompanyAsync(app, id), null);

        var unset = await ReadAsync(app, id, paul, "family");
        Assert.Equal((false, true), (unset.GetProperty("set").GetBoolean(), unset.GetProperty("canEdit").GetBoolean()));
        Assert.Equal("estate.situation_missing", S(await ReadAsync(app, id, paul, "succession"), "reason"));

        await SavedAsync(app, id, paul, Single("150000", Child(app.AdultA, gifts: new { on = "2009-01-01", amount = "5000.50", exempt = false }), Child("Marc")));

        var family = await ReadAsync(app, id, paul, "family", app.AdultB);
        Assert.Equal((true, "none", "150000.00"), (family.GetProperty("set").GetBoolean(), S(family, "union"), S(family, "otherAssets")));
        var relatives = family.GetProperty("relatives").EnumerateArray().ToList();
        Assert.Equal((app.AdultA.Value, "child", "Marc"), (relatives[0].GetProperty("personId").GetGuid(), S(relatives[0], "link"), S(relatives[1], "name")));
        Assert.Equal(("2009-01-01", "5000.50"), (S(Only(relatives[0], "gifts"), "on"), S(Only(relatives[0], "gifts"), "amount")));

        var succession = await ReadAsync(app, id, paul, "succession");
        var estate = succession.GetProperty("estate");
        Assert.Equal(("38000.00", "0.00", "150000.00", "9400.00", "1500.00", "195900.00"),
            (S(estate, "sharesValue"), S(estate, "owed"), S(estate, "otherAssets"), S(estate, "furniture"), S(estate, "funeral"), S(estate, "net")));
        Assert.Equal(["gifts_unequal"], Texts(succession, "warnings"));
        var scenario = Only(succession, "scenarios");
        Assert.Equal(("only", "0.00"), (S(scenario, "option"), S(scenario, "duties")));
        Assert.All(scenario.GetProperty("heirs").EnumerateArray(), h => Assert.Equal(("1/2", null, "97950.00", "100000.00", "0.00"),
            (S(h, "full"), S(h, "bare"), S(h, "received"), S(h, "allowance"), S(h, "duties"))));
        Assert.Equal([(500, null), (400, null), (100, "Marc")],
            scenario.GetProperty("split").EnumerateArray().Select(l => (l.GetProperty("shares").GetInt32(), S(l, "name"))));
    }

    [Fact]
    public async Task The_brackets_add_up_to_the_duties()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await NewCompanyAsync(app, Tilleuls(app));
        var paul = PartnerId(await CompanyAsync(app, id), null);
        await SavedAsync(app, id, paul, Single("350000", Child(app.AdultA), Child("Marc")));

        var heir = Only(await ReadAsync(app, id, paul, "succession"), "scenarios").GetProperty("heirs")[0];

        Assert.Equal(("102950.00", "18784.00"), (S(heir, "taxable"), S(heir, "duties")));
        Assert.Equal([("5", "8072.00", "403.60"), ("10", "4037.00", "403.70"), ("15", "3823.00", "573.45"), ("20", "87018.00", "17403.60")],
            heir.GetProperty("brackets").EnumerateArray().Select(b => (S(b, "ratePercent"), S(b, "amount"), S(b, "duties"))));
    }

    [Fact]
    public async Task A_household_partners_other_assets_come_from_Nid_unless_typed()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await NewCompanyAsync(app, Tilleuls(app));
        var bob = PartnerId(await CompanyAsync(app, id), app.AdultB);
        async Task ValuedAsync(string name, string kind, string amount)
        {
            var envelope = await app.NewEnvelopeAsync(name, app.AdultB, Visibility.Shared, kind: kind);
            (await app.RawAsync(app.AdultB, HttpMethod.Post, $"/api/v1/investments/envelopes/{envelope.Value}/valuations",
                new { asOf = "2025-10-01", amount = new { amount, currency = "EUR" } })).EnsureSuccessStatusCode();
        }
        await ValuedAsync("Livret", "savings", "90000.00");
        await ValuedAsync("PER", "per", "10000.00");
        await ValuedAsync("Assurance vie", "life_insurance", "40000.00");
        await app.NewEnvelopeAsync("Sans valeur", app.AdultB, Visibility.Shared);

        await SavedAsync(app, id, bob, MarriedToAlice(app, "1980-06-01"));
        Assert.Equal("100000.00", S(await ReadAsync(app, id, bob, "family"), "knownAssets"));
        var succession = await ReadAsync(app, id, bob, "succession");

        // The spec's example 4; neither this SCI nor the life insurance is among the other assets.
        Assert.Equal(("100000.00", "143400.00", "40000.00"),
            (S(succession.GetProperty("estate"), "otherAssets"), S(succession.GetProperty("estate"), "net"), S(succession, "lifeInsurance")));
        Assert.False(succession.GetProperty("estate").GetProperty("otherAssetsTyped").GetBoolean());
        Assert.Equal(["Livret", "PER", "Sans valeur"], succession.GetProperty("assets").EnumerateArray().Select(a => S(a, "name")!).Order());
        Assert.Equal(["couple_assets", "per_in_estate", "value_missing"], Texts(succession, "warnings"));
        var scenarios = succession.GetProperty("scenarios").EnumerateArray().ToList();
        Assert.Equal(["usufruct", "quarter"], scenarios.Select(s => S(s, "option")!));
        Assert.Equal((45, "60"), (succession.GetProperty("partnerAge").GetInt32(), S(succession, "usufructPercent")));

        await SavedAsync(app, id, bob, MarriedToAlice(app, "1980-06-01", otherAssets: "0"));
        succession = await ReadAsync(app, id, bob, "succession");
        Assert.Equal("0.00", S(succession.GetProperty("estate"), "otherAssets"));
        Assert.True(succession.GetProperty("estate").GetProperty("otherAssetsTyped").GetBoolean());
        Assert.Empty(succession.GetProperty("assets").EnumerateArray());
        Assert.Empty(Texts(succession, "warnings"));
    }

    [Fact]
    public async Task The_spouses_birth_date_comes_from_Nid_and_its_absence_has_a_reason()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await NewCompanyAsync(app, Tilleuls(app));
        var bob = PartnerId(await CompanyAsync(app, id), app.AdultB);
        await SavedAsync(app, id, bob, MarriedToAlice(app, null));

        Assert.Equal("estate.partner_birth_date_missing", S(await ReadAsync(app, id, bob, "succession"), "reason"));

        (await app.RawAsync(app.AdultA, HttpMethod.Put, $"/api/v1/core/persons/{app.AdultA.Value}/retirement",
            new { birthDate = "1980-06-01", retirementAge = 64, retirementMonths = 0 })).EnsureSuccessStatusCode();
        var succession = await ReadAsync(app, id, bob, "succession");
        Assert.Equal((null, 45), (S(succession, "reason"), succession.GetProperty("partnerAge").GetInt32()));
    }

    [Fact]
    public async Task Owners_write_and_readers_read()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var body = Body(Statement("2025-10-01"), "shared", Partner(app.AdultA, 400), Outside("Paul", 200));
        body["shareLevel"] = "edit";
        var id = await NewCompanyAsync(app, body);
        var paul = PartnerId(await CompanyAsync(app, id), null);
        var version = (await CompanyAsync(app, id)).GetProperty("version").GetUInt32();

        Assert.Equal(HttpStatusCode.Forbidden, (await PutAsync(app, id, paul, Single("0", Child("Marc")), app.AdultB)).StatusCode);
        Assert.False((await ReadAsync(app, id, paul, "family", app.AdultB)).GetProperty("canEdit").GetBoolean());
        await SavedAsync(app, id, paul, Single("0", Child("Marc")));
        Assert.Equal(HttpStatusCode.Conflict, (await PutAsync(app, id, paul, Single("0", Child("Marc")), version: version)).StatusCode);

        version = (await CompanyAsync(app, id)).GetProperty("version").GetUInt32();
        Assert.Equal(HttpStatusCode.Forbidden, (await app.RawAsync(app.AdultB, HttpMethod.Delete, $"{Url(id, paul, "family")}?version={version}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await app.RawAsync(app.AdultA, HttpMethod.Delete, $"{Url(id, paul, "family")}?version={version}")).StatusCode);
        Assert.False((await ReadAsync(app, id, paul, "family")).GetProperty("set").GetBoolean());
        version = (await CompanyAsync(app, id)).GetProperty("version").GetUInt32();
        Assert.Equal(HttpStatusCode.NotFound, (await app.RawAsync(app.AdultA, HttpMethod.Delete, $"{Url(id, paul, "family")}?version={version}")).StatusCode);
    }

    [Fact]
    public async Task A_private_SCI_or_an_unknown_partner_is_not_found()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await NewCompanyAsync(app, Body(Statement("2025-10-01"), "private", Partner(app.AdultA, 400), Outside("Paul", 200)));
        var company = await CompanyAsync(app, id);
        var (paul, version) = (PartnerId(company, null), company.GetProperty("version").GetUInt32());

        async Task AllNotFoundAsync(PersonId actor, Guid partner)
        {
            foreach (var what in new[] { "family", "succession" })
                Assert.Equal(HttpStatusCode.NotFound, (await app.RawAsync(actor, HttpMethod.Get, Url(id, partner, what))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await PutAsync(app, id, partner, Single("0", Child("Marc")), actor)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await app.RawAsync(actor, HttpMethod.Delete, $"{Url(id, partner, "family")}?version={version}")).StatusCode);
        }
        await AllNotFoundAsync(app.AdultB, paul);
        await AllNotFoundAsync(app.AdultA, Guid.NewGuid());
    }

    [Fact]
    public async Task A_refusal_names_its_field()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await NewCompanyAsync(app, Tilleuls(app));
        var paul = PartnerId(await CompanyAsync(app, id), null);
        async Task<(string?, string?)> RefusedAsync(Dictionary<string, object?> body)
        {
            var (_, code, path) = await RefusalAsync(await PutAsync(app, id, paul, body));
            return (code, path);
        }

        Assert.Equal((CompanyCodes.InvalidFamilyField, "otherAssets"), await RefusedAsync(Single(null, Child("Marc"))));
        Assert.Equal((CompanyCodes.InvalidFamilyField, "relatives[1].personId"), await RefusedAsync(Single("0", Child("Marc"), Child(PersonId.New()))));
        Assert.Equal((CompanyCodes.InvalidFamilyField, "relatives[0].gifts[0].amount"), await RefusedAsync(Single("0", Child("Marc", gifts: new { on = "2020-01-01", amount = "0" }))));
        Assert.Equal("relatives[0].link", (await RefusedAsync(Single("0", new { link = "cousin", name = "Marc" }))).Item2);
        Assert.Equal("relatives[0].gifts[0].on", (await RefusedAsync(Single("0", Child("Marc", gifts: new { on = "hier", amount = "1" })))).Item2);
    }

    [Fact]
    public async Task Deleting_the_SCI_takes_the_situations_and_logs_every_row()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var app = await NidApp.StartAsync(fixture);
        var id = await NewCompanyAsync(app, Tilleuls(app));
        var company = await CompanyAsync(app, id);
        var jeanne = new { link = "parent", partnerId = PartnerId(company, null) };
        await SavedAsync(app, id, PartnerId(company, null), Single("0", Child("Marc", gifts: new { on = "2020-01-01", amount = "1" })));
        await SavedAsync(app, id, PartnerId(company, app.AdultA), Single(null, jeanne));

        var preview = await JsonAsync(await app.RawAsync(app.AdultA, HttpMethod.Get, $"{Companies}/{id}/deletion"));
        Assert.Equal(2, preview.GetProperty("removes").EnumerateArray().Single(r => S(r, "key") == "partner_families").GetProperty("count").GetInt32());
        var deleted = await app.RawAsync(app.AdultA, HttpMethod.Delete, $"{Companies}/{id}?version={preview.GetProperty("version").GetUInt32()}");
        Assert.True(deleted.StatusCode == HttpStatusCode.NoContent, await deleted.Content.ReadAsStringAsync(ct));

        await using var realestate = PostgresFixture.NewRealEstateContext(app.ConnectionString);
        // Two situations, two relatives, one gift.
        var logged = await realestate.Set<AuditEntryRow>().Where(a => a.ItemIds.Contains(id) && a.Entity!.StartsWith("realestate.partner_")).ToListAsync(ct);
        Assert.Equal((5, 5), (logged.Count(a => a.Action == "insert"), logged.Count(a => a.Action == "delete")));
    }
}
