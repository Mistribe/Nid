using Microsoft.EntityFrameworkCore;
using Nid.RealEstate.Application;
using Nid.RealEstate.Contracts;
using NodaTime;
using Npgsql;
using Duration = NodaTime.Duration;

namespace Nid.RealEstate.Infrastructure.Persistence;

public sealed class DvfRunLog(RealEstateDbContext db, IClock clock, DvfOptions options) : IDvfRunLog
{
    private const string UniqueViolation = "23505";

    /// <summary>A run may take every file's timeout, plus one for the metadata and the writes.</summary>
    private Duration AbandonedAfter => Duration.FromTimeSpan(options.FileTimeout * (options.Years + 1));

    public async Task<DvfRunView?> TryStartAsync(CancellationToken ct)
    {
        var now = clock.GetCurrentInstant();
        var stale = now - AbandonedAfter;
        await db.DvfRuns
            .Where(r => r.Status == "running" && r.StartedAt < stale)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Status, "failed")
                .SetProperty(r => r.FinishedAt, (Instant?)now)
                .SetProperty(r => r.Message, "The run did not finish within its time window."), ct);

        var row = new DvfRunRow { Id = Guid.CreateVersion7(), StartedAt = now, Status = "running" };
        db.DvfRuns.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: UniqueViolation })
        {
            db.Entry(row).State = EntityState.Detached;
            return null;
        }

        db.Entry(row).State = EntityState.Detached;
        return ToView(row);
    }

    public async Task FinishAsync(DvfRunView run, CancellationToken ct)
    {
        var finishedAt = run.FinishedAt;
        await db.DvfRuns.Where(r => r.Id == run.Id).ExecuteUpdateAsync(s => s
            .SetProperty(r => r.Status, run.Status)
            .SetProperty(r => r.FinishedAt, finishedAt)
            .SetProperty(r => r.Located, run.Located)
            .SetProperty(r => r.Files, run.Files)
            .SetProperty(r => r.Sales, run.Sales)
            .SetProperty(r => r.Message, run.Message), ct);
    }

    public Task<bool> IsRunningAsync(CancellationToken ct) => db.DvfRuns.AnyAsync(r => r.Status == "running", ct);

    public async Task<IReadOnlyList<DvfRunView>> RecentAsync(int count, CancellationToken ct)
        => (await db.DvfRuns.AsNoTracking().OrderByDescending(r => r.StartedAt).Take(count).ToListAsync(ct)).Select(ToView).ToList();

    public async Task<(IReadOnlyList<DvfRunView> Items, int Total)> PageAsync(int skip, int take, CancellationToken ct)
    {
        var rows = await db.DvfRuns.AsNoTracking().OrderByDescending(r => r.StartedAt).ThenByDescending(r => r.Id).Skip(skip).Take(take).ToListAsync(ct);
        return (rows.Select(ToView).ToList(), await db.DvfRuns.CountAsync(ct));
    }

    public async Task<int> PurgeBeforeAsync(Instant before, CancellationToken ct)
        => await db.DvfRuns.Where(r => r.StartedAt < before && r.Status != "running").ExecuteDeleteAsync(ct);

    private static DvfRunView ToView(DvfRunRow r) => new(r.Id, r.StartedAt, r.FinishedAt, r.Status, r.Located, r.Files, r.Sales, r.Message);
}
