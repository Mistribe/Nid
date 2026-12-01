using Nid.Core.Contracts;
using Nid.Platform.Contracts;
using Nid.RealEstate.Contracts;
using UnambitiousFx.Functional;
using UnambitiousFx.Functional.Failures;
using UnambitiousFx.Synapse.Abstractions;

namespace Nid.RealEstate.Application.Dvf;

/// <summary>Sent by the <c>dvf-weekly</c> job as the system actor, who is admin.</summary>
public sealed record CollectDvfCommand : ICommand<DvfRunView>, IAdminOnly;

public sealed record RequestDvfSyncCommand : ICommand<DvfSyncRequested>, IAdminOnly;

public sealed record GetDvfRunsQuery(int? Page) : IQuery<DvfRunPage>, IAdminOnly;

public sealed record GetDvfDepartementsQuery : IQuery<DvfDepartementList>, IAdminOnly;

[RequestHandler<CollectDvfCommand, DvfRunView>]
public sealed class CollectDvfHandler(DvfCollector collector) : IRequestHandler<CollectDvfCommand, DvfRunView>
{
    public async ValueTask<Result<DvfRunView>> HandleAsync(CollectDvfCommand command, CancellationToken ct = default)
        => await collector.CollectAsync(ct);
}

[RequestHandler<RequestDvfSyncCommand, DvfSyncRequested>]
public sealed class RequestDvfSyncHandler(IDvfRunLog runs, IHouseholdSettings settings, IDvfJobTrigger trigger)
    : IRequestHandler<RequestDvfSyncCommand, DvfSyncRequested>
{
    public async ValueTask<Result<DvfSyncRequested>> HandleAsync(RequestDvfSyncCommand command, CancellationToken ct = default)
    {
        if (await runs.IsRunningAsync(ct))
            return Result.Failure<DvfSyncRequested>(new ConflictFailure("A public sales load is already running.") { Code = DvfCodes.SyncRunning });
        if (!(await settings.ReadAsync(ct)).DvfEnabled)
            return Result.Failure<DvfSyncRequested>(new ConflictFailure("Public sales data is turned off for this household.") { Code = DvfCodes.Disabled });

        var triggered = await trigger.TriggerAsync(ct);
        return triggered.TryGetFailure(out var failure)
            ? Result.Failure<DvfSyncRequested>(failure!)
            : Result.Success(new DvfSyncRequested(true));
    }
}

[RequestHandler<GetDvfRunsQuery, DvfRunPage>]
public sealed class GetDvfRunsHandler(IDvfRunLog runs) : IRequestHandler<GetDvfRunsQuery, DvfRunPage>
{
    public async ValueTask<Result<DvfRunPage>> HandleAsync(GetDvfRunsQuery query, CancellationToken ct = default)
    {
        var (page, skip) = ListPage.Of(query.Page, DvfRunPage.PageSize);
        var (items, total) = await runs.PageAsync(skip, DvfRunPage.PageSize, ct);
        return Result.Success(new DvfRunPage(items, total, page));
    }
}

[RequestHandler<GetDvfDepartementsQuery, DvfDepartementList>]
public sealed class GetDvfDepartementsHandler(IDvfSaleStore store) : IRequestHandler<GetDvfDepartementsQuery, DvfDepartementList>
{
    public async ValueTask<Result<DvfDepartementList>> HandleAsync(GetDvfDepartementsQuery query, CancellationToken ct = default)
        => Result.Success(new DvfDepartementList(await store.SummaryAsync(ct)));
}
