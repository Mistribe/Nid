using NodaTime;

namespace Nid.Assets.Domain;

/// <summary>#651: the next technical inspection and what it is based on (one of <see cref="VehicleInspection"/>'s bases).</summary>
public sealed record NextInspection(LocalDate On, string Basis);

/// <summary>
/// #651: a private car's technical inspection in France: the first 4 years after its registration, then every 2 years after the last one.
/// Private cars only: motorbikes and utility vehicles follow other rules, out of scope.
/// </summary>
public static class VehicleInspection
{
    /// <summary>The household typed the date.</summary>
    public const string Household = "household";

    /// <summary>Suggested 4 years after the registration: no inspection is recorded yet.</summary>
    public const string Registration = "registration";

    /// <summary>Suggested 2 years after the last recorded inspection.</summary>
    public const string LastInspection = "last_inspection";

    public const int FirstAfterYears = 4;
    public const int EveryYears = 2;

    /// <summary>
    /// The suggestion: 2 years after the last recorded inspection, else 4 years after the registration, kept even when it is past (the
    /// inspection is then overdue, never stepped forward on a guess); none without either.
    /// </summary>
    public static NextInspection? Suggest(LocalDate? registeredOn, LocalDate? lastInspection)
        => lastInspection is { } last ? new NextInspection(last.PlusYears(EveryYears), LastInspection)
            : registeredOn is { } registered ? new NextInspection(registered.PlusYears(FirstAfterYears), Registration)
            : null;

    /// <summary>
    /// The date to show: the household's while it is later than the last recorded inspection (recording one moves the date on, even after
    /// the household changed it), else the suggestion.
    /// </summary>
    public static NextInspection? Next(LocalDate? stored, LocalDate? registeredOn, LocalDate? lastInspection)
        => stored is { } on && (lastInspection is null || on > lastInspection) ? new NextInspection(on, Household) : Suggest(registeredOn, lastInspection);
}
