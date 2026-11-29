using NodaTime;
using UnambitiousFx.Functional;

namespace Nid.Core.Contracts;

/// <summary><c>core-data-model.md</c> §5.3: the meaning is a contract; the direction comes from the kind, never the sign.</summary>
public enum FlowKind
{
    Contribution,
    Withdrawal,
    Opening,
    Income,
    Expense,
}

/// <summary><c>core-data-model.md</c> §5.1. <c>document</c> arrives with stage 4; <see cref="BankApi"/> is a bank balance written by the sync, or a flow the bank pass writes from a savings account's lines (#16).</summary>
public enum FactSource
{
    Manual,
    Import,
    BankApi,
}

/// <summary>2B1b: where an imported fact or envelope came from — its file id, the RFC 8785 hash of its record, its importer.</summary>
public sealed record ImportMark(string Ref, string Hash, PersonId ImportedBy);

public sealed record NewValuation(ItemId Item, LocalDate AsOf, Money Value, string? Note, FactSource Source = FactSource.Manual, ImportMark? Import = null);

/// <summary>
/// <see cref="DocumentId"/>: the source an applied proposal cited (#172); shown only to a reader of it (<see cref="IExposesDocuments"/>).
/// <see cref="Source"/>: who wrote it, so the bank sync never replaces a value a person entered or imported.
/// </summary>
public sealed record Valuation(Guid Id, ItemId Item, LocalDate AsOf, Money Value, string? Note, Guid? DocumentId = null, FactSource Source = FactSource.Manual);

/// <summary><see cref="Value"/> is null when the item has no value at that date: "unknown", never zero.</summary>
public sealed record LatestValuation(Valuation? Value);

/// <summary><see cref="DocumentId"/> sets the flow's source document; a correction keeps the stored one unless it gives another or <see cref="ClearDocument"/>.</summary>
public sealed record NewFlow(
    ItemId Item, LocalDate OccurredOn, FlowKind Kind, Money Amount,
    string? Category, string? ExternalRef, string? Note, FactSource Source = FactSource.Manual, ImportMark? Import = null,
    Guid? DocumentId = null, bool ClearDocument = false);

public sealed record Flow(
    Guid Id, ItemId Item, LocalDate OccurredOn, FlowKind Kind, Money Amount,
    string? Category, string? ExternalRef, string? Note, Guid? DocumentId = null);

/// <summary>
/// 2A spec §4. Every call is made as the ambient actor, who must be a person: writes need write access to the item,
/// reads read access. A write joins the caller's unit of work when one is open, or runs in a transaction of its own.
/// A refused or failed write — a failure result or an exception — leaves nothing of itself in the caller's transaction
/// or change tracker: whatever it had saved is rolled back to a savepoint taken before it; committing the caller's own
/// work afterwards is the caller's choice. A write saves the Core context: any other Core change the caller left
/// pending is flushed with it and, if the write then fails, rolled back with it though the tracker takes it as saved;
/// so a caller saves its own Core changes before a fact write.
/// </summary>
public interface IValuations
{
    /// <summary>Creates the value of a date, or replaces the current one of that date (the old row retired, the new one superseding it).</summary>
    Task<Result<Valuation>> RecordAsync(NewValuation valuation, CancellationToken ct);

    /// <summary>
    /// Several new values of one <paramref name="item"/>, as one write: the access and the item's currency are read once, every
    /// value is checked as <see cref="RecordAsync"/> checks it, then all are saved together. Nothing is replaced: a date that
    /// already has a current value, or that is given twice, refuses them all (<see cref="CoreFactCodes.FactConflict"/>).
    /// </summary>
    Task<Result<IReadOnlyList<Valuation>>> RecordManyAsync(ItemId item, IReadOnlyList<NewValuation> valuations, CancellationToken ct);

    /// <summary>2B1b: retires the current value <paramref name="id"/> and records <paramref name="replacement"/>, on the same item, superseding it.</summary>
    Task<Result<Valuation>> SupersedeAsync(ItemId item, Guid id, NewValuation replacement, CancellationToken ct);

    Task<Result> VoidAsync(ItemId item, Guid id, CancellationToken ct);

    /// <summary>The last current value with <c>as_of</c> on or before <paramref name="on"/>.</summary>
    Task<Result<LatestValuation>> LatestAsync(ItemId item, LocalDate on, CancellationToken ct);

    /// <summary>Current values whose <c>as_of</c> is in <paramref name="range"/>, by <c>as_of</c>.</summary>
    Task<Result<IReadOnlyList<Valuation>>> SeriesAsync(ItemId item, DateRange range, CancellationToken ct);

    /// <summary>
    /// Batched reads spec §2: <see cref="SeriesAsync"/> for many items in a fixed number of queries; each item maps to what
    /// <see cref="SeriesAsync"/> returns, in the same order (none: an empty list). Checked as a block: if one item cannot be read,
    /// the whole call fails as <see cref="SeriesAsync"/> fails for it — callers pass visible items only.
    /// </summary>
    Task<Result<IReadOnlyDictionary<ItemId, IReadOnlyList<Valuation>>>> SeriesManyAsync(IReadOnlyCollection<ItemId> items, DateRange range, CancellationToken ct);
}

/// <summary>
/// 2A spec §4. Same actor, transaction and change-tracker rules as <see cref="IValuations"/>: a refused or failed
/// write leaves nothing in the caller's transaction or tracker (a failed supersede keeps the old flow current), and a
/// write saves the Core context.
/// </summary>
public interface IFlows
{
    Task<Result<Flow>> RecordAsync(NewFlow flow, CancellationToken ct);

    /// <summary>
    /// <see cref="RecordAsync"/> for several flows of one <paramref name="item"/>, as one write: the access and the item's
    /// currency are read once, every flow is checked, then all are saved together, in order. One refused flow refuses them
    /// all; its failure carries its position in <paramref name="flows"/> as the <see cref="RecordManyIndex"/> metadata.
    /// </summary>
    Task<Result<IReadOnlyList<Flow>>> RecordManyAsync(ItemId item, IReadOnlyList<NewFlow> flows, CancellationToken ct);

    /// <summary>The metadata key of a <see cref="RecordManyAsync"/> failure that names one flow: its index.</summary>
    const string RecordManyIndex = "index";

    /// <summary>Retires the flow and records its replacement, which must be on the same item, in one transaction.</summary>
    Task<Result<Flow>> SupersedeAsync(ItemId item, Guid id, NewFlow replacement, CancellationToken ct);

    Task<Result> VoidAsync(ItemId item, Guid id, CancellationToken ct);

    /// <summary>Current flows in <paramref name="range"/>, by <c>occurred_on</c>, then creation, then id; all kinds when <paramref name="kinds"/> is null.</summary>
    Task<Result<IReadOnlyList<Flow>>> ListAsync(ItemId item, DateRange range, IReadOnlySet<FlowKind>? kinds, CancellationToken ct);

    /// <summary>
    /// Batched reads spec §2: <see cref="ListAsync"/> for many items in a fixed number of queries; each item maps to what
    /// <see cref="ListAsync"/> returns, in the same order (none: an empty list). Checked as a block, as
    /// <see cref="IValuations.SeriesManyAsync"/>.
    /// </summary>
    Task<Result<IReadOnlyDictionary<ItemId, IReadOnlyList<Flow>>>> ListManyAsync(
        IReadOnlyCollection<ItemId> items, DateRange range, IReadOnlySet<FlowKind>? kinds, CancellationToken ct);

    /// <summary>
    /// The active flows of these ids, on any item (retired ones, voided or superseded, are absent, as are unknown ids). A registry-level
    /// read with no access check, as <see cref="IItemRegistry.FindManyAsync"/>: callers decide who may see an item.
    /// </summary>
    Task<IReadOnlyList<Flow>> FindManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct);

    /// <summary>
    /// #23: the active flows of other items sharing an external ref with an active flow of <paramref name="item"/> (a transfer's other leg);
    /// no access check, as <see cref="FindManyAsync"/>.
    /// </summary>
    Task<IReadOnlyList<Flow>> CounterpartsAsync(ItemId item, CancellationToken ct);

    /// <summary>Exact sum in the item's currency; zero in that currency when nothing matches.</summary>
    Task<Result<Money>> SumAsync(ItemId item, IReadOnlySet<FlowKind> kinds, DateRange range, CancellationToken ct);
}

/// <summary><c>core-data-model.md</c> §2: "today" is the household's calendar day, in <c>household_settings.timezone</c>.</summary>
public interface IHouseholdCalendar
{
    Task<LocalDate> TodayAsync(CancellationToken ct);

    /// <summary>The household's wall clock, in the same zone as <see cref="TodayAsync"/>.</summary>
    Task<LocalDateTime> NowAsync(CancellationToken ct);

    /// <summary>The household's zone, to read an instant (an expiry, a run) as the household's day.</summary>
    Task<DateTimeZone> ZoneAsync(CancellationToken ct);
}

/// <summary>2A spec §5.</summary>
public static class CoreFactCodes
{
    public const string ItemWithoutCurrency = "core.item_without_currency";
    public const string CurrencyMismatch = "core.currency_mismatch";
    public const string DateInFuture = "core.date_in_future";
    public const string AmountNotPositive = "core.amount_not_positive";
    public const string InvalidFact = "core.invalid_fact";
    public const string FactNotFound = "core.fact_not_found";
    public const string FactRetired = "core.fact_retired";
    public const string OpeningExists = "core.opening_exists";
    public const string ExternalRefTaken = "core.external_ref_taken";
    public const string FactConflict = "core.fact_conflict";
}

public enum FactTable { Valuation, Flow }

public sealed record ImportedFact(Guid Id, ItemId Item, string Hash, PersonId ImportedBy);

public sealed record StoredValuation(Valuation Valuation, ImportMark? Import);

public sealed record StoredFlow(Flow Flow, ImportMark? Import);

/// <summary>
/// 2B1b: the reads of the import and the export, which check access themselves (the import through its resolver and
/// the access policy, the export through the reader's visible items): no ambient actor is needed. Current rows only.
/// </summary>
public interface IFactImports
{
    Task<IReadOnlyDictionary<string, IReadOnlyList<ImportedFact>>> FindImportedAsync(FactTable table, IReadOnlyCollection<string> refs, CancellationToken ct);
    Task<IReadOnlyList<StoredValuation>> ValuationsOfAsync(IReadOnlyCollection<ItemId> items, CancellationToken ct);
    Task<IReadOnlyList<StoredFlow>> FlowsOfAsync(IReadOnlyCollection<ItemId> items, CancellationToken ct);
}
