using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Nid.Core.Contracts;
using Nid.Host.IntegrationTests.Export;
using Nid.Platform.Contracts;
using Nid.RealEstate.Contracts;
using Nid.TestSupport;
using static Nid.Host.IntegrationTests.Import.EnvelopesImportTests;
using static Nid.Host.IntegrationTests.Import.PropertiesImportTests;
using static Nid.TestSupport.CompanyApi;

namespace Nid.Host.IntegrationTests.Import;

/// <summary>SCI spec: the <c>companies</c> section, an SCI whole with its partners and statements.</summary>
public class CompanyImportTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string Partners = """[{"id":"a","person":"adult-1","shares":400},{"id":"b","person":"adult-2","shares":400},{"id":"p","name":"Paul","shares":200}]""";

    private const string First = """
        {"as_of":"2024-12-31","house_value":{"amount":"290000","currency":"EUR"},"loan_balance":{"amount":"110000","currency":"EUR"}}
        """;

    private const string Latest = """
        {"as_of":"2025-10-01","house_value":{"amount":"300000","currency":"EUR"},"loan_balance":{"amount":"100000","currency":"EUR"},
         "owed":[{"partner":"a","amount":{"amount":"10000","currency":"EUR"}}],"note":"Relevé"}
        """;

    private static Dictionary<string, string> File(string partners = Partners, string? statements = null, string visibility = "shared") => new()
    {
        ["persons"] = GoldenFile.Persons,
        ["companies"] = $$"""
            [{"id":"sci-1","name":"SCI Les Tilleuls","house_label":"Maison","visibility":"{{visibility}}","partners":{{partners}},"statements":{{statements ?? $"[{First},{Latest}]"}}}]
            """,
    };

    private static async Task<JsonElement> OnlyAsync(NidApp app, PersonId? reader = null)
    {
        var list = await JsonAsync(app, reader ?? app.AdultA, $"{Companies}?scope=me");
        return await CompanyAsync(app, Assert.Single(list.GetProperty("companies").EnumerateArray()).GetProperty("id").GetGuid(), reader);
    }

    private static async Task ReplaceAsync(NidApp app, Dictionary<string, string> file)
        => await CommitAsync(new ImportClient(app), app, app.AdultA, file, replace: true);

    [Fact]
    public async Task An_SCI_is_created_whole_and_the_same_file_again_is_unchanged()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var client = new ImportClient(app);

        var committed = await CommitAsync(client, app, app.AdultA, File());

        Assert.Equal(new CountsResponse(1, 0, 0), committed.Report!.Sections["companies"]);
        var company = await OnlyAsync(app, app.AdultB);
        Assert.Equal("162000.00", S(company.GetProperty("figures"), "householdPart"));
        Assert.Equal([("400", null, "86000.00"), ("400", null, "76000.00"), ("200", "Paul", "38000.00")],
            company.GetProperty("partners").EnumerateArray().Select(p => (p.GetProperty("shares").GetRawText(), p.GetProperty("name").GetString(), S(p, "total"))));
        Assert.Equal([("2025-10-01", "Relevé"), ("2024-12-31", null)],
            company.GetProperty("statements").EnumerateArray().Select(s => (S(s, "asOf"), s.GetProperty("note").GetString())));

        var again = await CommitAsync(client, app, app.AdultA, File());

        Assert.Equal(new CountsResponse(0, 1, 0), again.Report!.Sections["companies"]);
        Assert.Equal(company.GetProperty("version").GetUInt32(), (await OnlyAsync(app)).GetProperty("version").GetUInt32());
    }

    [Fact]
    public async Task Other_content_is_a_conflict_and_replace_takes_the_files_whole_SCI()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var client = new ImportClient(app);
        await CommitAsync(client, app, app.AdultA, File());
        var id = (await OnlyAsync(app)).GetProperty("id").GetGuid();
        var changed = File(Partners.Replace("Paul", "Jeanne"), $"[{Latest.Replace("300000", "310000")}]");

        var validated = await ValidateAsync(client, app, app.AdultA, changed);
        Assert.Equal([(ImportCodes.Conflict, "companies[0]")], ErrorsOf(validated));
        await client.CancelRawAsync(app.AdultA, validated.Id);
        await ReplaceAsync(app, changed);

        var company = await OnlyAsync(app);
        Assert.Equal((id, "170000.00"), (company.GetProperty("id").GetGuid(), S(company.GetProperty("figures"), "householdPart")));
        Assert.Equal("Jeanne", company.GetProperty("partners")[2].GetProperty("name").GetString());
        Assert.Single(company.GetProperty("statements").EnumerateArray());
    }

    [Theory]
    [InlineData("""[{"id":"p","name":"Paul","shares":200}]""", null, CompanyCodes.InvalidField, "companies[0].partners")]
    [InlineData("""[{"id":"a","person":"adult-1","shares":0}]""", null, CompanyCodes.InvalidField, "companies[0].partners[0].shares")]
    [InlineData("""[{"id":"a","person":"adult-1","shares":1},{"id":"a","name":"Paul","shares":1}]""", null, ImportCodes.DuplicateId, "companies[0].partners[1].id")]
    [InlineData("""[{"id":"a","person":"adult-9","shares":1}]""", null, ImportCodes.UnresolvedReference, "companies[0].partners[0].person")]
    [InlineData(Partners, "[]", ImportCodes.InvalidValue, "companies[0].statements")]
    [InlineData(Partners, $"[{First},{First}]", CompanyCodes.StatementExists, "companies[0].statements[1].as_of")]
    [InlineData(Partners, """[{"as_of":"2025-10-01","house_value":{"amount":"0","currency":"EUR"},"loan_balance":{"amount":"0","currency":"EUR"}}]""",
        CompanyCodes.InvalidField, "companies[0].statements[0].house_value.amount")]
    [InlineData(Partners, """[{"as_of":"2025-10-16","house_value":{"amount":"1","currency":"EUR"},"loan_balance":{"amount":"0","currency":"EUR"}}]""",
        CompanyCodes.InvalidField, "companies[0].statements[0].as_of")]
    [InlineData(Partners, """[{"as_of":"2025-10-01","house_value":{"amount":"1","currency":"USD"},"loan_balance":{"amount":"0","currency":"EUR"}}]""",
        CoreFactCodes.CurrencyMismatch, "companies[0].statements[0].house_value.currency")]
    [InlineData(Partners, """[{"as_of":"2025-10-01","house_value":{"amount":"1","currency":"EUR"},"loan_balance":{"amount":"0","currency":"EUR"},"owed":[{"partner":"z","amount":{"amount":"1","currency":"EUR"}}]}]""",
        ImportCodes.UnresolvedReference, "companies[0].statements[0].owed[0].partner")]
    public async Task A_wrong_SCI_is_refused_at_its_member(string partners, string? statements, string code, string path)
    {
        await using var app = await NidApp.StartAsync(fixture);

        var client = new ImportClient(app);
        var session = await client.StartAsync(app.AdultA, Adults(app));
        var file = File(partners, statements);
        await client.PutAsync(app.AdultA, session.Id, "persons", 0, file["persons"]);

        // Refused on receipt, but for what only the whole file and today's date tell.
        var batch = await client.PutAsync(app.AdultA, session.Id, "companies", 0, file["companies"]);
        var issues = batch.Accepted ? (await client.ValidateAsync(app.AdultA, session.Id)).Report!.Issues : batch.Issues;

        Assert.Equal([(code, path)], issues.Select(x => (x.Code, x.Path)));
    }

    [Fact]
    public async Task An_editor_who_is_not_a_partner_replaces_the_statements_but_not_the_partners()
    {
        await using var app = await NidApp.StartAsync(fixture);
        const string partners = """[{"id":"b","person":"adult-2","shares":400},{"id":"p","name":"Paul","shares":200}]""";
        var id = await NewCompanyAsync(app, Body(Statement("2025-10-01"), "shared", Partner(app.AdultB, 400), Outside("Paul", 200)), app.AdultB);
        var file = File(partners, $"[{First}]");
        file["companies"] = file["companies"].Replace("\"visibility\"", "\"share_level\":\"edit\",\"visibility\"");
        await using (var estate = PostgresFixture.NewRealEstateContext(app.ConnectionString))
        {
            // As if Alice had imported it and then left its partners: a file never creates one for the other adult alone.
            var row = await estate.Companies.SingleAsync(c => c.ItemId == id, TestContext.Current.CancellationToken);
            (row.ImportRef, row.ImportHash, row.ImportedBy) = ("sci-1", new string('0', 64), app.AdultA.Value);
            await estate.SaveChangesAsync(TestContext.Current.CancellationToken);
        }
        await using (var core = PostgresFixture.NewCoreContext(app.ConnectionString))
        {
            (await core.Items.SingleAsync(i => i.Id == id, TestContext.Current.CancellationToken)).ShareLevel = "edit";
            await core.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await ReplaceAsync(app, file);
        Assert.Equal("2024-12-31", S((await OnlyAsync(app, app.AdultB)).GetProperty("figures"), "asOf"));

        var client = new ImportClient(app);
        var moved = new Dictionary<string, string>(file) { ["companies"] = file["companies"].Replace("\"shares\":200", "\"shares\":300") };
        var refused = await ValidateAsync(client, app, app.AdultA, moved, replace: true);
        Assert.Equal([(ImportCodes.NotPermitted, "companies[0].partners")], ErrorsOf(refused));
    }

    [Fact]
    public async Task An_SCI_the_reader_cannot_see_is_not_in_their_file()
    {
        await using var app = await NidApp.StartAsync(fixture);
        await NewCompanyAsync(app, Body(Statement("2025-10-01"), "private", Partner(app.AdultB, 400), Outside("Paul", 600)), app.AdultB);

        Assert.Empty((await new ExportClient(app).ExportAllAsync(app.AdultA))["companies"]);
        Assert.Single((await new ExportClient(app).ExportAllAsync(app.AdultB))["companies"]);
    }
}
