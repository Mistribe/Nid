using System.Net;
using System.Text.Json.Nodes;
using Nid.Host.Demo;
using Nid.Host.IntegrationTests.Import;
using Nid.TestSupport;

namespace Nid.Host.IntegrationTests.BatchedReads;

/// <summary>
/// What the commit of an import costs in round trips: the demo loads its household every night on a small host whose database is a
/// network away, inside the import's time limit. The facts of an item, the bank links and the holdings' rows are each written together.
/// </summary>
public class ImportCommandCountTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    /// <summary>
    /// 856 when it was set (4,838 before the writes were grouped). One round trip per value (150), flow (164) or bank link (110) of the
    /// file would pass it; an item more in the file costs some 10, so the bound moves with the demo household, never with its history.
    /// </summary>
    private const int Bound = 900;

    [Fact]
    public async Task The_demo_household_commits_within_its_bound()
    {
        var (commands, savepoints) = (new CommandCounter(), new SavepointCounter());
        await using var app = await NidApp.StartAsync(fixture, services => CommandCountTests.Count(services, commands, savepoints));
        var client = new ImportClient(app);
        // The file's dates end the month before the host's today, as demo mode loads it.
        var today = NidApp.GoldenCaseToday;
        var shift = (today.Year - DemoHousehold.FilesEnd.Year) * 12 + today.Month - DemoHousehold.FilesEnd.Month - 1;
        var sections = DemoHousehold.Read("alice.nid.json", shift).Where(p => p.Value is JsonArray).ToDictionary(p => p.Key, p => p.Value!.ToJsonString());
        var adults = new Dictionary<string, Guid> { ["adult-1"] = app.AdultA.Value, ["adult-2"] = app.AdultB.Value };
        var session = await client.RunAsync(app.AdultA, adults, sections);
        Assert.Equal("validated", session.State);

        commands.Reset();
        savepoints.Reset();
        var committed = await client.CommitRawAsync(app.AdultA, session.Id);

        Assert.True(committed.StatusCode == HttpStatusCode.OK, await committed.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var total = commands.Count + savepoints.Count;
        Assert.True(total <= Bound, $"The commit made {total} round trips ({commands.Count} commands, {savepoints.Count} savepoints), over {Bound}.");
        Assert.True(commands.Count > 100, "The commands of the commit are counted.");
    }
}
