using Nid.Core.Contracts;
using Nid.Platform.Contracts;
using Nid.RealEstate.Contracts;
using NodaTime;
using UnambitiousFx.Functional;
using UnambitiousFx.Functional.Failures;
using UnambitiousFx.Synapse.Abstractions;

namespace Nid.RealEstate.Application;

/// <summary>
/// A property or a loan archived on a chosen day, the first one it no longer counts on. The past stays; what comes from that day on is
/// cut when it is read, never in the stored rows, so unarchiving gives everything back.
/// </summary>
internal static class Archiving
{
    /// <summary>Noon in the household's zone: read back as the same day, even after a small change of zone.</summary>
    public static Instant At(LocalDate day, DateTimeZone zone) => day.At(LocalTime.Noon).InZoneLeniently(zone).ToInstant();

    /// <summary>The day an item's figures are read on: today, or its last counted day once archived.</summary>
    public static LocalDate AsOf(ItemAccess item, DateTimeZone zone, LocalDate today)
        => DashboardParts.ArchiveDay(item, zone) is { } day && day <= today ? day.PlusDays(-1) : today;

    public static bool CountsOn(ItemAccess item, DateTimeZone zone, LocalDate on)
        => DashboardParts.ArchiveDay(item, zone) is not { } day || on < day;

    /// <summary>After the item's first day, so that it counted at least one day, and never in the future.</summary>
    public static Failure? Refusal(LocalDate on, LocalDate since, LocalDate today, string field)
        => on > today ? new Failure(CoreFactCodes.DateInFuture, "The archive date cannot be after today.", At(field))
            : on <= since ? new Failure(PropertyCodes.ArchiveTooEarly, "The archive date is after the purchase, or after the loan was released.", At(field))
            : null;

    public static Failure ReadOnly()
        => new ConflictFailure("This item is archived: unarchive it first.") { Code = PropertyCodes.Archived };

    /// <summary>The property as it counts before <paramref name="day"/>: its tenancies and planned costs end there. Null changes nothing.</summary>
    public static StoredProperty Until(this StoredProperty property, LocalDate? day)
        => day is not { } end ? property : property with
        {
            Tenancies = property.Tenancies.Where(t => t.Tenancy.StartsOn < end)
                .Select(t => t.Tenancy.EndsOn is { } ends && ends < end ? t : t with { Tenancy = t.Tenancy with { EndsOn = end.PlusDays(-1) } }).ToList(),
            // A cost's end is exclusive.
            Costs = property.Costs.Where(c => c.Cost.StartsOn < end)
                .Select(c => c.Cost.EndsOn is { } ends && ends <= end ? c : c with { Cost = c.Cost with { EndsOn = end } }).ToList(),
        };

    private static Dictionary<string, object?> At(string field) => new() { ["field"] = field };
}

/// <summary><paramref name="Loans"/>: the loans financing it that are archived with it, on the same day, all or none.</summary>
public sealed record ArchivePropertyCommand(ItemId ItemId, LocalDate On, IReadOnlyList<ItemId> Loans) : ICommand<ItemId>, IItemScoped, ITransactional
{
    public AccessKind Access => AccessKind.Write;
}

public sealed record UnarchivePropertyCommand(ItemId ItemId) : ICommand<ItemId>, IItemScoped, ITransactional
{
    public AccessKind Access => AccessKind.Write;
}

public sealed record ArchiveLoanCommand(ItemId ItemId, LocalDate On) : ICommand<ItemId>, IItemScoped, ITransactional
{
    public AccessKind Access => AccessKind.Write;
}

public sealed record UnarchiveLoanCommand(ItemId ItemId) : ICommand<ItemId>, IItemScoped, ITransactional
{
    public AccessKind Access => AccessKind.Write;
}

[RequestHandler<ArchivePropertyCommand, ItemId>]
public sealed class ArchivePropertyHandler(
    IPropertyStore properties, ILoanStore loans, IItemRegistry items, IHouseholdCalendar calendar, IAccessPolicy policy, IActorAccessor actor)
    : IRequestHandler<ArchivePropertyCommand, ItemId>
{
    public async ValueTask<Result<ItemId>> HandleAsync(ArchivePropertyCommand command, CancellationToken ct = default)
    {
        var loaded = await PropertyCheck.LockAsync(properties, items, command.ItemId, ct);
        if (loaded.TryGetFailure(out var failure))
            return Result.Failure<ItemId>(failure!);
        loaded.TryGetValue(out var found);
        var today = await calendar.TodayAsync(ct);
        if (Archiving.Refusal(command.On, found.Property.Details.PurchaseDate, today, "on") is { } refused)
            return Result.Failure<ItemId>(refused);

        var ids = command.Loans.Distinct().ToList();
        var writable = await policy.CheckManyAsync(actor.Current!.PersonId!.Value, ids, AccessKind.Write, ct);
        // Locked in id order, as the import does.
        foreach (var id in ids.Where(writable.Contains).OrderBy(i => i.Value))
            await loans.LockAsync(id, ct);
        for (var i = 0; i < ids.Count; i++)
        {
            var field = $"loans[{i}]";
            // One refusal for an unreadable, unknown, unrelated or archived loan: nothing tells them apart.
            if (!writable.Contains(ids[i]) || await loans.FindAsync(ids[i], ct) is not { } loan || loan.PropertyId != command.ItemId
                || await items.FindAsync(ids[i], ct) is not { ArchivedAt: null })
                return Result.Failure<ItemId>(new Failure(LoanCodes.InvalidLoan, "This is not a running loan of this property you can change.",
                    new Dictionary<string, object?> { ["field"] = field }));
            if (Archiving.Refusal(command.On, loan.Contract.DisbursedOn, today, field) is { } early)
                return Result.Failure<ItemId>(early);
        }

        var at = Archiving.At(command.On, await calendar.ZoneAsync(ct));
        foreach (var id in ids.Append(command.ItemId))
            if ((await items.ArchiveAsync(id, at, ct)).TryGetFailure(out failure))
                return Result.Failure<ItemId>(failure!); // a failure rolls the transaction back
        return Result.Success(command.ItemId);
    }
}

[RequestHandler<UnarchivePropertyCommand, ItemId>]
public sealed class UnarchivePropertyHandler(IPropertyStore properties, IItemRegistry items) : IRequestHandler<UnarchivePropertyCommand, ItemId>
{
    public async ValueTask<Result<ItemId>> HandleAsync(UnarchivePropertyCommand command, CancellationToken ct = default)
    {
        var loaded = await PropertyCheck.LoadAsync(properties, items, command.ItemId, ct);
        return loaded.TryGetFailure(out var failure)
            ? Result.Failure<ItemId>(failure!)
            : (await items.UnarchiveAsync(command.ItemId, ct)).Map(() => command.ItemId);
    }
}

[RequestHandler<ArchiveLoanCommand, ItemId>]
public sealed class ArchiveLoanHandler(ILoanStore loans, IItemRegistry items, IHouseholdCalendar calendar) : IRequestHandler<ArchiveLoanCommand, ItemId>
{
    public async ValueTask<Result<ItemId>> HandleAsync(ArchiveLoanCommand command, CancellationToken ct = default)
    {
        var loaded = await LoanCheck.LockAsync(loans, items, command.ItemId, ct);
        if (loaded.TryGetFailure(out var failure))
            return Result.Failure<ItemId>(failure!);
        loaded.TryGetValue(out var found);
        if (Archiving.Refusal(command.On, found.Loan.Contract.DisbursedOn, await calendar.TodayAsync(ct), "on") is { } refused)
            return Result.Failure<ItemId>(refused);
        return (await items.ArchiveAsync(command.ItemId, Archiving.At(command.On, await calendar.ZoneAsync(ct)), ct)).Map(() => command.ItemId);
    }
}

[RequestHandler<UnarchiveLoanCommand, ItemId>]
public sealed class UnarchiveLoanHandler(ILoanStore loans, IItemRegistry items) : IRequestHandler<UnarchiveLoanCommand, ItemId>
{
    public async ValueTask<Result<ItemId>> HandleAsync(UnarchiveLoanCommand command, CancellationToken ct = default)
    {
        var loaded = await LoanCheck.LoadAsync(loans, items, command.ItemId, ct);
        return loaded.TryGetFailure(out var failure)
            ? Result.Failure<ItemId>(failure!)
            : (await items.UnarchiveAsync(command.ItemId, ct)).Map(() => command.ItemId);
    }
}
