using Nid.Assets.Contracts;
using Nid.Assets.Domain;
using Nid.Core.Contracts;
using NodaTime;
using UnambitiousFx.Functional;

namespace Nid.Assets.Application;

/// <summary>
/// #651: each visible open vehicle's next technical inspection (<see cref="VehicleInspection.Next"/>) and next service dated in
/// [<c>today</c>, <c>until</c>], milestones of the vehicle, never with an amount. A date already past is not listed, as no module lists
/// one: the vehicle's page says the inspection is overdue. Batched reads: the assets, the items and the costs read once for all.
/// </summary>
public sealed class AssetsUpcoming(IVisibleItems visible, IItemRegistry items, IAssetRecordStore assets, IFlows flows) : IUpcomingEvents
{
    private static readonly HashSet<FlowKind> Expenses = [FlowKind.Expense];

    public async Task<Result<IReadOnlyList<UpcomingEvent>>> UpcomingAsync(PersonId reader, VisibilityScope scope, LocalDate today, LocalDate until, CancellationToken ct)
    {
        var vehicles = (await assets.FindManyAsync((await visible.ForAsync(reader, scope, ct)).ToList(), ct))
            .Where(a => a.Details.Kind == AssetKinds.Vehicle).ToList();
        var ids = vehicles.Select(v => v.ItemId).ToList();
        var accesses = await items.FindManyAsync(ids, ct);
        var read = await flows.ListManyAsync(ids, AssetCheck.Everything, Expenses, ct);
        if (!read.TryGetValue(out var costs))
            return Result.Failure<IReadOnlyList<UpcomingEvent>>(read.TryGetFailure(out var failure) ? failure! : throw new InvalidOperationException());

        var events = new List<UpcomingEvent>();
        foreach (var vehicle in vehicles)
        {
            if (!accesses.TryGetValue(vehicle.ItemId, out var item) || item.ArchivedAt is not null)
                continue;
            var d = vehicle.Details;
            var inspection = VehicleInspection.Next(d.NextInspectionOn, d.RegisteredOn, AssetViews.LastInspection(costs!.GetValueOrDefault(vehicle.ItemId) ?? []))?.On;
            if (inspection >= today && inspection <= until)
                events.Add(new UpcomingEvent(inspection.Value, UpcomingKinds.VehicleInspection, vehicle.ItemId, CalendarModules.Assets, item.DisplayName, null, null));
            if (d.NextServiceOn >= today && d.NextServiceOn <= until)
                events.Add(new UpcomingEvent(d.NextServiceOn.Value, UpcomingKinds.VehicleService, vehicle.ItemId, CalendarModules.Assets, item.DisplayName, null, null));
        }
        return Result.Success<IReadOnlyList<UpcomingEvent>>(events);
    }
}

/// <summary>#651: the event kinds of the vehicles (<see cref="AssetsUpcoming"/>), in the dashboard's words (web/src/locales/fr.json, dashboard.upcoming).</summary>
public sealed class AssetsUpcomingKinds : IUpcomingKinds
{
    public IReadOnlyList<UpcomingKind> Kinds { get; } =
    [
        new(UpcomingKinds.VehicleInspection, UpcomingCadence.Milestone, _ => "Contrôle technique"),
        new(UpcomingKinds.VehicleService, UpcomingCadence.Milestone, _ => "Entretien du véhicule"),
    ];
}
