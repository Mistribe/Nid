using Nid.RealEstate.Contracts;
using NodaTime;
using UnambitiousFx.Functional.Failures;

namespace Nid.RealEstate.Domain;

/// <summary>SCI spec, « Partners » and « Statement »: the first refusal wins, at the body's field; null when there is none.</summary>
public static class CompanyRules
{
    public static Failure? Partners(IReadOnlyList<CompanyPartner> partners)
    {
        for (var i = 0; i < partners.Count; i++)
        {
            var partner = partners[i];
            if (partner.Shares < 1)
                return Invalid($"partners[{i}].shares", "A partner holds at least one share.");
            if (partner.Person is not null && partner.Name is not null)
                return Invalid($"partners[{i}].name", "A person of the household is not named again.");
            if (partner.Person is null && Text(partner.Name, $"partners[{i}].name") is { } name)
                return name;
        }
        if (partners.All(p => p.Person is null))
            return Invalid("partners", "At least one partner is a person of the household.");
        var people = partners.Where(p => p.Person is not null).Select(p => p.Person).ToList();
        return people.Distinct().Count() != people.Count || partners.DistinctBy(p => p.Id).Count() != partners.Count
            ? Invalid("partners", "A partner appears only once.")
            : null;
    }

    public static Failure? Statement(CompanyStatement statement, IReadOnlyList<CompanyPartner> partners, LocalDate today)
    {
        if (statement.AsOf > today || statement.AsOf.Year < LoanRules.FirstYear)
            return Invalid("asOf", $"A statement is dated from {LoanRules.FirstYear} to today.");
        if (Amount(statement.HouseValue, "houseValue") is { } house)
            return house;
        if (statement.HouseValue == 0m)
            return Invalid("houseValue", "The house has a value above zero.");
        if (Amount(statement.LoanBalance, "loanBalance") is { } loan)
            return loan;
        foreach (var (partner, amount) in statement.Owed)
            if (Amount(amount, "owed") is { } owed)
                return owed;
            else if (partners.All(p => p.Id != partner))
                return Invalid("owed", "A sum is owed to a partner of the SCI.");
        return Note(statement.Note);
    }

    /// <summary>1 to 100 characters, and not only whitespace: the SCI's name, its house's, an outside partner's.</summary>
    public static Failure? Text(string? text, string field)
        => text is null || text.Trim().Length is < 1 or > LoanRules.NameMax
            ? Invalid(field, $"A name is 1 to {LoanRules.NameMax} characters, and not only whitespace.")
            : null;

    public static Failure? Note(string? note)
        => note is { Length: > LoanRules.NoteMax } ? Invalid("note", $"A note has at most {LoanRules.NoteMax} characters.") : null;

    /// <summary>The loans' bounds (two decimals, below 10¹²), zero allowed.</summary>
    private static Failure? Amount(decimal amount, string field)
        => LoanRules.Amount(amount, field) is { } refused ? Invalid(field, refused.Message)
            : amount < 0m ? Invalid(field, "An amount is not negative.") : null;

    private static Failure Invalid(string field, string message)
        => new(CompanyCodes.InvalidField, message, new Dictionary<string, object?> { ["field"] = field });
}
