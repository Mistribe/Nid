using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Nid.Platform.Infrastructure.Audit;
using Nid.TestSupport;
using static Nid.TestSupport.CompanyApi;
using static Nid.TestSupport.LoanApi;

namespace Nid.RealEstate.IntegrationTests;

/// <summary>SCI spec, « Delete »: an SCI goes with its partners and statements, after a preview, every row in the write log.</summary>
public class CompanyDeleteTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task An_SCI_goes_with_its_partners_and_statements_and_every_row_is_logged()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var app = await NidApp.StartAsync(fixture);
        var id = await NewCompanyAsync(app, Tilleuls(app));

        var preview = await JsonAsync(await app.RawAsync(app.AdultA, HttpMethod.Get, $"{Companies}/{id}/deletion"));
        var removes = preview.GetProperty("removes").EnumerateArray().ToDictionary(r => S(r, "key")!, r => r.GetProperty("count").GetInt32());
        Assert.Equal((3, 1), (removes["company_partners"], removes["company_statements"]));
        Assert.Empty(preview.GetProperty("blockers").EnumerateArray());

        var deleted = await app.RawAsync(app.AdultA, HttpMethod.Delete, $"{Companies}/{id}?version={preview.GetProperty("version").GetUInt32()}");
        Assert.True(deleted.StatusCode == HttpStatusCode.NoContent, await deleted.Content.ReadAsStringAsync(ct));

        await using var realestate = PostgresFixture.NewRealEstateContext(app.ConnectionString);
        Assert.False(await realestate.Companies.AnyAsync(ct) || await realestate.CompanyPartners.AnyAsync(ct)
                     || await realestate.CompanyStatements.AnyAsync(ct) || await realestate.CompanyPartnerAccounts.AnyAsync(ct));
        // Created then deleted: the SCI, three partners, one statement, one sum owed.
        var logged = await realestate.Set<AuditEntryRow>().Where(a => a.ItemIds.Contains(id) && a.Entity!.StartsWith("realestate.company")).ToListAsync(ct);
        Assert.Equal(6, logged.Count(a => a.Action == "insert"));
        Assert.Equal(6, logged.Count(a => a.Action == "delete"));
    }
}
