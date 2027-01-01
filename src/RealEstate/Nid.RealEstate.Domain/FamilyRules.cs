using Nid.RealEstate.Contracts;
using NodaTime;
using UnambitiousFx.Functional.Failures;

namespace Nid.RealEstate.Domain;

/// <summary>Succession spec, « The family situation »: the first refusal wins, at the body's field; null when there is none.</summary>
public static class FamilyRules
{
    public const int RelativesMax = 50;

    public const int GiftsMax = 50;

    /// <param name="of">The partner whose situation it is.</param>
    public static Failure? Check(FamilySituation s, IReadOnlyList<CompanyPartner> partners, CompanyPartner of, LocalDate today)
    {
        if (s.Union == FamilyUnion.Married != s.Regime is not null)
            return Invalid("regime", "A marriage, and only a marriage, has a regime.");
        if (s.Relatives.Count > RelativesMax)
            return Invalid("relatives", $"At most {RelativesMax} relatives.");
        for (var i = 0; i < s.Relatives.Count; i++)
            if (Relative(s.Relatives[i], $"relatives[{i}]", partners, of, today) is { } refused)
                return refused;

        var people = s.Relatives.Where(r => r.Person is not null).Select(r => r.Person).ToList();
        var outside = s.Relatives.Where(r => r.Partner is not null).Select(r => r.Partner).ToList();
        if (people.Distinct().Count() != people.Count || outside.Distinct().Count() != outside.Count)
            return Invalid("relatives", "A relative appears only once.");
        if (s.Relatives.Count(r => r.Link == FamilyLink.Partner) != (s.Union == FamilyUnion.None ? 0 : 1))
            return Invalid("relatives", "A marriage or a PACS names one partner, and nothing else does.");
        if (s.Relatives.Count(r => r.Link == FamilyLink.Parent) > 2)
            return Invalid("relatives", "At most two parents.");
        var wills = Enumerable.Range(0, s.Relatives.Count).Where(i => s.Relatives[i].WillPercent is not null).ToList();
        if (wills.Count > 1)
            return Invalid($"relatives[{wills[1]}].willPercent", "The will names one person.");

        return s.OtherAssets is { } other ? Amount(other, "otherAssets", other >= 0m)
            : of.Person is null ? Invalid("otherAssets", "What a partner outside the household owns besides the SCI is typed, 0 included.") : null;
    }

    private static Failure? Relative(FamilyRelative r, string at, IReadOnlyList<CompanyPartner> partners, CompanyPartner of, LocalDate today)
    {
        if (r.Name is not null && (r.Person is not null || r.Partner is not null))
            return Invalid($"{at}.name", "A person of the household or a partner is not named again.");
        if (r.Partner is not null && (r.Person is not null || r.Partner == of.Id || partners.All(p => p.Id != r.Partner || p.Person is not null)))
            return Invalid($"{at}.partnerId", "Another partner of the SCI, outside the household.");
        if (r.Person is not null && r.Person == of.Person)
            return Invalid($"{at}.personId", "A partner is not their own relative.");
        if (r.Person is null && r.Partner is null && CompanyRules.Text(r.Name, "") is { } name)
            return Invalid($"{at}.name", name.Message);
        if (r.BirthDate is { } birth && !Past(birth, today))
            return Invalid($"{at}.birthDate", $"A date from {LoanRules.FirstYear} to today.");
        if (r.WillPercent is { } percent && (percent is <= 0m or > 100m || decimal.Round(percent, 2) != percent))
            return Invalid($"{at}.willPercent", "A percentage above 0 and up to 100, with two decimals at most.");
        if (r.Gifts.Count > GiftsMax)
            return Invalid($"{at}.gifts", $"At most {GiftsMax} gifts.");
        for (var i = 0; i < r.Gifts.Count; i++)
            if (!Past(r.Gifts[i].On, today))
                return Invalid($"{at}.gifts[{i}].on", $"A date from {LoanRules.FirstYear} to today.");
            else if (Amount(r.Gifts[i].Amount, $"{at}.gifts[{i}].amount", r.Gifts[i].Amount > 0m) is { } refused)
                return refused;
        return null;
    }

    private static bool Past(LocalDate on, LocalDate today) => on <= today && on.Year >= LoanRules.FirstYear;

    private static Failure? Amount(decimal amount, string field, bool inRange)
        => LoanRules.Amount(amount, field) is { } refused ? Invalid(field, refused.Message)
            : inRange ? null : Invalid(field, "An amount is not negative, and a gift is above zero.");

    private static Failure Invalid(string field, string message)
        => new(CompanyCodes.InvalidFamilyField, message, new Dictionary<string, object?> { ["field"] = field });
}
