using Nid.RealEstate.Contracts;
using Nid.RealEstate.Infrastructure.Persistence;
using Nid.TestSupport;
using NodaTime;

namespace Nid.RealEstate.IntegrationTests;

/// <summary>#11: a run lives as long as its files may take, not an hour.</summary>
public class DvfRunLogTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly Instant Start = Instant.FromUtc(2026, 12, 1, 4, 0);

    private sealed class FixedClock(Instant now) : IClock
    {
        public Instant GetCurrentInstant() => now;
    }

    private static DvfRunLog Log(string connectionString, Instant now)
        => new(PostgresFixture.NewRealEstateContext(connectionString), new FixedClock(now), new DvfOptions());

    [Fact]
    public async Task A_run_is_abandoned_only_past_its_files_window()
    {
        var ct = TestContext.Current.CancellationToken;
        var connection = await fixture.NewConnectionStringAsync();
        var first = await Log(connection, Start).TryStartAsync(ct);
        Assert.NotNull(first);

        Assert.Null(await Log(connection, Start + Duration.FromHours(2)).TryStartAsync(ct));
        Assert.True(await Log(connection, Start).IsRunningAsync(ct));

        var second = await Log(connection, Start + Duration.FromHours(4)).TryStartAsync(ct);
        Assert.NotNull(second);
        var runs = await Log(connection, Start).RecentAsync(5, ct);
        Assert.Equal(["failed", "running"], runs.Select(r => r.Status).Order().ToList());
        Assert.Equal(first.Id, runs.Single(r => r.Status == "failed").Id);
    }
}
