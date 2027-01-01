using System.Net;
using System.Text.Json;
using Nid.Core.Contracts;
using Nid.RealEstate.Contracts;
using Nid.TestSupport;
using static Nid.TestSupport.CompanyApi;
using static Nid.TestSupport.LoanApi;

namespace Nid.RealEstate.IntegrationTests;

/// <summary>SCI spec, « Rules »: recording an SCI over HTTP. Alice is adult A, Bob adult B, Léa the child, Paul is outside the household.</summary>
public class CompanyEndpointTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static JsonElement Line(JsonElement company, PersonId person)
        => company.GetProperty("partners").EnumerateArray().Single(p => p.GetProperty("personId").ValueKind == JsonValueKind.String && p.GetProperty("personId").GetGuid() == person.Value);

    private static JsonElement Line(JsonElement company, string name)
        => company.GetProperty("partners").EnumerateArray().Single(p => S(p, "name") == name);

    private static Guid StatementId(JsonElement company, int at) => company.GetProperty("statements")[at].GetProperty("id").GetGuid();

    private static uint Version(JsonElement company) => company.GetProperty("version").GetUInt32();

    /// <summary>The partners as read, ready to send back; <paramref name="shares"/> gives the new number of shares, null leaves the partner out.</summary>
    private static object[] Partners(JsonElement company, Func<JsonElement, int?> shares)
        => company.GetProperty("partners").EnumerateArray().Where(p => shares(p) is not null)
            .Select(p => (object)new { id = p.GetProperty("id"), personId = p.GetProperty("personId"), name = p.GetProperty("name"), shares = shares(p) }).ToArray();

    private static int Shares(JsonElement partner) => partner.GetProperty("shares").GetInt32();

    private static Task<HttpResponseMessage> EditAsync(NidApp app, Guid id, uint version, object[]? partners, PersonId? actor = null)
        => app.RawAsync(actor ?? app.AdultA, HttpMethod.Patch, $"{Companies}/{id}", new { version, name = "SCI Les Tilleuls", houseLabel = "Maison", partners });

    private static Task<HttpResponseMessage> StateAsync(NidApp app, Guid id, uint version, Dictionary<string, object?> statement, PersonId? actor = null, Guid? replaces = null)
    {
        statement["version"] = version;
        return app.RawAsync(actor ?? app.AdultA, replaces is null ? HttpMethod.Post : HttpMethod.Put, $"{Companies}/{id}/statements{(replaces is { } s ? $"/{s}" : "")}", statement);
    }

    private static async Task OkAsync(HttpResponseMessage response)
        => Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");

    [Fact]
    public async Task The_spec_example_reads_back()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await NewCompanyAsync(app, Tilleuls(app));

        var company = await CompanyAsync(app, id, app.AdultB);
        var figures = company.GetProperty("figures");
        Assert.Equal(("190000.00", "162000.00", "10000.00", "2025-10-01"),
            (S(figures, "sharesValue"), S(figures, "householdPart"), S(figures, "owedTotal"), S(figures, "asOf")));
        Assert.Equal(("76000.00", "10000.00", "86000.00"),
            (S(Line(company, app.AdultA), "sharesValue"), S(Line(company, app.AdultA), "owed"), S(Line(company, app.AdultA), "total")));
        Assert.Equal(("20", "38000.00"), (S(Line(company, "Paul"), "percent"), S(Line(company, "Paul"), "total")));
        Assert.Empty(company.GetProperty("warnings").EnumerateArray());
        var owed = Assert.Single(Only(company, "statements").GetProperty("owed").EnumerateArray());
        Assert.Equal(Line(company, app.AdultA).GetProperty("id").GetGuid(), owed.GetProperty("partnerId").GetGuid());

        var row = Only(await JsonAsync(await app.RawAsync(app.AdultA, HttpMethod.Get, Companies)), "companies");
        Assert.Equal((id, "162000.00", "2025-10-01", false),
            (row.GetProperty("id").GetGuid(), S(row, "householdPart"), S(row, "asOf"), row.GetProperty("stale").GetBoolean()));
    }

    [Fact]
    public async Task A_creation_without_a_valid_household_partner_is_refused_on_the_partners()
    {
        await using var app = await NidApp.StartAsync(fixture);
        async Task<(HttpStatusCode, string?, string?)> CreateAsync(params Dictionary<string, object?>[] partners)
            => await RefusalAsync(await app.RawAsync(app.AdultA, HttpMethod.Post, Companies, Body(Statement("2025-10-01"), "shared", partners)));

        Assert.Equal((HttpStatusCode.UnprocessableEntity, CompanyCodes.InvalidField, "partners"), await CreateAsync(Outside("Paul", 100)));
        Assert.Equal((HttpStatusCode.UnprocessableEntity, CompanyCodes.InvalidField, "partners[0].shares"), await CreateAsync(Partner(app.AdultA, 0)));
        Assert.Equal((HttpStatusCode.UnprocessableEntity, CompanyCodes.InvalidField, "partners"), await CreateAsync(Partner(app.AdultA, 5), Partner(app.AdultA, 5)));
    }

    [Fact]
    public async Task Its_owners_are_the_household_partners()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await NewCompanyAsync(app, Tilleuls(app));
        static Dictionary<Guid, int> Owners(JsonElement c)
            => c.GetProperty("owners").EnumerateArray().ToDictionary(o => o.GetProperty("personId").GetGuid(), o => o.GetProperty("shareBp").GetInt32());

        var company = await CompanyAsync(app, id);
        Assert.Equal((5_000, 5_000), (Owners(company)[app.AdultA.Value], Owners(company)[app.AdultB.Value]));

        var alice = Line(company, app.AdultA).GetProperty("id").GetGuid();
        var bob = Line(company, app.AdultB).GetProperty("id").GetGuid();
        await OkAsync(await EditAsync(app, id, Version(company),
            Partners(company, p => p.GetProperty("id").GetGuid() == alice ? 300 : p.GetProperty("id").GetGuid() == bob ? 100 : Shares(p))));

        company = await CompanyAsync(app, id);
        Assert.Equal((7_500, 2_500), (Owners(company)[app.AdultA.Value], Owners(company)[app.AdultB.Value]));
        Assert.Equal("10000.00", S(Line(company, app.AdultA), "owed")); // matched by id: the sum owed stays hers
    }

    [Fact]
    public async Task Two_partners_exchanged_in_one_edit_are_saved()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await NewCompanyAsync(app, Body(Statement("2025-10-01"), "shared", Partner(app.AdultA, 300), Partner(app.AdultB, 700)));
        var company = await CompanyAsync(app, id);

        await OkAsync(await EditAsync(app, id, Version(company),
        [
            new { id = Line(company, app.AdultA).GetProperty("id"), personId = app.AdultB.Value, shares = 300 },
            new { id = Line(company, app.AdultB).GetProperty("id"), personId = app.AdultA.Value, shares = 700 },
        ]));

        Assert.Equal(700, Shares(Line(await CompanyAsync(app, id), app.AdultA)));
    }

    [Fact]
    public async Task A_partner_still_owed_money_cannot_become_someone_else()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await NewCompanyAsync(app, Tilleuls(app));
        var company = await CompanyAsync(app, id);
        object[] Given(JsonElement read) =>
        [
            new { id = Line(read, app.AdultA).GetProperty("id"), name = "Jeanne", shares = 400 },
            new { id = Line(read, app.AdultB).GetProperty("id"), personId = app.AdultB.Value, shares = 400 },
            new { id = Line(read, "Paul").GetProperty("id"), name = "Paul", shares = 200 },
        ];

        var refused = await EditAsync(app, id, Version(company), Given(company));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Contains("realestate.partner_owed", await refused.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);

        // Owed only in an older statement: she leaves with that sum, the newcomer never lent it.
        await OkAsync(await StateAsync(app, id, Version(company), Statement("2025-10-10")));
        company = await CompanyAsync(app, id);
        await OkAsync(await EditAsync(app, id, Version(company), Given(company)));
        Assert.All((await CompanyAsync(app, id)).GetProperty("statements").EnumerateArray(), s => Assert.Empty(s.GetProperty("owed").EnumerateArray()));
    }

    [Fact]
    public async Task A_private_SCI_is_not_found_by_the_other_adult()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await NewCompanyAsync(app, Body(Statement("2025-10-01"), "private", Partner(app.AdultA, 400), Outside("Paul", 600)));

        Assert.Equal(HttpStatusCode.NotFound, (await app.RawAsync(app.AdultB, HttpMethod.Get, $"{Companies}/{id}")).StatusCode);
        Assert.Empty((await JsonAsync(await app.RawAsync(app.AdultB, HttpMethod.Get, Companies))).GetProperty("companies").EnumerateArray());
    }

    [Fact]
    public async Task A_second_household_partner_cannot_join_a_private_SCI()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await NewCompanyAsync(app, Body(Statement("2025-10-01"), "private", Partner(app.AdultA, 400), Outside("Paul", 600)));
        var company = await CompanyAsync(app, id);

        var refused = await RefusalAsync(await EditAsync(app, id, Version(company), [.. Partners(company, p => Shares(p) + 1), Partner(app.AdultB, 1)]));

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "partners"), (refused.Status, refused.Path));
        Assert.Equal([400, 600], (await CompanyAsync(app, id)).GetProperty("partners").EnumerateArray().Select(Shares));
    }

    [Fact]
    public async Task A_childs_SCI_is_written_by_both_adults()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await NewCompanyAsync(app, Body(Statement("2025-10-01"), "shared", Partner(app.Dependent, 10), Outside("Paul", 90)));

        await OkAsync(await StateAsync(app, id, Version(await CompanyAsync(app, id)), Statement("2024-10-01"), app.AdultA));
        await OkAsync(await StateAsync(app, id, Version(await CompanyAsync(app, id)), Statement("2023-10-01"), app.AdultB));

        Assert.Equal(["2025-10-01", "2024-10-01", "2023-10-01"],
            (await CompanyAsync(app, id)).GetProperty("statements").EnumerateArray().Select(s => S(s, "asOf")));
    }

    [Fact]
    public async Task An_editor_who_is_not_a_partner_changes_a_statement_but_not_the_partners()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var body = Body(Statement("2025-10-01"), "shared", Partner(app.AdultA, 400), Outside("Paul", 600));
        body["shareLevel"] = "edit";
        var id = await NewCompanyAsync(app, body);
        var company = await CompanyAsync(app, id, app.AdultB);
        Assert.Equal((true, false), (company.GetProperty("canWrite").GetBoolean(), company.GetProperty("canChangePartners").GetBoolean()));

        await OkAsync(await StateAsync(app, id, Version(company), Statement("2024-10-01"), app.AdultB));
        company = await CompanyAsync(app, id, app.AdultB);
        var refused = await EditAsync(app, id, Version(company), Partners(company, p => S(p, "name") == "Paul" ? 500 : Shares(p)), app.AdultB);

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        await OkAsync(await EditAsync(app, id, Version(company), Partners(company, p => Shares(p)), app.AdultB)); // the same partners are no change
        Assert.Equal(600, Shares(Line(await CompanyAsync(app, id), "Paul")));
    }

    [Fact]
    public async Task A_stale_version_is_refused_on_every_write()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await NewCompanyAsync(app, Tilleuls(app));
        var old = Version(await CompanyAsync(app, id));
        await OkAsync(await StateAsync(app, id, old, Statement("2024-10-01")));
        var statement = StatementId(await CompanyAsync(app, id), 1);

        foreach (var response in new[]
                 {
                     await EditAsync(app, id, old, null), await StateAsync(app, id, old, Statement("2023-10-01")),
                     await StateAsync(app, id, old, Statement("2024-10-02"), replaces: statement),
                     await app.RawAsync(app.AdultA, HttpMethod.Delete, $"{Companies}/{id}/statements/{statement}?version={old}"),
                 })
        {
            var refused = await RefusalAsync(response);
            Assert.Equal((HttpStatusCode.Conflict, CompanyCodes.Conflict), (refused.Status, refused.Code));
        }
    }

    [Fact]
    public async Task A_partner_still_owed_money_stays()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var paul = Outside("Paul", 200);
        var id = await NewCompanyAsync(app, Body(Statement("2025-10-01", owed: Owed(paul, "5000")), "shared", Partner(app.AdultA, 800), paul));
        var company = await CompanyAsync(app, id);
        object[] WithoutPaul() => Partners(company, p => S(p, "name") == "Paul" ? null : Shares(p));

        var refused = await RefusalAsync(await EditAsync(app, id, Version(company), WithoutPaul()));
        Assert.Equal((HttpStatusCode.UnprocessableEntity, CompanyCodes.PartnerOwed, "partners"), refused);

        await OkAsync(await StateAsync(app, id, Version(company), Statement("2025-10-10"))); // now owed only in the older one
        company = await CompanyAsync(app, id);
        await OkAsync(await EditAsync(app, id, Version(company), WithoutPaul()));
        Assert.All((await CompanyAsync(app, id)).GetProperty("statements").EnumerateArray(), s => Assert.Empty(s.GetProperty("owed").EnumerateArray()));
    }

    [Fact]
    public async Task The_last_statement_stays_and_a_day_has_only_one()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await NewCompanyAsync(app, Tilleuls(app));
        var company = await CompanyAsync(app, id);
        var first = StatementId(company, 0);

        var last = await RefusalAsync(await app.RawAsync(app.AdultA, HttpMethod.Delete, $"{Companies}/{id}/statements/{first}?version={Version(company)}"));
        Assert.Equal((HttpStatusCode.UnprocessableEntity, CompanyCodes.LastStatement), (last.Status, last.Code));
        Assert.Equal((HttpStatusCode.UnprocessableEntity, CompanyCodes.StatementExists, "asOf"),
            await RefusalAsync(await StateAsync(app, id, Version(company), Statement("2025-10-01"))));

        await OkAsync(await StateAsync(app, id, Version(company), Statement("2025-10-01", house: "310000"), replaces: first)); // its own date is free
        await OkAsync(await StateAsync(app, id, Version(await CompanyAsync(app, id)), Statement("2025-10-10")));
        await OkAsync(await app.RawAsync(app.AdultA, HttpMethod.Delete, $"{Companies}/{id}/statements/{first}?version={Version(await CompanyAsync(app, id))}"));
        Assert.Equal("2025-10-10", S(Only(await CompanyAsync(app, id), "statements"), "asOf"));
    }

    [Fact]
    public async Task A_negative_or_old_SCI_says_so_and_archiving_keeps_it_listed()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await NewCompanyAsync(app, Body(Statement("2024-01-01", house: "50000", loan: "80000"), "shared", Partner(app.AdultA, 1)));

        var company = await CompanyAsync(app, id);
        Assert.Equal(["company_negative", "valuation_stale"], company.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()));
        Assert.Equal("-30000.00", S(company.GetProperty("figures"), "householdPart"));

        await OkAsync(await app.RawAsync(app.AdultA, HttpMethod.Post, $"{Companies}/{id}/archive"));
        Assert.True(Only(await JsonAsync(await app.RawAsync(app.AdultA, HttpMethod.Get, Companies)), "companies").GetProperty("archived").GetBoolean());
        await OkAsync(await app.RawAsync(app.AdultA, HttpMethod.Post, $"{Companies}/{id}/unarchive"));
        Assert.False((await CompanyAsync(app, id)).GetProperty("archived").GetBoolean());
    }
}
