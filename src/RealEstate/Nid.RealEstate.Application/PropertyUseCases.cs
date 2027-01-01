using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Nid.Core.Contracts;
using Nid.Platform.Contracts;
using Nid.RealEstate.Contracts;
using Nid.RealEstate.Domain;
using NodaTime;
using UnambitiousFx.Functional;
using UnambitiousFx.Synapse.Abstractions;

namespace Nid.RealEstate.Application;

/// <summary>Spec 3C1 §4: <c>scope</c> is the Foyer / Moi selector; archived properties only when asked for, out of every total.</summary>
public sealed record ListPropertiesQuery(VisibilityScope Scope, bool IncludeArchived = false) : IQuery<PropertyList>;

public sealed record GetPropertyQuery(ItemId ItemId) : IQuery<PropertyDetail>, IItemScoped
{
    public AccessKind Access => AccessKind.Read;
}

/// <summary>Spec 3C1 §4: open to every adult (<c>ICreatesItem</c>); owners, visibility and currency never change afterwards.</summary>
public sealed record CreatePropertyCommand(
    string Name, Currency Currency, Visibility Visibility, IReadOnlyList<OwnerShare> Owners, PropertyDetails Details,
    ShareLevel ShareLevel = ShareLevel.View) : ICommand<ItemId>, ICreatesItem, ITransactional;

/// <summary>A PATCH: a null field is left as it is; <c>Clear*</c> empties an optional one.</summary>
public sealed record PropertyChange(
    PropertyType? Type = null, LocalDate? PurchaseDate = null, decimal? PurchasePrice = null, decimal? NotaryFees = null,
    decimal? AgencyFees = null, decimal? OtherAcquisitionCosts = null, decimal? SurfaceM2 = null, bool ClearSurfaceM2 = false,
    string? LocationLabel = null, bool ClearLocationLabel = false, PropertyCadence? Cadence = null, int? StaleAfterDays = null,
    bool ClearStaleAfterDays = false, LocalDate? RentalStartsOn = null, bool ClearRentalStartsOn = false, string? Note = null,
    bool ClearNote = false, string? EnergyClass = null, bool ClearEnergyClass = false, string? PostalAddress = null,
    bool ClearPostalAddress = false)
{
    public PropertyDetails ApplyTo(PropertyDetails d) => new(
        Type ?? d.Type, PurchaseDate ?? d.PurchaseDate, PurchasePrice ?? d.PurchasePrice, NotaryFees ?? d.NotaryFees,
        AgencyFees ?? d.AgencyFees, OtherAcquisitionCosts ?? d.OtherAcquisitionCosts,
        ClearSurfaceM2 ? null : SurfaceM2 ?? d.SurfaceM2, ClearLocationLabel ? null : LocationLabel ?? d.LocationLabel,
        Cadence ?? d.Cadence, ClearStaleAfterDays ? null : StaleAfterDays ?? d.StaleAfterDays,
        ClearRentalStartsOn ? null : RentalStartsOn ?? d.RentalStartsOn, ClearNote ? null : Note ?? d.Note,
        ClearEnergyClass ? null : EnergyClass ?? d.EnergyClass, ClearPostalAddress ? null : PostalAddress ?? d.PostalAddress);
}

/// <summary>
/// Spec 3C1 §4: the <paramref name="Version"/> read, and only what changes; the name is the Core item's. #70: <paramref name="Visibility"/>,
/// <paramref name="ShareLevel"/> and <paramref name="Owners"/> null keep the property's.
/// </summary>
public sealed record EditPropertyCommand(ItemId ItemId, string? Name, PropertyChange Change, uint Version,
    Visibility? Visibility = null, ShareLevel? ShareLevel = null, IReadOnlyList<OwnerShare>? Owners = null) : ICommand<ItemId>, IItemScoped, ITransactional
{
    public AccessKind Access => AccessKind.Write;
}

[RequestHandler<ListPropertiesQuery, PropertyList>]
public sealed class ListPropertiesHandler(
    IVisibleItems visible, IItemRegistry items, IPropertyStore properties, PropertyReading reading, IHouseholdCalendar calendar,
    IAccessPolicy policy, IActorAccessor actor, IHouseholdSettings household, IFxRates fx)
    : IRequestHandler<ListPropertiesQuery, PropertyList>
{
    private static readonly StringComparer French = StringComparer.Create(new CultureInfo("fr-FR"), true);

    public async ValueTask<Result<PropertyList>> HandleAsync(ListPropertiesQuery query, CancellationToken ct = default)
    {
        var person = actor.Current!.PersonId!.Value;
        var ids = await visible.ForAsync(person, query.Scope, query.IncludeArchived, ct);
        var today = await calendar.TodayAsync(ct);
        var zone = await calendar.ZoneAsync(ct);

        // Batched reads spec §3: the items, the figures and the write checks, each read once for the list.
        var found = await properties.FindManyAsync(ids.ToList(), ct);
        var accesses = await items.FindManyAsync(found.Select(p => p.ItemId).ToList(), ct);
        var listed = found.Where(p => accesses.ContainsKey(p.ItemId)).Select(p => (Property: p, Item: accesses[p.ItemId])).ToList();
        var read = await reading.ReadManyAsync(listed, person, today, ct);
        if (read.TryGetFailure(out var failure))
            return Result.Failure<PropertyList>(failure!);
        read.TryGetValue(out var reads);
        var writable = await policy.CheckManyAsync(person, listed.Select(l => l.Property.ItemId).ToList(), AccessKind.Write, ct);

        var rows = listed.Select(l => PropertyViews.Summary(l.Item, l.Property, reads![l.Property.ItemId].Figures, writable.Contains(l.Property.ItemId),
                DashboardParts.ArchiveDay(l.Item, zone)))
            // A stable order: the name alone ties on a duplicate (as the loans' list).
            .OrderBy(r => r.Name, French).ThenBy(r => r.Id.Value).ToList();
        var sums = await OwnerGroups.LoadAsync(household, fx, rows.Select(r => r.Currency), today, ct);
        var money = (string? amount) => amount is null ? null : new PropertyMoneyView(amount, sums.Reference.Code);
        var groups = OwnerGroups.Of(rows, r => r.Owners)
            .Select(g => new PropertyGroupView(g.First().Owners, g.Select(r => r.Id.Value).ToList(),
                money(sums.Sum(g.Where(r => r.ArchivedOn is null).Select(r => (r.Value, r.Currency)))),
                money(sums.Sum(g.Where(r => r.ArchivedOn is null).Select(r => (r.NetValue, r.Currency))))))
            .ToList();
        return Result.Success(new PropertyList(rows, groups));
    }
}

[RequestHandler<GetPropertyQuery, PropertyDetail>]
public sealed class GetPropertyHandler(
    IPropertyStore properties, IItemRegistry items, PropertyReading reading, IHouseholdCalendar calendar, IAccessPolicy policy, IActorAccessor actor,
    IIrlStore irl, IInflation inflation, IItemRules rules)
    : IRequestHandler<GetPropertyQuery, PropertyDetail>
{
    public async ValueTask<Result<PropertyDetail>> HandleAsync(GetPropertyQuery query, CancellationToken ct = default)
    {
        var loaded = await PropertyCheck.LoadAsync(properties, items, query.ItemId, ct);
        if (loaded.TryGetFailure(out var failure))
            return Result.Failure<PropertyDetail>(failure!);
        loaded.TryGetValue(out var found);
        var person = actor.Current!.PersonId!.Value;
        var today = await calendar.TodayAsync(ct);
        var read = await reading.ReadAsync(found.Property, found.Item, person, today, ct);
        if (read.TryGetFailure(out failure))
            return Result.Failure<PropertyDetail>(failure!);
        read.TryGetValue(out var r);
        var canWrite = (await policy.CheckAsync(person, query.ItemId, AccessKind.Write, ct)).IsSuccess;
        var zone = await calendar.ZoneAsync(ct);
        return Result.Success(PropertyViews.Detail(found.Item, found.Property, r!, canWrite, canWrite && rules.CanCreate(person, found.Item.Owners),
            Archiving.AsOf(found.Item, zone, today), await irl.ListAsync(ct), await inflation.ReadAsync(ct), DashboardParts.ArchiveDay(found.Item, zone)));
    }
}

[RequestHandler<CreatePropertyCommand, ItemId>]
public sealed class CreatePropertyHandler(IItemRegistry items, IPropertyStore properties, IHouseholdCalendar calendar)
    : IRequestHandler<CreatePropertyCommand, ItemId>
{
    public async ValueTask<Result<ItemId>> HandleAsync(CreatePropertyCommand command, CancellationToken ct = default)
    {
        if ((PropertyRules.Name(command.Name) ?? PropertyRules.Details(command.Details, await calendar.TodayAsync(ct))) is { } refused)
            return Result.Failure<ItemId>(refused);

        var created = await items.CreateAsync(
            new NewItem("realestate", "property", command.Name, command.Visibility, command.Currency.Code, command.Owners, command.ShareLevel), ct);
        if (created.TryGetFailure(out var failure))
            return Result.Failure<ItemId>(FieldErrors.At(failure!, "owners")); // a failure rolls the transaction back: nothing is left
        created.TryGetValue(out var id);
        await properties.CreateAsync(id, command.Details, ct);
        return Result.Success(id);
    }
}

[RequestHandler<EditPropertyCommand, ItemId>]
public sealed class EditPropertyHandler(
    IItemRegistry items, IPropertyStore properties, IHouseholdCalendar calendar, IItemRules rules, IActorAccessor actor,
    IPersonRegistry persons, IUnitOfWork unitOfWork, IServiceScopeFactory scopes, ILogger<EditPropertyHandler> logger)
    : IRequestHandler<EditPropertyCommand, ItemId>
{
    public async ValueTask<Result<ItemId>> HandleAsync(EditPropertyCommand command, CancellationToken ct = default)
    {
        if (command.Name is not null && PropertyRules.Name(command.Name) is { } badName)
            return Result.Failure<ItemId>(badName);
        var today = await calendar.TodayAsync(ct);

        var loaded = await PropertyCheck.LockAsync(properties, items, command.ItemId, ct);
        if (loaded.TryGetFailure(out var failure))
            return Result.Failure<ItemId>(failure!);
        loaded.TryGetValue(out var found);
        if (found.Property.Version != command.Version)
            return Result.Failure<ItemId>(LoanCheck.Conflict(PropertyCodes.PropertyConflict, "property"));

        // Precision 5: the property as it would be is checked; a rental start the request did not send answers at the purchase date it moved.
        var change = command.Change;
        var details = change.ApplyTo(found.Property.Details);
        var rentalField = change.PurchaseDate is not null && change.RentalStartsOn is null ? "purchaseDate" : "rentalStartsOn";
        if (PropertyRules.Details(details, today, rentalField) is { } refused)
            return Result.Failure<ItemId>(refused);
        // Spec 3C2 §2: no tenancy starts before the purchase; tenancy writes take the same row lock, so none slips in between.
        if (found.Property.Tenancies.Count > 0 && details.PurchaseDate > found.Property.Tenancies.Min(t => t.Tenancy.StartsOn))
            return Result.Failure<ItemId>(PropertyRules.Invalid("purchaseDate", "A tenancy of this property starts before this purchase date."));

        // The name, the sharing and the owners are the Core item's (#70).
        var item = found.Item;
        var target = OwnershipEdit.Of(item, command.Visibility, command.ShareLevel, command.Owners);
        if (await OwnershipEdit.RefusalAsync(rules, persons, actor.Current!.PersonId!.Value, item, target, "property", ct) is { } refusedOwnership)
            return Result.Failure<ItemId>(refusedOwnership);
        var replaced = await OwnershipEdit.ReplaceAsync(items, item, command.Name ?? item.DisplayName, target, ct);
        if (replaced.TryGetFailure(out failure))
            return Result.Failure<ItemId>(failure!);

        await properties.UpdateAsync(command.ItemId, details, ct);
        // #11: a new address (or type) is located once the edit has committed, never from a dry run or a rolled-back edit.
        if (details.PostalAddress != found.Property.Details.PostalAddress || details.Type != found.Property.Details.Type)
        {
            var by = actor.Current!;
            unitOfWork.AfterCommit(() => PropertyLocator.AfterCommitAsync(scopes, by, command.ItemId, logger));
        }
        return Result.Success(command.ItemId);
    }
}

/// <summary>#23: a property created by mistake, deleted with its tenancies, costs and facts. <paramref name="Version"/>: the one the preview read.</summary>
public sealed record DeletePropertyCommand(ItemId ItemId, uint Version) : ICommand<ItemId>, IItemScoped, IConfirmedInBrowser
{
    public AccessKind Access => AccessKind.Write;
}

/// <summary>#23: what deleting a property removes, and what refuses it (a loan, an insurance), read before the delete.</summary>
public sealed record PropertyDeletionQuery(ItemId ItemId) : IQuery<ItemDeletionPreview>, IItemScoped
{
    public AccessKind Access => AccessKind.Write;
}

[RequestHandler<DeletePropertyCommand, ItemId>]
public sealed class DeletePropertyHandler(IItemDeletions deletions) : IRequestHandler<DeletePropertyCommand, ItemId>
{
    public async ValueTask<Result<ItemId>> HandleAsync(DeletePropertyCommand command, CancellationToken ct = default)
        => (await deletions.DeleteAsync(command.ItemId, "realestate", "property", command.Version, ct)).Map(() => command.ItemId);
}

[RequestHandler<PropertyDeletionQuery, ItemDeletionPreview>]
public sealed class PropertyDeletionHandler(IItemDeletions deletions) : IRequestHandler<PropertyDeletionQuery, ItemDeletionPreview>
{
    public async ValueTask<Result<ItemDeletionPreview>> HandleAsync(PropertyDeletionQuery query, CancellationToken ct = default)
        => await deletions.PreviewAsync(query.ItemId, "realestate", "property", ct);
}
