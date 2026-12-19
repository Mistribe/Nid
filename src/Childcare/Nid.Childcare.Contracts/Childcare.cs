using NodaTime;

namespace Nid.Childcare.Contracts;

/// <summary>Childcare spec §2: why a planned day was not worked; the contract decides which reasons are not paid.</summary>
public enum AbsenceReason { Family, ParentRtt, ChildSick, CarerAbsent, Holiday, PaidLeave, CarerTraining, FamilyAgreed, CarerSick }

/// <summary>
/// Why the contract ends (IDCC 3239, socle spécifique assistant maternel, art. 119–121; art. 63 for a death): the employer withdraws the
/// child, for the carer's serious or gross misconduct, the approval is changed, suspended or withdrawn, the child dies, the carer resigns,
/// or either party ends it during the trial period.
/// </summary>
public enum EndReason { Withdrawal, Misconduct, Approval, ChildDeath, Resignation, Trial }

/// <summary>How the contract ended: the reason and the day the letter was first presented or handed over, the notice's start.</summary>
public sealed record ContractEnd(EndReason Reason, LocalDate Notified);

/// <summary>Who provides a meal, set per meal in the contract terms: only the nanny's are paid.</summary>
public enum MealProvider { Nanny, Employer }

/// <summary>One day of the weekly template: the child's arrival and departure, and the meals taken.</summary>
public sealed record WeekdaySlot(IsoDayOfWeek Day, LocalTime Arrival, LocalTime Departure, bool Lunch, bool Snack = false);

/// <summary>A template week and the number of weeks of the year it covers; the rotation follows the list order.</summary>
public sealed record WeekType(string Name, int Weeks, IReadOnlyList<WeekdaySlot> Schedule);

/// <summary>The week from this Monday follows the given week type (index) instead of the rotation.</summary>
public sealed record WeekOverride(LocalDate Monday, int WeekType);

/// <summary>Whole weeks without care, from a Monday.</summary>
public sealed record CareGap(LocalDate Monday, int Weeks);

/// <summary>
/// The contract's figures the month needs (spec §2), all in net. <c>FullYear</c>: the one switch between the two kinds of contract
/// (IDCC 3239, socle spécifique assistant maternel art. 97): false, care over 46 weeks or fewer (année incomplète, leave settled in
/// June); true, care over 52 weeks, the carer's 5 weeks of leave included (année complète, leave paid within the monthly pay).
/// </summary>
public sealed record ContractTerms(LocalDate Start, LocalDate? End, decimal NetHourlyRate, decimal OvertimeRate, decimal UpkeepPer9h, decimal? LunchPrice,
    decimal? SnackPrice = null, MealProvider LunchProvider = MealProvider.Nanny, MealProvider SnackProvider = MealProvider.Nanny,
    IReadOnlyList<AbsenceReason>? UnpaidAbsences = null, bool FullYear = false);

/// <summary>One calendar day of a statement. <c>Planned</c>: in the template and not in a gap.</summary>
public sealed record StatementDay(LocalDate Date, bool Planned, bool Present, LocalTime? Arrival, LocalTime? Departure, bool Lunch, AbsenceReason? Absence, bool Snack = false, bool Confirmed = false);

/// <summary>Childcare decision 30: the declaration's fields entered by hand, each over the month's own when given.</summary>
public sealed record DeclaredFigures(
    decimal? NetPay = null, decimal? Upkeep = null, decimal? Meals = null, int? NormalHours = null, int? ActivityDays = null, int? PaidLeaveDays = null,
    decimal? ComplementaryHours = null, decimal? OvertimeHours = null)
{
    public bool AnyNegative => NetPay < 0 || Upkeep < 0 || Meals < 0 || NormalHours < 0 || ActivityDays < 0 || PaidLeaveDays < 0 || ComplementaryHours < 0 || OvertimeHours < 0;
}

/// <summary>Spec §3: the Pajemploi monthly declaration, field by field.</summary>
/// <remarks><c>LeaveIndemnity</c>, <c>RuptureIndemnity</c>: the last declaration's « indemnité compensatrice de congés payés » and « indemnité de
/// rupture » fields, outside the net pay (Pajemploi, « Les indemnités de fin de contrat »); 0 on any other month.</remarks>
public sealed record PajemploiDeclaration(
    int NormalHours, int ActivityDays, int? PaidLeaveDays, decimal ComplementaryHours, decimal OvertimeHours,
    decimal NetPay, decimal Upkeep, decimal Meals, decimal Mileage, decimal LeaveIndemnity = 0m, decimal RuptureIndemnity = 0m);

/// <summary>
/// Spec §3 and §6: the declaration with the pay's parts, the month's cost and the childcare tax base. <c>Contributions</c>: #30, the
/// contributions the CMG leaves to the household, as the Pajemploi summary shows them; in the cost and the tax base. <c>Exemption</c>: the
/// salary contributions Pajemploi waives on the extra hours and adds to what it pays the carer; in the cost and the tax base.
/// <c>PaidLeaveTaken</c>: a full year's leave days the carer took this month within those accrued, paid in the monthly pay; 0 in an incomplete year.
/// <c>Regularisation</c>: the last month's salary balance of an incomplete year (IDCC 3239 art. 124), a part of the net pay, below 0 when the
/// carer was paid for more hours than the child was welcomed.
/// </summary>
public sealed record MonthFigures(
    PajemploiDeclaration Declaration, decimal BasePay, decimal Deduction, decimal ExtraPay, decimal PaidLeavePay,
    decimal Cmg, decimal Cost, decimal TaxBase, int ChildSickDeducted, decimal Contributions = 0m, decimal Exemption = 0m, decimal Regularisation = 0m,
    int PaidLeaveTaken = 0);

/// <summary>The names of <see cref="MealProvider"/>, on the wire and in the database.</summary>
public static class MealProviderCodes
{
    public static string Of(MealProvider provider) => provider == MealProvider.Employer ? "employer" : "nanny";

    public static MealProvider? TryParse(string? name) => name switch { "nanny" => MealProvider.Nanny, "employer" => MealProvider.Employer, _ => null };

    public static MealProvider Parse(string name) => TryParse(name) ?? throw new ArgumentException($"Unknown meal provider {name}.", nameof(name));
}

/// <summary>The snake_case names of <see cref="AbsenceReason"/>, on the wire and in the database.</summary>
public static class AbsenceCodes
{
    /// <summary>The reasons a contract does not pay unless it says otherwise.</summary>
    public static readonly IReadOnlyList<AbsenceReason> DefaultUnpaid = [AbsenceReason.ParentRtt, AbsenceReason.ChildSick, AbsenceReason.CarerAbsent];

    /// <summary>
    /// The reasons deducted whatever the contract: training on working time (Ipéria pays the carer, Ircem declares those
    /// hours to Pajemploi), an absence for the family's convenience the carer agreed to take off the pay, and the carer's own
    /// sickness (the CPAM and Ircem pay her, not the family).
    /// </summary>
    public static readonly IReadOnlyList<AbsenceReason> AlwaysUnpaid = [AbsenceReason.CarerTraining, AbsenceReason.FamilyAgreed, AbsenceReason.CarerSick];

    private static readonly Dictionary<AbsenceReason, string> Names = new()
    {
        [AbsenceReason.Family] = "family", [AbsenceReason.ParentRtt] = "parent_rtt", [AbsenceReason.ChildSick] = "child_sick",
        [AbsenceReason.CarerAbsent] = "carer_absent", [AbsenceReason.Holiday] = "holiday", [AbsenceReason.PaidLeave] = "paid_leave",
        [AbsenceReason.CarerTraining] = "carer_training", [AbsenceReason.FamilyAgreed] = "family_agreed",
        [AbsenceReason.CarerSick] = "carer_sick",
    };

    public static string Of(AbsenceReason reason) => Names[reason];

    public static AbsenceReason? TryParse(string? name) => Names.FirstOrDefault(n => n.Value == name) is { Value: not null } hit ? hit.Key : null;

    public static AbsenceReason Parse(string name) => TryParse(name) ?? throw new ArgumentException($"Unknown absence reason {name}.", nameof(name));
}

/// <summary>The snake_case names of <see cref="EndReason"/>, on the wire and in the database.</summary>
public static class EndReasonCodes
{
    private static readonly Dictionary<EndReason, string> Names = new()
    {
        [EndReason.Withdrawal] = "withdrawal", [EndReason.Misconduct] = "misconduct", [EndReason.Approval] = "approval",
        [EndReason.ChildDeath] = "child_death", [EndReason.Resignation] = "resignation", [EndReason.Trial] = "trial",
    };

    public static string Of(EndReason reason) => Names[reason];

    public static EndReason? TryParse(string? name) => Names.FirstOrDefault(n => n.Value == name) is { Value: not null } hit ? hit.Key : null;
}
