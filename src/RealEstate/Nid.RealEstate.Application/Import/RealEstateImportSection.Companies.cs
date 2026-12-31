using System.Text.Json;
using Nid.Core.Contracts;
using Nid.Platform.Contracts;
using Nid.RealEstate.Contracts;
using UnambitiousFx.Functional;

namespace Nid.RealEstate.Application.Import;

/// <summary>SCI spec: the <c>companies</c> section. No other section names an SCI: it holds its own facts.</summary>
public sealed partial class RealEstateImportSection
{
    public const string CompaniesSection = "companies";

    private sealed class CompanyPlan(StagedEntity entity, CompanyRecord record, ParsedCompany parsed, string path) : ItemPlan(entity, record.Id, path)
    {
        public CompanyRecord Record { get; } = record;
        public ParsedCompany Parsed { get; } = parsed;
    }

    private readonly List<CompanyPlan> companyPlans = [];

    private async Task ValidateCompaniesAsync(IStagedBatches staged, List<ImportIssue> issues, CancellationToken ct)
    {
        companyPlans.Clear();
        var records = ImportSectionKit.ReadAll(staged, CompaniesSection, RealEstateFileJson.Records.CompanyRecord, r => r.Id, issues);
        var known = await imports.FindAsync(EstateTable.Company, records.Select(r => r.Record.Id).ToList(), ct);
        foreach (var (entity, record) in records)
        {
            var path = NidDataJson.Path(CompaniesSection, entity.Index);
            if (!EstateParsing.TryCompany(record, path, Person, today, issues, out var parsed))
                continue;
            if (rules.ValidateOwners(parsed.Visibility, parsed.Owners).TryGetFailure(out var refused))
            {
                issues.Add(ImportIssue.Error(refused!.Code, refused.Message, path + ".partners"));
                continue;
            }
            var plan = new CompanyPlan(entity, record, parsed, path);
            if (await ResolveItemAsync(plan, CompaniesSection, "company", known.GetValueOrDefault(record.Id), parsed.Visibility, parsed.ShareLevel, parsed.Owners,
                    Currency.Eur, issues, ct))
                companyPlans.Add(plan);
        }

        // Locked before they are read, as the screens lock one.
        var replaced = companyPlans.Where(p => p.Mode == Mode.Replaced).OrderBy(p => p.Id.Value).ToList();
        foreach (var plan in replaced)
        {
            await companies.LockAsync(plan.Id, ct);
            // As the screens: any change of the partners takes an owner, even one the owners' basis points do not show.
            var stored = await companies.FindAsync(plan.Id, ct);
            var owners = (await items.FindAsync(plan.Id, ct))?.Owners ?? [];
            if (stored is not null && !Partners(stored.Partners).SequenceEqual(Partners(plan.Parsed.Partners)) && !rules.CanCreate(context.Actor, owners))
            {
                issues.Add(ImportIssue.Error(ImportCodes.NotPermitted, "This replacement changes the partners of an SCI you have no shares in.", plan.Path + ".partners"));
                companyPlans.Remove(plan);
            }
        }
        foreach (var plan in companyPlans)
            Tally(CompaniesSection, Of(plan.Mode));
    }

    private static IEnumerable<(PersonId?, string?, int)> Partners(IReadOnlyList<CompanyPartner> partners) => partners.Select(p => (p.Person, p.Name, p.Shares));

    private async Task<Result> ApplyCompaniesAsync(CancellationToken ct)
    {
        foreach (var plan in companyPlans.Where(p => p.Mode != Mode.Unchanged))
        {
            var (record, parsed) = (plan.Record, plan.Parsed);
            var note = record.Note;
            if (plan.Mode == Mode.Created)
            {
                var made = await items.CreateAsync(new NewItem("realestate", "company", record.Name, parsed.Visibility, Currency.Eur.Code,
                    OwnerShares(parsed.Owners), parsed.ShareLevel), ct);
                if (made.TryGetFailure(out var failure))
                    return Result.Failure(failure!);
                made.TryGetValue(out var id);
                plan.Id = id;
                await companies.CreateAsync(id, record.HouseLabel, note, parsed.Partners, parsed.Statements[0], ct);
            }
            else
            {
                var replaced = await items.ReplaceAsync(plan.Id, record.Name, parsed.Visibility, OwnerShares(parsed.Owners), ct, parsed.ShareLevel);
                if (!replaced.IsSuccess)
                    return replaced;
                var stored = (await companies.FindAsync(plan.Id, ct))!.Statements;
                await companies.UpdateAsync(plan.Id, record.HouseLabel, note, parsed.Partners, ct); // all new: the former ones go with their sums owed
                foreach (var statement in stored)
                    await companies.DeleteStatementAsync(plan.Id, statement.Id, ct);
                await companies.SaveStatementAsync(plan.Id, parsed.Statements[0], ct);
            }
            foreach (var statement in parsed.Statements.Skip(1))
                await companies.SaveStatementAsync(plan.Id, statement, ct);
            await imports.MarkAsync(EstateTable.Company, plan.Id.Value, plan.Mark, ct);
        }
        return Result.Success();
    }

    /// <summary>The readable SCIs, whole, a partner outside the household by name: the file is the household's own.</summary>
    private async Task ExportCompaniesAsync(ExportContext export, IReadOnlyCollection<ItemId> ids, IReadOnlyDictionary<ItemId, ItemAccess> heads,
        Dictionary<string, IReadOnlyList<JsonElement>> sections, CancellationToken ct)
    {
        var stored = (await companies.FindManyAsync(ids, ct)).Where(c => heads.ContainsKey(c.ItemId)).ToList();
        var marks = await imports.MarksAsync(EstateTable.Company, stored.Select(c => c.ItemId).ToList(), ct);
        var fileIds = FileIds.Assign("sci", stored.Select(c => Keyed(c.ItemId.Value, marks)).ToList(), export.Reader);
        var euro = Currency.Eur.Code;

        var records = new List<CompanyRecord>();
        foreach (var c in stored.OrderBy(c => heads[c.ItemId].DisplayName, StringComparer.Ordinal).ThenBy(c => fileIds[c.ItemId.Value], StringComparer.Ordinal))
        {
            var head = heads[c.ItemId];
            export.Expose(c.ItemId);
            // By rank, so that a file imported elsewhere exports the same again.
            var partners = c.Partners.Select((p, i) => (p.Id, Ref: $"partner-{i + 1}")).ToDictionary(p => p.Id, p => p.Ref);
            records.Add(new CompanyRecord
            {
                Id = fileIds[c.ItemId.Value], Name = head.DisplayName, HouseLabel = c.HouseLabel, Note = c.Note,
                Partners = c.Partners.Select(p => new CompanyPartnerRecord
                {
                    Id = partners[p.Id], Person = p.Person is { } person ? export.PersonRef(person) : null, Name = p.Name, Shares = p.Shares,
                }).ToList(),
                Statements = c.Statements.Select(s => new CompanyStatementRecord
                {
                    AsOf = Iso(s.AsOf), HouseValue = Money(s.HouseValue, euro), LoanBalance = Money(s.LoanBalance, euro),
                    Owed = c.Partners.Where(p => s.Owed.ContainsKey(p.Id))
                        .Select(p => new CompanyOwedRecord { Partner = partners[p.Id], Amount = Money(s.Owed[p.Id], euro) }).ToList(),
                    Note = s.Note,
                }).ToList(),
                Visibility = LoanViews.Wire(head.Visibility), ShareLevel = ImportSectionKit.ShareLevelText(head),
            });
        }
        sections[CompaniesSection] = Elements(records);
    }
}
