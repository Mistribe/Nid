using Nid.Core.Contracts;
using Nid.Platform.Contracts;
using Nid.RealEstate.Contracts;
using Nid.RealEstate.Domain;
using NodaTime;

namespace Nid.RealEstate.Application.Import;

/// <summary>An SCI record, parsed; its partners and statements have new ids. The owners, its household partners, carry their kind.</summary>
internal sealed record ParsedCompany(
    IReadOnlyList<CompanyPartner> Partners, IReadOnlyList<CompanyStatement> Statements, Visibility Visibility, ShareLevel ShareLevel, IReadOnlyList<Owner> Owners);

internal static partial class EstateParsing
{
    /// <summary>An SCI's own rules: <see cref="CompanyRules"/>. <paramref name="today"/> is null on receipt, as a property's.</summary>
    public static bool TryCompany(CompanyRecord r, string path, Func<string, ResolvedPerson?> person, LocalDate? today,
        List<ImportIssue> issues, out ParsedCompany parsed)
    {
        parsed = null!;
        if (!NoNulls(r, path, issues))
            return false;
        var ok = TryVisibility(r.Visibility, path, issues, out var visibility)
                 & TryShareLevel(r.ShareLevel, r.Visibility, path, issues, out var level)
                 & Check(CompanyRules.Text(r.Name, "name") ?? CompanyRules.Text(r.HouseLabel, "houseLabel") ?? CompanyRules.Note(r.Note), path, issues);

        var ids = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var kinds = new Dictionary<PersonId, PersonKind>();
        var partners = new List<CompanyPartner>();
        for (var i = 0; i < r.Partners.Count; i++)
        {
            var (p, at) = (r.Partners[i], $"{path}.partners[{i}]");
            var id = Guid.CreateVersion7();
            if (!ids.TryAdd(p.Id, id))
            {
                issues.Add(ImportIssue.Error(ImportCodes.DuplicateId, $"'{p.Id}' appears twice in the partners.", at + ".id"));
                ok = false;
            }
            var found = p.Person is { } reference ? person(reference) : null;
            if (p.Person is not null && found is null)
            {
                issues.Add(ImportIssue.Error(ImportCodes.UnresolvedReference, $"'{p.Person}' is not in persons.", at + ".person"));
                ok = false;
            }
            if (found is not null)
                kinds[found.Id] = found.Kind;
            partners.Add(new CompanyPartner(id, found?.Id, p.Name?.Trim(), p.Shares));
        }
        if (!ok)
            return false;
        // The rule's field is already the file's path: partners[0].shares.
        if (CompanyRules.Partners(partners) is { } refused)
        {
            issues.Add(ImportIssue.Error(refused.Code, refused.Message, $"{path}.{LoanPaths.FieldOf(refused)}"));
            return false;
        }

        if (r.Statements.Count == 0)
            return Invalid(issues, path + ".statements", "An SCI has at least one statement.");
        var statements = new List<CompanyStatement>();
        for (var i = 0; i < r.Statements.Count; i++)
        {
            var at = $"{path}.statements[{i}]";
            if (!TryStatement(r.Statements[i], at, ids, partners, today, issues, out var statement))
                ok = false;
            else if (statements.Any(s => s.AsOf == statement.AsOf))
            {
                issues.Add(ImportIssue.Error(CompanyCodes.StatementExists, "The SCI already has a statement on this date.", at + ".as_of"));
                ok = false;
            }
            else
                statements.Add(statement);
        }
        if (!ok)
            return false;
        parsed = new ParsedCompany(partners, statements, visibility, level,
            CompanyMath.OwnerShares(partners).Select(o => new Owner(o.PersonId, kinds[o.PersonId], o.ShareBp)).ToList());
        return true;
    }

    private static bool TryStatement(CompanyStatementRecord r, string path, Dictionary<string, Guid> ids, List<CompanyPartner> partners,
        LocalDate? today, List<ImportIssue> issues, out CompanyStatement statement)
    {
        statement = null!;
        var ok = TryDate(r.AsOf, path + ".as_of", issues, out var asOf)
                 & TryMoney(r.HouseValue, path + ".house_value", Currency.Eur, issues, out var house)
                 & TryMoney(r.LoanBalance, path + ".loan_balance", Currency.Eur, issues, out var loan);
        var owed = new Dictionary<Guid, decimal>();
        for (var i = 0; i < (r.Owed?.Count ?? 0); i++)
        {
            var (line, at) = (r.Owed![i], $"{path}.owed[{i}]");
            if (!TryMoney(line.Amount, at + ".amount", Currency.Eur, issues, out var amount))
                ok = false;
            else if (!ids.TryGetValue(line.Partner, out var partner))
            {
                issues.Add(ImportIssue.Error(ImportCodes.UnresolvedReference, $"'{line.Partner}' names no partner of this SCI.", at + ".partner"));
                ok = false;
            }
            else if (!owed.TryAdd(partner, amount!.Value))
                ok = Invalid(issues, at + ".partner", "A partner is owed one sum.");
        }
        if (!ok)
            return false;
        statement = new CompanyStatement(Guid.CreateVersion7(), asOf!.Value, house!.Value, loan!.Value, owed, r.Note);
        return Check(CompanyRules.Statement(statement, partners, today ?? LocalDate.MaxIsoValue), path, issues);
    }

    private static bool NoNulls(CompanyRecord r, string path, List<ImportIssue> issues)
        => ImportSectionKit.NoNulls(r.Partners, path + ".partners", issues)
           & (ImportSectionKit.NoNulls(r.Statements, path + ".statements", issues)
              && r.Statements.Select((s, i) => ImportSectionKit.NoNulls(s.Owed ?? [], $"{path}.statements[{i}].owed", issues)).ToList().TrueForAll(ok => ok));
}
