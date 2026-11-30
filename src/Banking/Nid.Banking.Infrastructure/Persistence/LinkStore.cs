using Microsoft.EntityFrameworkCore;
using Nid.Banking.Application;
using Nid.Banking.Contracts;
using Nid.Banking.Domain;
using Nid.Core.Contracts;
using NodaTime;

namespace Nid.Banking.Infrastructure.Persistence;

public sealed class LinkStore(BankingDbContext db, ICategoryStore categories) : ILinkStore
{
    // ponytail: a key resolved once per scope (an import or a pass links many lines); a merge in another scope meanwhile lands this
    // scope's later lines on the merged category until the next scope.
    private readonly Dictionary<string, Guid?> resolved = [];

    public async Task<IReadOnlyDictionary<Guid, BankLink>> ForTransactionsAsync(IReadOnlyCollection<Guid> transactions, CancellationToken ct)
        => (await db.Links.AsNoTracking().Where(l => transactions.Contains(l.TransactionId)).ToListAsync(ct)).ToDictionary(l => l.TransactionId, ToModel);

    public Task<IReadOnlyList<(BankLink Link, BankTransaction Line)>> ForItemsAsync(IReadOnlyCollection<ItemId> items, CancellationToken ct)
    {
        var ids = items.Select(i => i.Value).ToList();
        return WithLinesAsync(db.Links.Where(l => l.TargetItemId != null && ids.Contains(l.TargetItemId.Value)), ct);
    }

    public Task<IReadOnlyList<(BankLink Link, BankTransaction Line)>> OutcomeSinceAsync(LinkOutcome outcome, LocalDate since, CancellationToken ct)
    {
        var wire = Wire(outcome);
        return WithLinesAsync(
            db.Links.Where(l => l.Outcome == wire && db.Transactions.Any(t => t.Id == l.TransactionId && t.BookedOn >= since)), ct);
    }

    public async Task<IReadOnlyDictionary<Guid, Guid>> EchoAccountsAsync(IReadOnlyCollection<Guid> cardLines, CancellationToken ct)
    {
        var keys = cardLines.Select(CardEchoes.Key).ToList();
        var wire = Wire(LinkOutcome.CardSettlement);
        var echoes = await db.Links.Where(l => l.Outcome == wire && l.TargetKey != null && keys.Contains(l.TargetKey))
            .Join(db.Transactions, l => l.TransactionId, t => t.Id, (l, t) => new { Key = l.TargetKey!, t.AccountId }).ToListAsync(ct);
        var found = new Dictionary<Guid, Guid>();
        foreach (var echo in echoes)
            found.TryAdd(Guid.ParseExact(echo.Key[CardEchoes.KeyPrefix.Length..], "N"), echo.AccountId);
        return found;
    }

    public Task SetAsync(BankLink link, TransactionLinkState state, CancellationToken ct, string? categoryKey = null)
        => SetManyAsync([new LinkWrite(link, state, categoryKey)], ct);

    public async Task SetManyAsync(IReadOnlyList<LinkWrite> writes, CancellationToken ct)
    {
        if (writes.Count == 0)
            return;
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        try
        {
            var ids = writes.Select(w => w.Link.Transaction).Distinct().ToList();
            var rows = await db.Links.Where(l => ids.Contains(l.TransactionId)).ToDictionaryAsync(l => l.TransactionId, ct);
            var lines = await db.Transactions.Where(t => ids.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
            var keys = new Dictionary<Guid, string>();
            foreach (var (link, state, categoryKey) in writes)
            {
                if (!rows.TryGetValue(link.Transaction, out var row))
                    db.Links.Add(rows[link.Transaction] = row = new LinkRow { TransactionId = link.Transaction });

                row.TargetModule = link.TargetModule;
                row.TargetItemId = link.TargetItem?.Value;
                row.TargetKey = link.TargetKey;
                row.CounterpartAccountId = link.CounterpartAccount;
                row.Outcome = Wire(link.Outcome);
                row.ExpectedAmount = link.Expected?.Amount;
                row.ExpectedCurrency = link.Expected?.Currency.Code;
                row.DecidedBy = link.DecidedBy;
                row.DecidedAt = link.DecidedAt;
                lines[link.Transaction].LinkState = Wire(state);
                // #837: only a person's link reaches a line a person unlinked (rules skip it): it lifts the mark.
                lines[link.Transaction].RuleDeclined &= state != TransactionLinkState.Linked;
                if (categoryKey is not null)
                    keys[link.Transaction] = categoryKey;
            }

            await db.SaveChangesAsync(ct);
            foreach (var (key, linked) in keys.ToLookup(k => k.Value, k => k.Key).Select(g => (g.Key, g.ToList())))
                if (await ResolveAsync(key, ct) is { } category)
                    await categories.SetFromLinksAsync(linked, category, ct);
            if (transaction is not null)
                await transaction.CommitAsync(ct);
        }
        catch
        {
            // The caller's transaction rolls back: neither this write nor an earlier one of it (a transfer's other line) may be
            // saved again by the scope's next write.
            db.ChangeTracker.Clear();
            throw;
        }
    }

    public async Task ClearAsync(Guid transaction, TransactionLinkState state, CancellationToken ct)
    {
        await using var scope = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        if (await db.Links.FindAsync([transaction], ct) is { } row)
            db.Links.Remove(row);
        if (await db.Transactions.FindAsync([transaction], ct) is { } line)
        {
            // #837: a person unlinked a linked line; no rule links it again.
            line.RuleDeclined |= state == TransactionLinkState.Unlinked && line.LinkState == Wire(TransactionLinkState.Linked);
            line.LinkState = Wire(state);
        }

        await db.SaveChangesAsync(ct);
        await categories.ClearSourceAsync(
            [transaction], state == TransactionLinkState.Ignored ? [CategorySource.Link, CategorySource.Rule, CategorySource.Hint] : [CategorySource.Link], ct);
        if (scope is not null)
            await scope.CommitAsync(ct);
    }

    private async Task<Guid?> ResolveAsync(string key, CancellationToken ct)
    {
        if (!resolved.TryGetValue(key, out var id))
            resolved[key] = id = await categories.ResolveKeyAsync(key, ct);
        return id;
    }

    public Task<bool> FlowTakenAsync(Guid flowId, CancellationToken ct)
    {
        var key = $"flow:{flowId:N}";
        return db.Links.AnyAsync(l => l.TargetKey == key, ct);
    }

    private async Task<IReadOnlyList<(BankLink Link, BankTransaction Line)>> WithLinesAsync(IQueryable<LinkRow> links, CancellationToken ct)
    {
        var rows = await links.AsNoTracking()
            .Join(db.Transactions, l => l.TransactionId, t => t.Id, (l, t) => new { Link = l, Line = t })
            .OrderBy(x => x.Line.BookedOn).ThenBy(x => x.Line.Id)
            .ToListAsync(ct);
        return rows.Select(x => (ToModel(x.Link), TransactionStore.ToModel(x.Line))).ToList();
    }

    internal static string Wire(TransactionLinkState state) => state switch
    {
        TransactionLinkState.Linked => "linked", TransactionLinkState.Ignored => "ignored", TransactionLinkState.Internal => "internal", _ => "unlinked",
    };

    private static string Wire(LinkOutcome outcome) => outcome switch
    {
        LinkOutcome.AsExpected => "as_expected", LinkOutcome.PriceDiffers => "price_differs", LinkOutcome.Income => "income",
        LinkOutcome.Contribution => "contribution", LinkOutcome.InternalTransfer => "internal_transfer", _ => "card_settlement",
    };

    private static LinkOutcome Outcome(string wire) => wire switch
    {
        "price_differs" => LinkOutcome.PriceDiffers, "income" => LinkOutcome.Income, "contribution" => LinkOutcome.Contribution,
        "internal_transfer" => LinkOutcome.InternalTransfer, "card_settlement" => LinkOutcome.CardSettlement, _ => LinkOutcome.AsExpected,
    };

    private static BankLink ToModel(LinkRow r) => new(
        r.TransactionId, r.TargetModule, r.TargetItemId is { } item ? new ItemId(item) : null, r.TargetKey, r.CounterpartAccountId, Outcome(r.Outcome),
        r.ExpectedAmount is { } amount && Currency.TryCreate(r.ExpectedCurrency, out var currency) && Money.Create(amount, currency).TryGetValue(out var money) ? money : null,
        r.DecidedBy, r.DecidedAt);
}
