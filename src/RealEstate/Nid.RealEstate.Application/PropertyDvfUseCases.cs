using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Nid.Core.Contracts;
using Nid.Platform.Contracts;
using Nid.RealEstate.Contracts;
using Nid.RealEstate.Domain;
using NodaTime;
using UnambitiousFx.Functional;
using UnambitiousFx.Functional.Failures;
using UnambitiousFx.Synapse.Abstractions;

namespace Nid.RealEstate.Application;

public sealed record GetPropertyDvfQuery(ItemId ItemId) : IQuery<PropertyDvfView>, IItemScoped
{
    public AccessKind Access => AccessKind.Read;
}

public sealed record OptInPropertyDvfCommand(ItemId ItemId, Dwelling Dwelling) : ICommand<PropertyDvfView>, IItemScoped
{
    public AccessKind Access => AccessKind.Write;
}

/// <summary>Allowed with the household switch off: opting out never sends anything.</summary>
public sealed record OptOutPropertyDvfCommand(ItemId ItemId) : ICommand<PropertyDvfView>, IItemScoped
{
    public AccessKind Access => AccessKind.Write;
}

/// <summary>
/// #11: <c>Reason</c> is <c>disabled</c>, <c>not_eligible</c>, <c>no_address</c>, <c>not_found</c>, <c>pending</c> (not located yet,
/// or the geocoder failed) or null; <c>Location</c> only for the property's current address.
/// </summary>
public sealed record PropertyDvfView(bool Available, bool Eligible, bool OptedIn, string? Dwelling, PropertyLocationView? Location, string? Reason);

public sealed record PropertyLocationView(string Label, Instant LocatedAt);

/// <summary>
/// #11: the one place a property's postal address leaves the server: only with the household switch on, the property opted in and
/// eligible, and an address other than the one already sent. Never from a read.
/// </summary>
public sealed partial class PropertyLocator(
    IHouseholdSettings household, IPropertyStore properties, IGeocoder geocoder, DvfOptions options, IClock clock, IUnitOfWork unitOfWork)
{
    public async Task LocateAsync(ItemId item, CancellationToken ct)
    {
        if (await properties.FindAsync(item, ct) is not { } property)
            return;
        var dvf = await properties.FindDvfAsync(item, ct);
        var address = property.Details.PostalAddress;
        if (string.IsNullOrWhiteSpace(address))
        {
            if (dvf.Location is not null || dvf.UnlocatedAddress is not null)
                await SaveAsync(item, null, d => d with { Location = null, UnlocatedAddress = null }, ct);
            return;
        }
        if (!DvfRules.Eligible(property.Details.Type) || !DvfRules.NeedsGeocoding(dvf, address) || !(await household.ReadAsync(ct)).DvfEnabled)
            return;

        var sent = address.Trim();
        var located = await geocoder.LocateAsync(sent, ct);
        if (!located.TryGetValue(out var found))
            return; // unavailable: nothing stored, the next write tries again
        var match = found.Some(out var m) ? m : null;
        var location = DvfRules.Accept(match, options.MinScore)
            ? new PropertyLocation(match!.Latitude, match.Longitude, match.Label, match.Score, match.CityCode, sent, clock.GetCurrentInstant())
            : null;
        await SaveAsync(item, sent, d => d with { Location = location, UnlocatedAddress = location is null ? sent : null }, ct);
    }

    /// <summary>
    /// Applies <paramref name="change"/> to the DVF block as it is now, under the row lock: an opt-out, a new dwelling or a newer address
    /// written during the geocoder call stays. Dropped unless still opted in with the address <paramref name="sent"/> (null: still none).
    /// Tracked writes, as every other property write, so the audit log sees them.
    /// </summary>
    private Task SaveAsync(ItemId item, string? sent, Func<PropertyDvf, PropertyDvf> change, CancellationToken ct)
        => LockedAsync(item, (dvf, address) => dvf.OptedIn && (string.IsNullOrEmpty(address) ? null : address) == sent ? change(dvf) : null, ct);

    /// <summary>Opts in from the DVF block as it is now, under the row lock: a PATCH or a location written meanwhile never meets a stale row.</summary>
    public Task OptInAsync(ItemId item, PersonId? by, Dwelling dwelling, CancellationToken ct)
        => LockedAsync(item, (dvf, _) => dvf with { OptedIn = true, OptedInBy = by, Dwelling = dwelling }, ct);

    /// <summary>Locks the property's row, re-reads its DVF block and trimmed address, and saves what <paramref name="change"/> answers (null: nothing).</summary>
    private async Task LockedAsync(ItemId item, Func<PropertyDvf, string?, PropertyDvf?> change, CancellationToken ct)
    {
        await using var transaction = await unitOfWork.BeginAsync(ct);
        await properties.LockAsync(item, ct);
        var dvf = await properties.FindDvfAsync(item, ct);
        var address = (await properties.FindAsync(item, ct))?.Details.PostalAddress?.Trim();
        if (change(dvf, address) is not { } changed)
            return;
        await properties.SaveDvfAsync(item, changed, ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>
    /// Run once a property edit has committed (<see cref="IUnitOfWork.AfterCommit"/>): in a scope of its own, as the request's actor, so a
    /// dry run or a rolled-back edit never sends the address; a failure here never undoes the edit.
    /// </summary>
    public static async Task AfterCommitAsync(IServiceScopeFactory scopes, Actor actor, ItemId item, ILogger logger)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<IActorAccessor>().Current = actor;
            await scope.ServiceProvider.GetRequiredService<PropertyLocator>().LocateAsync(item, CancellationToken.None);
        }
        catch (Exception e)
        {
            NotLocated(logger, e, item.Value);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The property {Item} was not located after its edit")]
    private static partial void NotLocated(ILogger logger, Exception error, Guid item);
}

internal static class PropertyDvfViews
{
    public static async Task<PropertyDvfView> ReadAsync(IHouseholdSettings household, IPropertyStore properties, StoredProperty property, CancellationToken ct)
        => Of((await household.ReadAsync(ct)).DvfEnabled, property.Details, await properties.FindDvfAsync(property.ItemId, ct));

    public static PropertyDvfView Of(bool enabled, PropertyDetails details, PropertyDvf dvf)
    {
        var address = details.PostalAddress;
        var eligible = DvfRules.Eligible(details.Type);
        var noAddress = string.IsNullOrWhiteSpace(address);
        var pending = DvfRules.NeedsGeocoding(dvf, address);
        // Not pending with an address: the address is the one already sent, located or not.
        var location = dvf.OptedIn && !noAddress && !pending ? dvf.Location : null;
        var reason = !enabled ? "disabled"
            : !eligible ? "not_eligible"
            : !dvf.OptedIn ? null
            : noAddress ? "no_address"
            : pending ? "pending"
            : location is null ? "not_found"
            : null;
        return new PropertyDvfView(enabled, eligible, dvf.OptedIn, dvf.Dwelling is { } d ? LoanWire.Of(d) : null,
            location is null ? null : new PropertyLocationView(location.Label, location.LocatedAt), reason);
    }
}

[RequestHandler<GetPropertyDvfQuery, PropertyDvfView>]
public sealed class GetPropertyDvfHandler(IPropertyStore properties, IItemRegistry items, IHouseholdSettings household)
    : IRequestHandler<GetPropertyDvfQuery, PropertyDvfView>
{
    public async ValueTask<Result<PropertyDvfView>> HandleAsync(GetPropertyDvfQuery query, CancellationToken ct = default)
    {
        var loaded = await PropertyCheck.LoadAsync(properties, items, query.ItemId, ct);
        if (loaded.TryGetFailure(out var failure))
            return Result.Failure<PropertyDvfView>(failure!);
        loaded.TryGetValue(out var found);
        return Result.Success(await PropertyDvfViews.ReadAsync(household, properties, found.Property, ct));
    }
}

[RequestHandler<OptInPropertyDvfCommand, PropertyDvfView>]
public sealed class OptInPropertyDvfHandler(
    IPropertyStore properties, IItemRegistry items, IHouseholdSettings household, IActorAccessor actor, PropertyLocator locator)
    : IRequestHandler<OptInPropertyDvfCommand, PropertyDvfView>
{
    public async ValueTask<Result<PropertyDvfView>> HandleAsync(OptInPropertyDvfCommand command, CancellationToken ct = default)
    {
        if (!(await household.ReadAsync(ct)).DvfEnabled)
            return Result.Failure<PropertyDvfView>(new Failure(DvfCodes.Disabled, "Public sales data is turned off for the household.", null));
        var loaded = await PropertyCheck.LoadWritableAsync(properties, items, command.ItemId, ct);
        if (loaded.TryGetFailure(out var failure))
            return Result.Failure<PropertyDvfView>(failure!);
        loaded.TryGetValue(out var found);
        if (!DvfRules.Eligible(found.Property.Details.Type))
            return Result.Failure<PropertyDvfView>(new Failure(DvfCodes.NotEligible, "Only a home or a rental has public sales to compare with.", null));

        await locator.OptInAsync(command.ItemId, actor.Current!.PersonId, command.Dwelling, ct);
        // Outside the lock: the geocoder call holds no row.
        await locator.LocateAsync(command.ItemId, ct);
        return Result.Success(await PropertyDvfViews.ReadAsync(household, properties, found.Property, ct));
    }
}

[RequestHandler<OptOutPropertyDvfCommand, PropertyDvfView>]
public sealed class OptOutPropertyDvfHandler(IPropertyStore properties, IItemRegistry items, IHouseholdSettings household)
    : IRequestHandler<OptOutPropertyDvfCommand, PropertyDvfView>
{
    public async ValueTask<Result<PropertyDvfView>> HandleAsync(OptOutPropertyDvfCommand command, CancellationToken ct = default)
    {
        var loaded = await PropertyCheck.LoadWritableAsync(properties, items, command.ItemId, ct);
        if (loaded.TryGetFailure(out var failure))
            return Result.Failure<PropertyDvfView>(failure!);
        loaded.TryGetValue(out var found);
        await properties.SaveDvfAsync(command.ItemId, PropertyDvf.Off, ct);
        return Result.Success(await PropertyDvfViews.ReadAsync(household, properties, found.Property, ct));
    }
}
