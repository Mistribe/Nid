using Microsoft.EntityFrameworkCore;
using Nid.Core.Contracts;
using Nid.RealEstate.Application;
using Nid.RealEstate.Contracts;

namespace Nid.RealEstate.Infrastructure.Persistence;

/// <summary>Every write goes through the change tracker, which the write log reads.</summary>
public sealed class CompanyStore(RealEstateDbContext db) : ICompanyStore
{
    public async Task CreateAsync(
        ItemId item, string houseLabel, string? note, IReadOnlyList<CompanyPartner> partners, CompanyStatement first, CancellationToken ct)
    {
        db.Companies.Add(new CompanyRow { ItemId = item.Value, HouseLabel = houseLabel, Note = note });
        for (var i = 0; i < partners.Count; i++)
            AddPartner(item, partners[i], i);
        await FillStatementAsync(item, first, ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task<StoredCompany?> FindAsync(ItemId item, CancellationToken ct)
        => (await FindManyAsync([item], ct)).SingleOrDefault();

    public async Task<IReadOnlyList<StoredCompany>> FindManyAsync(IReadOnlyCollection<ItemId> items, CancellationToken ct)
    {
        var ids = items.Select(i => i.Value).ToList();
        var rows = await db.Companies.AsNoTracking().Where(c => ids.Contains(c.ItemId)).ToListAsync(ct);
        if (rows.Count == 0)
            return [];

        var found = rows.Select(c => c.ItemId).ToList();
        var partners = (await db.CompanyPartners.AsNoTracking().Where(p => found.Contains(p.CompanyItemId)).ToListAsync(ct)).ToLookup(p => p.CompanyItemId);
        var statements = (await db.CompanyStatements.AsNoTracking().Where(s => found.Contains(s.CompanyItemId)).ToListAsync(ct)).ToLookup(s => s.CompanyItemId);
        var owed = (await db.CompanyPartnerAccounts.AsNoTracking().Where(a => found.Contains(a.CompanyItemId)).ToListAsync(ct)).ToLookup(a => a.StatementId);

        return rows.Select(r => new StoredCompany(new ItemId(r.ItemId), r.HouseLabel, r.Note,
                partners[r.ItemId].OrderBy(p => p.Seq)
                    .Select(p => new CompanyPartner(p.Id, p.PersonId is { } person ? new PersonId(person) : null, p.Name, p.Shares)).ToList(),
                statements[r.ItemId].OrderBy(s => s.AsOf)
                    .Select(s => new CompanyStatement(s.Id, s.AsOf, s.HouseValue, s.LoanBalance, owed[s.Id].ToDictionary(a => a.PartnerId, a => a.Amount), s.Note)).ToList(),
                r.Version))
            .ToList();
    }

    public Task LockAsync(ItemId item, CancellationToken ct)
        => db.Database.ExecuteSqlAsync($"select 1 from realestate.company where item_id = {item.Value} for update", ct);

    public async Task UpdateAsync(ItemId item, string houseLabel, string? note, IReadOnlyList<CompanyPartner> partners, CancellationToken ct)
    {
        var company = await TouchAsync(item, ct);
        company.HouseLabel = houseLabel;
        company.Note = note;

        var rows = await db.CompanyPartners.Where(p => p.CompanyItemId == item.Value).ToDictionaryAsync(p => p.Id, ct);
        var gone = rows.Keys.Except(partners.Select(p => p.Id)).ToList();
        // Read and removed one by one, not left to the database's cascade: the write log sees them.
        db.CompanyPartnerAccounts.RemoveRange(await db.CompanyPartnerAccounts.Where(a => gone.Contains(a.PartnerId)).ToListAsync(ct));
        foreach (var relative in await db.PartnerRelatives.Where(r => r.LinkedPartnerId != null && gone.Contains(r.LinkedPartnerId.Value) && !gone.Contains(r.PartnerId)).ToListAsync(ct))
            (relative.LinkedPartnerId, relative.Name) = (null, rows[relative.LinkedPartnerId!.Value].Name);
        foreach (var partner in gone)
            await RemoveFamilyAsync(item, partner, ct);
        db.CompanyPartners.RemoveRange(gone.Select(id => rows[id]));
        for (var i = 0; i < partners.Count; i++)
            if (rows.TryGetValue(partners[i].Id, out var row))
                Fill(row, partners[i], i);
            else
                AddPartner(item, partners[i], i);
        await db.SaveChangesAsync(ct);
    }

    public async Task SaveStatementAsync(ItemId item, CompanyStatement statement, CancellationToken ct)
    {
        await TouchAsync(item, ct);
        await FillStatementAsync(item, statement, ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteStatementAsync(ItemId item, Guid statement, CancellationToken ct)
    {
        await TouchAsync(item, ct);
        db.CompanyPartnerAccounts.RemoveRange(
            await db.CompanyPartnerAccounts.Where(a => a.StatementId == statement && a.CompanyItemId == item.Value).ToListAsync(ct));
        db.CompanyStatements.Remove(await db.CompanyStatements.SingleAsync(s => s.Id == statement && s.CompanyItemId == item.Value, ct));
        await db.SaveChangesAsync(ct);
    }

    public async Task<FamilySituation?> FindFamilyAsync(ItemId item, Guid partner, CancellationToken ct)
    {
        if (await db.PartnerFamilies.AsNoTracking().SingleOrDefaultAsync(f => f.PartnerId == partner && f.CompanyItemId == item.Value, ct) is not { } row)
            return null;
        var relatives = await db.PartnerRelatives.AsNoTracking().Where(r => r.PartnerId == partner).OrderBy(r => r.Seq).ToListAsync(ct);
        var ids = relatives.Select(r => r.Id).ToList();
        var gifts = (await db.PartnerGifts.AsNoTracking().Where(g => ids.Contains(g.RelativeId)).OrderBy(g => g.Seq).ToListAsync(ct)).ToLookup(g => g.RelativeId);
        return new FamilySituation(Parse<FamilyUnion>(row.FamilyUnion), row.Regime is null ? null : Parse<MarriageRegime>(row.Regime),
            row.SharesOfCouple, row.PartnerSharesOfCouple, row.GiftBetweenSpouses,
            relatives.Select(r => new FamilyRelative(r.Id, Parse<FamilyLink>(r.Link), r.PersonId is { } person ? new PersonId(person) : null, r.LinkedPartnerId, r.Name,
                r.BirthDate, r.OfCouple, gifts[r.Id].Select(g => new FamilyGift(g.GivenOn, g.Amount, g.Exempt)).ToList(), r.WillPercent)).ToList(),
            row.OtherAssets);
    }

    public async Task SaveFamilyAsync(ItemId item, Guid partner, FamilySituation situation, CancellationToken ct)
    {
        await TouchAsync(item, ct);
        var row = await RemoveRelativesAsync(item, partner, ct);
        if (row is null)
            db.PartnerFamilies.Add(row = new PartnerFamilyRow { PartnerId = partner, CompanyItemId = item.Value });
        row.FamilyUnion = LoanWire.Of(situation.Union);
        row.Regime = situation.Regime is { } regime ? LoanWire.Of(regime) : null;
        row.SharesOfCouple = situation.SharesOfCouple;
        row.PartnerSharesOfCouple = situation.PartnerSharesOfCouple;
        row.GiftBetweenSpouses = situation.GiftBetweenSpouses;
        row.OtherAssets = situation.OtherAssets;
        for (var i = 0; i < situation.Relatives.Count; i++)
        {
            var r = situation.Relatives[i];
            db.PartnerRelatives.Add(new PartnerRelativeRow
            {
                Id = r.Id, PartnerId = partner, CompanyItemId = item.Value, Seq = i, Link = LoanWire.Of(r.Link), PersonId = r.Person?.Value,
                LinkedPartnerId = r.Partner, Name = r.Name, BirthDate = r.BirthDate, OfCouple = r.OfCouple, WillPercent = r.WillPercent,
            });
            db.PartnerGifts.AddRange(r.Gifts.Select((g, j) => new PartnerGiftRow
            {
                Id = Guid.CreateVersion7(), RelativeId = r.Id, CompanyItemId = item.Value, Seq = j, GivenOn = g.On, Amount = g.Amount, Exempt = g.Exempt,
            }));
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteFamilyAsync(ItemId item, Guid partner, CancellationToken ct)
    {
        await TouchAsync(item, ct);
        await RemoveFamilyAsync(item, partner, ct);
        await db.SaveChangesAsync(ct);
    }

    private async Task RemoveFamilyAsync(ItemId item, Guid partner, CancellationToken ct)
    {
        if (await RemoveRelativesAsync(item, partner, ct) is { } row)
            db.PartnerFamilies.Remove(row);
    }

    /// <summary>Marks the situation's relatives and gifts as removed, and answers its own row.</summary>
    private async Task<PartnerFamilyRow?> RemoveRelativesAsync(ItemId item, Guid partner, CancellationToken ct)
    {
        var relatives = await db.PartnerRelatives.Where(r => r.PartnerId == partner && r.CompanyItemId == item.Value).ToListAsync(ct);
        var ids = relatives.Select(r => r.Id).ToList();
        db.PartnerGifts.RemoveRange(await db.PartnerGifts.Where(g => ids.Contains(g.RelativeId)).ToListAsync(ct));
        db.PartnerRelatives.RemoveRange(relatives);
        return await db.PartnerFamilies.SingleOrDefaultAsync(f => f.PartnerId == partner && f.CompanyItemId == item.Value, ct);
    }

    private static T Parse<T>(string text) where T : struct, Enum
        => LoanWire.TryParse<T>(text, out var value) ? value : throw new InvalidOperationException($"'{text}' is not a stored {typeof(T).Name}.");

    /// <summary>The SCI's row, written again even when nothing of it changed: its version moves with its parts.</summary>
    private async Task<CompanyRow> TouchAsync(ItemId item, CancellationToken ct)
    {
        var row = await db.Companies.SingleAsync(c => c.ItemId == item.Value, ct);
        db.Entry(row).State = EntityState.Modified;
        return row;
    }

    private async Task FillStatementAsync(ItemId item, CompanyStatement statement, CancellationToken ct)
    {
        var row = await db.CompanyStatements.SingleOrDefaultAsync(s => s.Id == statement.Id && s.CompanyItemId == item.Value, ct);
        if (row is null)
            db.CompanyStatements.Add(row = new CompanyStatementRow { Id = statement.Id, CompanyItemId = item.Value });
        row.AsOf = statement.AsOf;
        row.HouseValue = statement.HouseValue;
        row.LoanBalance = statement.LoanBalance;
        row.Note = statement.Note;

        var accounts = await db.CompanyPartnerAccounts.Where(a => a.StatementId == statement.Id).ToDictionaryAsync(a => a.PartnerId, ct);
        db.CompanyPartnerAccounts.RemoveRange(accounts.Values.Where(a => !statement.Owed.ContainsKey(a.PartnerId)));
        foreach (var (partner, amount) in statement.Owed)
            if (accounts.TryGetValue(partner, out var account))
                account.Amount = amount;
            else
                db.CompanyPartnerAccounts.Add(new CompanyPartnerAccountRow
                {
                    StatementId = statement.Id, PartnerId = partner, CompanyItemId = item.Value, Amount = amount,
                });
    }

    private void AddPartner(ItemId item, CompanyPartner partner, int seq)
    {
        var row = new CompanyPartnerRow { Id = partner.Id, CompanyItemId = item.Value };
        Fill(row, partner, seq);
        db.CompanyPartners.Add(row);
    }

    private static void Fill(CompanyPartnerRow row, CompanyPartner partner, int seq)
    {
        row.Seq = seq;
        row.PersonId = partner.Person?.Value;
        row.Name = partner.Name;
        row.Shares = partner.Shares;
    }
}
