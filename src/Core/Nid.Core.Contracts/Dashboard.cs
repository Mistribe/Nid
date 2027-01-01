using NodaTime;
using UnambitiousFx.Functional;

namespace Nid.Core.Contracts;

/// <summary>
/// 2D1 spec §4: what a module holds of the reader's net worth, as exact per-currency sums. <c>StartValues</c>,
/// <c>NetContributions</c> and <c>Gains</c> cover only the envelopes with a value both on or before 1 January and today.
/// 2D2a spec §4: <c>Holdings</c> lists each counted envelope, with or without a value.
/// 2D2b spec §4: <c>WithoutStart</c> counts the envelopes valued today whose start value is missing or older than their staleness threshold at 1 January; they are left out of the change.
/// </summary>
public sealed record NetWorthPart(
    int Envelopes, int WithoutValue, int Stale, LocalDate? OldestAsOf,
    IReadOnlyDictionary<Currency, decimal> Values, IReadOnlyDictionary<Currency, decimal> StartValues,
    IReadOnlyDictionary<Currency, decimal> NetContributions, IReadOnlyDictionary<Currency, decimal> Gains,
    IReadOnlyList<Holding> Holdings, int WithoutStart);

/// <summary>
/// 2D2a spec §4: one visible open envelope of the net worth; <c>Value</c> null when it has none (or its facts cannot be read).
/// Issue #104: <c>Slices</c> splits <c>Value</c> by asset class and liquidity; null lets the dashboard classify it by module.
/// Holding prices spec §5.4: <c>Estimated</c> when <c>Value</c> and <c>AsOf</c> are an estimate; <c>Stale</c> still follows the valuation
/// (D17), dated by <c>ValuedOn</c>, the latest valuation's date (null: <c>AsOf</c>).
/// <c>ByPerson</c> (SCI): each person's own amount, in <c>Value</c>'s currency and adding up to it; null splits by the owners' shares.
/// <c>LifeInsurance</c>: left to its beneficiaries, outside a succession.
/// </summary>
public sealed record Holding(
    ItemId Item, string Module, string Name, Money? Value, LocalDate? AsOf, bool Stale, IReadOnlyList<OwnerShare> Owners,
    IReadOnlyList<AllocationSlice>? Slices = null, bool Estimated = false, LocalDate? ValuedOn = null,
    bool UnlocksAtRetirement = false, IReadOnlyDictionary<PersonId, decimal>? ByPerson = null, bool LifeInsurance = false);

/// <summary>
/// Issue #104: a part of a holding's value, in its currency; <c>Approximate</c> when the class is guessed from a kind.
/// #184: <c>AvailableOn</c>, the date a locked part is released (an employee savings tranche); null when no date is known.
/// </summary>
public sealed record AllocationSlice(string Class, string Liquidity, decimal Amount, bool Approximate, LocalDate? AvailableOn = null);

/// <summary>Issue #104: the asset classes of the allocation, in display order; a debt is no class (it is shown apart).</summary>
public static class AllocationClasses
{
    public const string Cash = "cash";
    public const string MoneyMarket = "money_market";
    public const string Bond = "bond";
    public const string Equity = "equity";
    public const string Mixed = "mixed";
    public const string CapitalGuaranteed = "capital_guaranteed";
    public const string RealEstate = "real_estate";
    public const string Other = "other";

    public static readonly IReadOnlyList<string> All = [Cash, MoneyMarket, Bond, Equity, Mixed, CapitalGuaranteed, RealEstate, Other];
}

/// <summary>Issue #104: how soon a value can be spent — now, within days (a sale or a withdrawal), or not before an event (retirement, a sale of a property).</summary>
public static class AllocationLiquidity
{
    public const string Available = "available";
    public const string Days = "days";
    public const string Locked = "locked";

    public static readonly IReadOnlyList<string> All = [Available, Days, Locked];
}

/// <summary>
/// 2D1 spec §4: this month's amortized and cash cost of one source of the reader's visible commitments. 3E1 spec §3:
/// <c>Source</c> is one of <see cref="CommitmentSources"/>; <c>Count</c> the items it counted, so a source counting items
/// that cost nothing this month still reads « aucun coût ce mois-ci », not « aucun engagement ». <c>Estimated</c>: a figure not yet
/// known (childcare spec decision 20: a month not yet validated).
/// </summary>
public sealed record CommitmentsPart(
    string Source, int Count, IReadOnlyDictionary<Currency, decimal> Amortized, IReadOnlyDictionary<Currency, decimal> Cash, bool Estimated = false);

/// <summary>
/// #85 decision 4: the month's everyday spending, from the bank lines: what the margin has not already taken out (no line linked
/// to an item, no tax). Banking off or no bank account: <see cref="SpendingPart.None"/>.
/// </summary>
public interface ISpendingContribution
{
    Task<Result<SpendingPart>> EverydayAsync(PersonId reader, VisibilityScope scope, LocalDate today, CancellationToken ct);
}

/// <summary>
/// #85 decision 10: positive for money spent, per currency; <c>ByCategory</c> one slice per top-level category, the lines with none as
/// « Non classées » (no <c>Category</c>). An empty <c>Total</c> means nothing to read (no account), a zero one an account that spent nothing.
/// #720: <c>UnattachedCards</c>, the cards attached to no account that the reader may attach, with a line this month, which the figure leaves out.
/// </summary>
public sealed record SpendingPart(IReadOnlyDictionary<Currency, decimal> Total, IReadOnlyList<SpendingSlice> ByCategory, IReadOnlyList<SpendingCard>? UnattachedCards = null)
{
    public static readonly SpendingPart None = new(new Dictionary<Currency, decimal>(), []);
}

/// <summary>#720: a bank card, by its id and name.</summary>
public sealed record SpendingCard(Guid Id, string Name);

/// <summary>
/// Issue #425: Accueil's « Reste réel » and its parts for one month, in the household's reference currency, so the spending page shows
/// the same figures. <c>Income</c> null without a declared source (« inconnu », never 0) or with a missing rate; <c>Committed</c> null with
/// a missing rate; <c>Everyday</c> null without a bank account or with a missing rate. Issue #428: a period's budget is its months' sums.
/// </summary>
public sealed record MonthBudget(decimal? Income, decimal? Committed, decimal? Everyday)
{
    public decimal? Margin => Income - Committed;

    public decimal? Left => Margin - Everyday;

    /// <summary>Issue #428: what is left of the income, in percent to 0.1 as Accueil's shares; null without an income above 0.</summary>
    public decimal? SavingsRate => Income > 0m && Left is { } left ? Math.Round(left / Income.Value * 100m, 1, MidpointRounding.AwayFromZero) : null;

    /// <summary>Issue #428: the months added up, each part unknown when one month's is.</summary>
    public static MonthBudget Sum(IReadOnlyList<MonthBudget> months)
    {
        decimal? Of(Func<MonthBudget, decimal?> part) => months.All(m => part(m) is not null) ? months.Sum(part) : null;
        return new MonthBudget(Of(m => m.Income), Of(m => m.Committed), Of(m => m.Everyday));
    }
}

public interface IMonthBudget
{
    /// <summary>
    /// The month of <paramref name="month"/> as Accueil reads it: the current one on <paramref name="today"/>, another on its last day, a
    /// past one with the items archived since (as the annual review's past months).
    /// </summary>
    Task<Result<MonthBudget>> MonthAsync(PersonId reader, VisibilityScope scope, YearMonth month, LocalDate today, CancellationToken ct);
}

/// <summary>A top-level category's spending; <c>Category</c> null for the lines without one, so slices group by it, never by name.</summary>
public sealed record SpendingSlice(Guid? Category, string Name, IReadOnlyDictionary<Currency, decimal> Amount);

/// <summary>3E1 spec §3: the sources of the commitments, as the wire names them.</summary>
public static class CommitmentSources
{
    public const string Subscriptions = "subscriptions";
    public const string Loans = "loans";
    public const string PropertyCosts = "property_costs";
    public const string Tax = "tax";
    public const string Childcare = "childcare";
}

/// <summary>
/// 2D1 spec §4: the monthly equivalent of the phases running today, per currency. A contribution counting a source in
/// <c>Sources</c> puts an entry (0 when nothing runs) in that source's currency, so a declared source never reads « aucun revenu déclaré ».
/// <c>ReaderShare</c> is the reader's part of it by each source's shares (issue #402: the « Moi » debt ratio); null when not given.
/// </summary>
public sealed record IncomePart(
    int Sources, IReadOnlyDictionary<Currency, decimal> MonthlyEquivalent, IReadOnlyDictionary<Currency, decimal>? ReaderShare = null);

/// <summary>A module holding part of the net worth; the dashboard sums every registered one (stage 3 adds real estate).</summary>
public interface INetWorthContribution
{
    /// <summary>Issue #415: the module this part is, as the causes of a month's change name it.</summary>
    string Module => "other";

    Task<Result<NetWorthPart>> NetWorthAsync(PersonId reader, VisibilityScope scope, LocalDate today, CancellationToken ct);

    /// <summary>2D2b spec §4: one point per date of <paramref name="dates"/>, over the visible holdings, closed ones included until their closing.</summary>
    Task<Result<IReadOnlyList<NetWorthPoint>>> NetWorthHistoryAsync(PersonId reader, VisibilityScope scope, IReadOnlyList<LocalDate> dates, CancellationToken ct);

    /// <summary>
    /// Projection spec §2.1: the contributions minus the withdrawals dated in [<paramref name="from"/>, <paramref name="to"/>], per currency,
    /// over the visible holdings, closed ones included; openings are not savings. A module with nothing to save into returns an empty map.
    /// </summary>
    Task<Result<IReadOnlyDictionary<Currency, decimal>>> NetContributionsAsync(PersonId reader, VisibilityScope scope, LocalDate from, LocalDate to, CancellationToken ct);
}

/// <summary>
/// 2D2b spec §4: a module's part of the curve at one date; <c>Envelopes</c> counts the holdings with a reading on or before it.
/// Issue #12: <c>Moved</c>, cumulative up to the date, is what entered or left the module by a purchase or a sale: a property's
/// price, − a loan's principal, and from an item's archive day on, − what a sold property was worth and + an archived loan's
/// balance, both read on its last counted day (the day before its archive day). Null for a module without any.
/// </summary>
public sealed record NetWorthPoint(
    LocalDate On, IReadOnlyDictionary<Currency, decimal> Values, IReadOnlyDictionary<Currency, decimal> NetContributions, int Envelopes,
    IReadOnlyDictionary<Currency, decimal>? Moved = null);

public interface ICommitmentsContribution
{
    /// <summary>
    /// The month of <paramref name="today"/>. Issue #12: <paramref name="includeArchived"/> (the annual review's past months) adds the
    /// archived items, each counting only what is due strictly before its archive day; the dashboard leaves them out.
    /// </summary>
    Task<Result<CommitmentsPart>> CommitmentsAsync(PersonId reader, VisibilityScope scope, LocalDate today, CancellationToken ct, bool includeArchived = false);
}

/// <summary>The module name of the rents' income contribution: the projection reads it as passive income (retirement spec §3).</summary>
public static class IncomeModules
{
    public const string Rents = "rents";
}

public interface IIncomeContribution
{
    /// <summary>Issue #415: the module this part is, as the causes of a month's change name it.</summary>
    string Module => "other";

    Task<Result<IncomePart>> IncomeAsync(PersonId reader, VisibilityScope scope, LocalDate today, CancellationToken ct);

    /// <summary>
    /// Projection spec §3.2, §5.1: the monthly equivalent over the next <paramref name="months"/> months, per currency;
    /// <c>Monthly[k]</c> is read on the last day of month (this month + k), <c>Monthly[0]</c> on <paramref name="today"/> (= <see cref="IncomeAsync"/>).
    /// <paramref name="switches"/>[p] is the first grid month without work income for adult <c>p</c>; a value below 1 is ignored by the income rules.
    /// </summary>
    Task<Result<IncomeTimeline>> TimelineAsync(PersonId reader, VisibilityScope scope, LocalDate today, int months, IReadOnlyDictionary<PersonId, int> switches, CancellationToken ct);
}

/// <summary>An open source whose phase ends without a successor: the timeline keeps it running (projection spec §3.2) and names it so the screen can warn.</summary>
public sealed record ExtendedSource(ItemId Source, string Name);

/// <summary>
/// An amount of <c>Monthly[k]</c> and the month it is indexed from (D8): 0 for what runs today or is carried on, else the months from this month to its start.
/// <c>Pension</c> marks a pension's part; <c>Holder</c> is its source's single adult owner (null with several; retirement spec §3).
/// </summary>
public sealed record TimelinePart(Currency Currency, decimal Amount, int IndexedFrom, bool Pension = false, PersonId? Holder = null);

/// <summary>A pension source: its single adult <c>Holder</c> (null with several) and the monthly equivalent of its first phase still running or ahead, in its own currency (null if none).</summary>
public sealed record PensionSource(ItemId Source, string Name, PersonId? Holder, Money? Monthly);

/// <summary>
/// <c>Monthly</c> has months + 1 entries (see <see cref="IIncomeContribution.TimelineAsync"/>); <c>Extended</c> lists the sources whose income was carried on.
/// <c>Parts[k]</c> splits <c>Monthly[k]</c> by phase; null reads every amount as indexed from 0.
/// </summary>
public sealed record IncomeTimeline(IReadOnlyList<IReadOnlyDictionary<Currency, decimal>> Monthly, IReadOnlyList<ExtendedSource> Extended,
    IReadOnlyList<IReadOnlyList<TimelinePart>>? Parts = null, IReadOnlyList<PensionSource>? Pensions = null);

/// <summary>2D2a spec §4: a dated event of « À venir » (or, for <see cref="UpcomingKinds.IsTodo"/>, of « À faire »). <c>Amount</c> stays in its own currency.</summary>
public sealed record UpcomingEvent(LocalDate On, string Kind, ItemId Item, string Module, string Name, string? Label, Money? Amount);

/// <summary>An amount as the views give it: invariant text to the cent, and its currency's code.</summary>
public sealed record DashboardMoneyView(string Amount, string Currency);

/// <summary>2D2a spec §4: an event of « À venir »; the amount in its own currency. <c>Id</c> null for an event about no item (the PER deadline).</summary>
public sealed record DashboardEventView(LocalDate On, string Kind, ItemId? Id, string Module, string Name, string? Label, DashboardMoneyView? Amount);

public static class UpcomingKinds
{
    public const string SubscriptionRenewal = "subscriptions.renewal";
    public const string SubscriptionExpiry = "subscriptions.expiry";
    public const string SubscriptionCancelDeadline = "subscriptions.cancel_deadline";

    // Issue #244: the first paid charge after a free period, and the first charge of a dearer phase.
    public const string SubscriptionTrialEnd = "subscriptions.trial_end";
    public const string SubscriptionPriceIncrease = "subscriptions.price_increase";
    public const string IncomePhaseEnd = "income.phase_end";
    public const string IncomeGapSoon = "income.gap_soon";

    // 3E1 spec §4.
    public const string LoanPhaseEnd = "realestate.loan_phase_end";
    public const string LoanEnd = "realestate.loan_end";
    public const string ValuationDue = "realestate.valuation_due";
    public const string PropertyCostDue = "realestate.property_cost_due";
    public const string TenancyEnd = "realestate.tenancy_end";

    // Issue #34 §2.7.
    public const string HoldingMaturity = "investments.holding_maturity";

    // Issue #180: SCPI shares start earning after their entitlement delay.
    public const string HoldingEntitlement = "investments.holding_entitlement";

    // Issue #400: an envelope's next tax date (8 years of a life insurance, 5 of a PEA, a PER's retirement); the label is its code.
    public const string TaxMilestone = "investments.tax_milestone";

    // Tax-per spec §4.6: on 31 December, the PER ceiling left to pay in (a person's, or the household's under pooling) and the part lost.
    public const string PerDeadline = "tax.per_deadline";
    public const string PerCeilingExpiring = "tax.per_ceiling_expiring";

    // Issue #409, the yearly tax calendar (TaxCalendar): the household's events, then a property's with a « taxe foncière » charge.
    public const string TaxFilingDeadline = "tax.filing_deadline";
    public const string TaxNewRate = "tax.new_rate";
    public const string TaxBalanceDue = "tax.balance_due";
    public const string PropertyTaxDue = "realestate.property_tax_due";

    // Issue #716: a rent still unpaid past the watch's grace, dated today, in « À faire » with what is owed.
    public const string RentArrears = "realestate.rent_arrears";

    // Issue #651: a vehicle's next technical inspection and next service.
    public const string VehicleInspection = "assets.vehicle_inspection";
    public const string VehicleService = "assets.vehicle_service";

    /// <summary>A kind of « À faire », never of « À venir » nor the calendar.</summary>
    public static bool IsTodo(string kind) => kind is IncomeGapSoon or RentArrears;
}

/// <summary>
/// Issue #514: an event kind of « À venir », declared by the module that dates it (<see cref="IUpcomingKinds"/>). Issue #240: whether it
/// comes back every period (<see cref="UpcomingCadence.Recurring"/>) or marks a date that happens once (<see cref="UpcomingCadence.Milestone"/>);
/// the calendar's timeline lists the milestones only. Issue #80: <paramref name="Summary"/> is what the calendar feed says of an event from its
/// label, in the dashboard's French; null leaves the event out of the feed.
/// </summary>
public sealed record UpcomingKind(string Kind, string Cadence, Func<string?, string?> Summary);

/// <summary>Issue #514: the event kinds a module dates; Core reads every one the host registers, so a new module adds kinds without touching Core.</summary>
public interface IUpcomingKinds
{
    IReadOnlyList<UpcomingKind> Kinds { get; }
}

/// <summary>Issue #240: an event kind's cadence (<see cref="UpcomingKind.Cadence"/>).</summary>
public static class UpcomingCadence
{
    public const string Recurring = "recurring";
    public const string Milestone = "milestone";
}

/// <summary>Issue #243: the modules « À venir » lists events of (<see cref="UpcomingEvent.Module"/>), in display order.</summary>
public static class CalendarModules
{
    public const string Subscriptions = "subscriptions";
    public const string Loans = "loans";
    public const string Properties = "properties";
    public const string Investments = "investments";
    public const string Income = "income";

    /// <summary>Issue #651: the other assets, a vehicle's inspection and service.</summary>
    public const string Assets = "assets";

    /// <summary>The tax calendar and the PER deadline, about no item.</summary>
    public const string Tax = "tax";

    public static readonly IReadOnlyList<string> All = [Subscriptions, Loans, Properties, Assets, Investments, Income, Tax];

    /// <summary>Issue #241: childcare has no event, only expected debits: a module of the calendar page's amounts, never of the feed.</summary>
    public const string Childcare = "childcare";

    /// <summary>The calendar page's modules with its amounts on (#241).</summary>
    public static readonly IReadOnlyList<string> WithAmounts = [.. All, Childcare];
}

/// <summary>A module's events dated in [<c>today</c>, <c>until</c>], over the items the reader sees in the scope.</summary>
public interface IUpcomingEvents
{
    Task<Result<IReadOnlyList<UpcomingEvent>>> UpcomingAsync(PersonId reader, VisibilityScope scope, LocalDate today, LocalDate until, CancellationToken ct);
}
