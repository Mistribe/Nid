using Nid.Platform.Contracts;
using Nid.RealEstate.Application;

namespace Nid.RealEstate.Infrastructure.Persistence;

public sealed class DvfSyncHealth(IDvfRunLog runs) : ISyncHealth
{
    public async Task<SyncState?> ReadAsync(CancellationToken ct)
        => SyncState.FromRuns("dvf", (await runs.RecentAsync(100, ct)).Select(r => (r.Status == "running", r.Status == "succeeded", r.FinishedAt ?? r.StartedAt)));
}
