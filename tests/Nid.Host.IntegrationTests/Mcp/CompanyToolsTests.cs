using System.Text.Json;
using Nid.Core.Contracts;
using Nid.Host.IntegrationTests.Admin;
using Nid.TestSupport;
using static Nid.TestSupport.CompanyApi;

namespace Nid.Host.IntegrationTests.Mcp;

/// <summary>SCI spec, « Ownership and access »: the assistant reads an SCI, never the name of a partner outside the household.</summary>
public class CompanyToolsTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task An_outside_partners_name_never_leaves()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var alice = Partner(app.AdultA, 400);
        var id = await NewCompanyAsync(app, Body(Statement("2025-10-01", owed: Owed(alice, "10000")), "shared",
            alice, Outside("Paul", 100), Partner(app.AdultB, 400), Outside("Jeanne", 100)));
        await using var client = await McpHarness.ClientAsync(app, (await TokenApi.CreateAsync(app, app.AdultA, TokenPresets.Read)).Secret);

        var list = McpHarness.TextOf(await client.CallToolAsync("list_companies", cancellationToken: TestContext.Current.CancellationToken));
        var one = McpHarness.TextOf(await client.CallToolAsync("get_company", new Dictionary<string, object?> { ["id"] = id },
            cancellationToken: TestContext.Current.CancellationToken));

        Assert.All([list, one], text =>
        {
            Assert.Contains(id.ToString(), text);
            Assert.DoesNotContain("Paul", text);
            Assert.DoesNotContain("Jeanne", text);
        });
        var partners = JsonDocument.Parse(one).RootElement.GetProperty("partners").EnumerateArray().ToList();
        Assert.Equal([null, "Outside partner 1", null, "Outside partner 2"], partners.Select(p => p.GetProperty("name").GetString()));
        Assert.Equal("86000.00", partners[0].GetProperty("total").GetString());
    }
}
