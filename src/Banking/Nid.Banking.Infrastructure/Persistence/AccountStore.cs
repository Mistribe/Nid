using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Nid.Banking.Application;
using Nid.Banking.Contracts;
using Nid.Banking.Domain;
using Nid.Core.Contracts;
using NodaTime;
using Npgsql;
using UnambitiousFx.Functional;
using UnambitiousFx.Functional.Failures;

namespace Nid.Banking.Infrastructure.Persistence;

public sealed class AccountStore(BankingDbContext db) : IAccountStore
{
    private const string EnvelopeIndex = "ix_account_envelope_item_id";

    public async Task<IReadOnlyList<BankAccount>> UpsertFromSessionAsync(Guid connection, IReadOnlyList<SessionAccount> accounts, CancellationToken ct)
    {
        var creator = await db.Connections.Where(c => c.Id == connection).Select(c => c.PersonId).SingleAsync(ct);
        var result = new List<BankAccount>(accounts.Count);
        foreach (var seen in accounts)
        {
            var iban = Compact(seen.Iban);
            var ibanHash = iban is null ? null : SHA256.HashData(Encoding.UTF8.GetBytes(iban));

            var row = ibanHash is null ? null : await db.Accounts.SingleOrDefaultAsync(a => a.IbanHash == ibanHash, ct);
            if (row is null
                && await db.Sources.Where(s => s.IdentificationHash == seen.IdentificationHash).Select(s => (Guid?)s.AccountId).FirstOrDefaultAsync(ct) is { } known)
                row = await db.Accounts.SingleAsync(a => a.Id == known, ct);
            if (row is null)
            {
                row = new AccountRow
                {
                    Id = Guid.CreateVersion7(), Name = seen.Name, Kind = Wire(AccountKinds.From(seen.CashAccountType)),
                    Currency = seen.Currency.ToUpperInvariant(), CreatedByPersonId = creator,
                };
                db.Accounts.Add(row);
            }

            // An account first seen without its IBAN takes it when a session gives it.
            row.IbanHash ??= ibanHash;
            row.IbanMasked ??= iban?[^Math.Min(4, iban.Length)..] ?? seen.NumberLast4;
            // The bank's name follows its latest session, unless that gives none where a readable one is kept (a statement file's);
            // the household's own name is another column.
            if (seen.Name.Length > 0 || AccountNames.IsCode(row.Name))
                row.Name = seen.Name;
            row.CardDebit = seen.Debit is { } debit ? Wire(debit) : row.CardDebit;
            (row.Holder, row.Product) = (seen.Holder ?? row.Holder, seen.Product ?? row.Product);
            // #355: an account first seen in « no currency » takes the one a later session states.
            if (row.Currency == Currency.None.Code && Currency.TryCreate(seen.Currency.ToUpperInvariant(), out var stated))
                row.Currency = stated.Code;

            if (await db.Sources.FindAsync([row.Id, connection], ct) is { } source)
            {
                source.ProviderUid = seen.Uid;
                source.IdentificationHash = seen.IdentificationHash;
            }
            else
            {
                db.Sources.Add(new AccountSourceRow { AccountId = row.Id, ConnectionId = connection, ProviderUid = seen.Uid, IdentificationHash = seen.IdentificationHash });
            }

            // Saved one by one, so a later account of the same session finds this one by its IBAN or hash.
            await db.SaveChangesAsync(ct);
            result.Add(ToAccount(row));
        }

        // An account the new consent leaves out keeps the old session's uid, which fails every night: it stays, no longer read here.
        var seenIds = result.Select(a => a.Id).ToList();
        db.Sources.RemoveRange(await db.Sources.Where(s => s.ConnectionId == connection && !seenIds.Contains(s.AccountId)).ToListAsync(ct));
        await db.SaveChangesAsync(ct);
        return result;
    }

    public async Task<BankAccount?> FindAsync(Guid id, CancellationToken ct)
        => await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id, ct) is { } row ? ToAccount(row) : null;

    public async Task<IReadOnlyList<BankAccount>> FindManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
        => (await db.Accounts.AsNoTracking().Where(a => ids.Contains(a.Id)).ToListAsync(ct)).Select(ToAccount).ToList();

    public async Task<BankAccount?> FindFromFileAsync(string? iban, string accountId, CancellationToken ct)
    {
        var (ibanHash, identification) = FileKeys(iban, accountId);
        var row = ibanHash is null
            ? await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => db.Sources.Any(s => s.AccountId == a.Id && s.IdentificationHash == identification), ct)
            : await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.IbanHash == ibanHash, ct);
        return row is null ? null : ToAccount(row);
    }

    public async Task<BankAccount> UpsertFromFileAsync(
        Guid fileConnection, string? iban, string accountId, string currency, string name, CancellationToken ct,
        BankAccountKind kind = BankAccountKind.Checking, string? ibanLast4 = null)
    {
        if (await FindFromFileAsync(iban, accountId, ct) is { } found)
            return found;

        var (ibanHash, identification) = FileKeys(iban, accountId);
        var compact = Compact(iban);
        var creator = await db.Connections.Where(c => c.Id == fileConnection).Select(c => c.PersonId).SingleAsync(ct);
        var row = new AccountRow
        {
            Id = Guid.CreateVersion7(), IbanHash = ibanHash, IbanMasked = compact?[^Math.Min(4, compact.Length)..] ?? ibanLast4, Name = name,
            Kind = Wire(kind), Currency = currency, CreatedByPersonId = creator,
        };
        db.Accounts.Add(row);
        db.Sources.Add(new AccountSourceRow { AccountId = row.Id, ConnectionId = fileConnection, ProviderUid = identification, IdentificationHash = identification });
        await db.SaveChangesAsync(ct);
        return ToAccount(row);
    }

    public async Task AddFileSourceAsync(Guid account, Guid fileConnection, string? iban, string accountId, CancellationToken ct)
    {
        // ponytail: one source per account and connection (the key): a second file key of an account the file connection already sees is not remembered.
        if (await db.Sources.FindAsync([account, fileConnection], ct) is not null)
            return;
        var (_, identification) = FileKeys(iban, accountId);
        db.Sources.Add(new AccountSourceRow { AccountId = account, ConnectionId = fileConnection, ProviderUid = identification, IdentificationHash = identification });
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlySet<Guid>> StatementOnlyAsync(IReadOnlyCollection<Guid> accounts, CancellationToken ct)
        => (await db.Accounts.AsNoTracking()
                .Where(a => accounts.Contains(a.Id) && db.Sources.Any(s => s.AccountId == a.Id)
                    && !db.Sources.Any(s => s.AccountId == a.Id && db.Connections.Any(c => c.Id == s.ConnectionId && c.Source != "file"))
                    && !db.Transactions.Any(t => t.AccountId == a.Id && t.FetchedVia == "api"))
                .Select(a => a.Id).ToListAsync(ct))
            .ToHashSet();

    /// <summary>The category sources a person chose: a twin holding one keeps it.</summary>
    private static readonly string[] Chosen = ["hand", "assistant", "split"];

    public async Task<bool> MergeAsync(Guid source, Guid target, IReadOnlyDictionary<Guid, Guid> dropped, bool moveSources, CancellationToken ct)
    {
        var from = await db.Accounts.SingleAsync(a => a.Id == source, ct);
        var into = await db.Accounts.SingleAsync(a => a.Id == target, ct);
        if (from.IbanHash is { } iban && into.IbanHash is { } held && !iban.SequenceEqual(held))
            return false;

        // A dropped line hands its twin what the household put on it, where the twin has none of its own.
        var (ids, twinIds) = (dropped.Keys.ToList(), dropped.Values.Distinct().ToList());
        var lines = await db.Transactions.Where(t => ids.Contains(t.Id) || twinIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        var links = await db.Links.Where(l => ids.Contains(l.TransactionId)).ToDictionaryAsync(l => l.TransactionId, ct);
        var parts = await db.TransactionParts.Where(p => ids.Contains(p.TransactionId)).ToListAsync(ct);
        foreach (var (id, twinId) in dropped)
        {
            var (line, twin) = (lines[id], lines[twinId]);
            twin.Note ??= line.Note;
            var linked = false;
            if (links.TryGetValue(id, out var link))
            {
                db.Links.Remove(link);
                if (twin.LinkState == "unlinked")
                {
                    db.Links.Add(new LinkRow
                    {
                        TransactionId = twinId, TargetModule = link.TargetModule, TargetItemId = link.TargetItemId, TargetKey = link.TargetKey,
                        CounterpartAccountId = link.CounterpartAccountId == source ? target : link.CounterpartAccountId, Outcome = link.Outcome,
                        ExpectedAmount = link.ExpectedAmount, ExpectedCurrency = link.ExpectedCurrency, DecidedBy = link.DecidedBy, DecidedAt = link.DecidedAt,
                    });
                    (twin.LinkState, linked) = (line.LinkState, true);
                }
            }
            else if (line.LinkState == "ignored" && twin.LinkState == "unlinked")
            {
                // As LinkStore.ClearAsync ignores a line: no category but a person's.
                twin.LinkState = "ignored";
                if (twin.CategorySource is "link" or "rule" or "hint")
                    (twin.CategoryId, twin.CategorySource, twin.CategoryRuleId, twin.CategorisedAt, twin.CategorisedBy) = (null, null, null, null, null);
            }
            // #837: a person unlinked it: no link rule links its twin either.
            if (twin.LinkState == "unlinked")
                twin.RuleDeclined |= line.RuleDeclined;
            if (!Chosen.Contains(twin.CategorySource) && twin.LinkState != "ignored" && (Chosen.Contains(line.CategorySource) || (linked && line.CategorySource == "link")))
            {
                (twin.CategoryId, twin.CategorySource, twin.CategoryRuleId, twin.CategorisedAt, twin.CategorisedBy)
                    = (line.CategoryId, line.CategorySource, null, line.CategorisedAt, line.CategorisedBy);
                foreach (var part in parts.Where(p => p.TransactionId == id))
                    part.TransactionId = twinId;
            }
        }
        // An echo names the card line it echoes: its twin now.
        var echoes = dropped.ToDictionary(d => CardEchoes.Key(d.Key), d => CardEchoes.Key(d.Value));
        var echoKeys = echoes.Keys.ToList();
        foreach (var echo in await db.Links.Where(l => l.TargetKey != null && echoKeys.Contains(l.TargetKey)).ToListAsync(ct))
            echo.TargetKey = echoes[echo.TargetKey!];
        await db.SaveChangesAsync(ct);
        await db.Transactions.Where(t => ids.Contains(t.Id)).ExecuteDeleteAsync(ct);
        // Gone from the database: the account's removal must not delete them again.
        foreach (var id in ids)
            db.Entry(lines[id]).State = EntityState.Detached;

        // The other lines keep their ids, so everything that names them follows; the next pass reads them as the target's.
        await db.Transactions.Where(t => t.AccountId == source).ExecuteUpdateAsync(u => u
            .SetProperty(t => t.AccountId, target)
            .SetProperty(t => t.ReconciledAt, t => t.LinkState == "ignored" ? t.ReconciledAt : null), ct);
        var rules = await db.Rules.Where(r => r.AccountId == source || r.AccountId == target).ToListAsync(ct);
        foreach (var rule in rules.Where(r => r.AccountId == source))
            if (rules.Any(r => r.AccountId == target && r.CreatedByPersonId == rule.CreatedByPersonId && r.LabelStem == rule.LabelStem))
                db.Rules.Remove(rule);
            else
                rule.AccountId = target;
        var categoryRules = await db.CategoryRules.Where(r => r.AccountId == source || r.AccountId == target).ToListAsync(ct);
        foreach (var rule in categoryRules.Where(r => r.AccountId == source))
            if (categoryRules.Any(r => r.AccountId == target && r.CreatedByPersonId == rule.CreatedByPersonId && r.Pattern == rule.Pattern
                    && r.Direction == rule.Direction && r.MinAmount == rule.MinAmount && r.MaxAmount == rule.MaxAmount && r.CategoryId == rule.CategoryId))
                db.CategoryRules.Remove(rule);
            else
                rule.AccountId = target;
        // The job's memory of what it proposed: the target's is kept, the rest goes with the source.
        await db.RecurringGroups.Where(g => g.AccountId == source && !db.RecurringGroups.Any(o => o.AccountId == target && o.LabelStem == g.LabelStem))
            .ExecuteUpdateAsync(u => u.SetProperty(g => g.AccountId, target), ct);
        foreach (var link in await db.Links.Where(l => l.CounterpartAccountId == source).ToListAsync(ct))
            link.CounterpartAccountId = target;
        foreach (var card in await db.Accounts.Where(a => a.CardOfAccountId == source).ToListAsync(ct))
            card.CardOfAccountId = into.Kind == "checking" ? target : null;
        // ponytail: one source per account and connection (#832): a second file key of a target the connection already sees is not remembered.
        var sources = await db.Sources.Where(s => s.AccountId == source || s.AccountId == target).ToListAsync(ct);
        foreach (var moved in sources.Where(s => s.AccountId == source))
        {
            db.Sources.Remove(moved);
            if (moveSources && !sources.Any(s => s.AccountId == target && s.ConnectionId == moved.ConnectionId))
                db.Sources.Add(new AccountSourceRow
                {
                    AccountId = target, ConnectionId = moved.ConnectionId, ProviderUid = moved.ProviderUid, IdentificationHash = moved.IdentificationHash,
                });
        }
        // Its balances and reads go with it: the target keeps the bank's.
        db.Accounts.Remove(from);
        await db.SaveChangesAsync(ct);
        if (from.IbanHash is not null && into.IbanHash is null)
        {
            (into.IbanHash, into.IbanMasked) = (from.IbanHash, into.IbanMasked ?? from.IbanMasked);
            await db.SaveChangesAsync(ct);
        }
        return true;
    }

    public async Task<bool> ClaimFromFileAsync(Guid account, PersonId person, CancellationToken ct)
    {
        var row = await db.Accounts.SingleAsync(a => a.Id == account, ct);
        var creator = row.CreatedByPersonId;
        var held = await db.Sources.Where(s => s.AccountId == account)
            .Join(db.Connections.Where(c => c.PersonId == creator), s => s.ConnectionId, c => c.Id, (_, c) => c.Source)
            .ToListAsync(ct);
        if (creator == person.Value || !held.Contains("file") || held.Any(source => source != "file"))
            return false;
        // The other adult's balance settings are not the new owner's choice.
        (row.CreatedByPersonId, row.AutoApplyBalance, row.Ignored) = (person.Value, false, false);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<BankAccount?> ForEnvelopeAsync(ItemId envelope, CancellationToken ct)
        => await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.EnvelopeItemId == envelope.Value, ct) is { } row ? ToAccount(row) : null;

    public async Task<bool> HasOtherIbanAsync(Guid account, string? iban, CancellationToken ct)
    {
        if (Compact(iban) is not { } compact)
            return false;
        var held = await db.Accounts.Where(a => a.Id == account).Select(a => a.IbanHash).SingleAsync(ct);
        return held is not null && !held.SequenceEqual(SHA256.HashData(Encoding.UTF8.GetBytes(compact)));
    }

    public async Task<IReadOnlyList<BankAccount>> ForConnectionAsync(Guid connection, CancellationToken ct)
        => (await db.Accounts.AsNoTracking()
                .Where(a => db.Sources.Any(s => s.AccountId == a.Id && s.ConnectionId == connection))
                .OrderBy(a => a.Id)
                .ToListAsync(ct))
            .Select(ToAccount).ToList();

    public async Task<IReadOnlyList<BankAccount>> AllAsync(CancellationToken ct)
        => (await db.Accounts.AsNoTracking().OrderBy(a => a.Id).ToListAsync(ct)).Select(ToAccount).ToList();

    public async Task<IReadOnlyList<BankAccountSource>> SourcesAsync(Guid account, CancellationToken ct)
        => (await db.Sources.AsNoTracking().Where(s => s.AccountId == account).ToListAsync(ct))
            .Select(s => new BankAccountSource(s.AccountId, s.ConnectionId, s.ProviderUid, s.IdentificationHash)).ToList();

    public async Task<IReadOnlyList<BankAccountSource>> SourcesAsync(IReadOnlyCollection<Guid> accounts, CancellationToken ct)
        => (await db.Sources.AsNoTracking().Where(s => accounts.Contains(s.AccountId)).ToListAsync(ct))
            .Select(s => new BankAccountSource(s.AccountId, s.ConnectionId, s.ProviderUid, s.IdentificationHash)).ToList();

    public async Task ResolveCurrencyAsync(Guid account, Currency currency, CancellationToken ct)
    {
        // A tracked update: the write audit keeps the currency's change.
        if (await db.Accounts.SingleOrDefaultAsync(a => a.Id == account && a.Currency == Currency.None.Code, ct) is not { } row)
            return;
        row.Currency = currency.Code;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // A person saved the account meanwhile: the next read learns it again.
            db.Entry(row).State = EntityState.Detached;
        }
    }

    public async Task<Result> UpdateAsync(BankAccount account, CancellationToken ct)
    {
        // A second try when the sync wrote its columns between the read and the save (xmin): the person's columns are written again, the sync's kept.
        for (var attempt = 1; ; attempt++)
        {
            var row = await db.Accounts.SingleOrDefaultAsync(a => a.Id == account.Id, ct);
            if (row is null)
                return Result.Failure(new NotFoundFailure("bank account", account.Id.ToString()));

            if (row.EnvelopeItemId != account.Envelope?.Value)
            {
                // Another envelope starts its own history.
                row.BalanceConflictOn = null;
                row.LastValuedOn = null;
            }
            row.EnvelopeItemId = account.Envelope?.Value;
            row.CardOfAccountId = account.CardOf;
            row.AutoApplyBalance = account.AutoApplyBalance;
            row.Ignored = account.Ignored;
            row.AssociatedOn = account.AssociatedOn;
            row.AssociatedByPersonId = account.AssociatedBy?.Value;
            row.HouseholdName = account.HouseholdName;
            (row.CardMinPayments, row.CardCountWithdrawals) = (account.MinPayments, account.CountWithdrawals);
            try
            {
                await db.SaveChangesAsync(ct);
                return Result.Success();
            }
            catch (DbUpdateConcurrencyException) when (attempt == 1)
            {
                db.Entry(row).State = EntityState.Detached;
            }
            catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: EnvelopeIndex })
            {
                db.Entry(row).State = EntityState.Detached;
                return Result.Failure(new ConflictFailure("Another bank account is associated with this envelope.") { Code = BankingCodes.EnvelopeTaken });
            }
        }
    }

    public async Task RecordValuedAsync(Guid account, LocalDate valuedOn, LocalDate? conflictOn, CancellationToken ct)
        => await db.Accounts.Where(a => a.Id == account).ExecuteUpdateAsync(s => s
            .SetProperty(a => a.LastValuedOn, valuedOn)
            .SetProperty(a => a.BalanceConflictOn, conflictOn), ct);

    private static string? Compact(string? iban) => iban is null ? null : string.Concat(iban.Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();

    /// <summary>The IBAN's hash as 5A keeps it, and the hex hash of the IBAN or account id that keys a file source.</summary>
    private static (byte[]? IbanHash, string Identification) FileKeys(string? iban, string accountId)
    {
        var compact = Compact(iban);
        var ibanHash = compact is null ? null : SHA256.HashData(Encoding.UTF8.GetBytes(compact));
        return (ibanHash, Convert.ToHexStringLower(ibanHash ?? SHA256.HashData(Encoding.UTF8.GetBytes(Compact(accountId)!))));
    }

    private static string Wire<T>(T value) where T : struct, Enum => value.ToString().ToLowerInvariant();

    private static BankAccount ToAccount(AccountRow r)
        => new(r.Id, r.IbanMasked, r.HouseholdName ?? r.Name, Enum.Parse<BankAccountKind>(r.Kind, ignoreCase: true),
            // The callback keeps only accounts with an ISO currency: anything else here is a broken row, not a euro.
            Currency.TryCreate(r.Currency, out var currency) ? currency : throw new InvalidOperationException($"Bank account {r.Id} has no valid currency."),
            r.EnvelopeItemId is { } envelope ? new ItemId(envelope) : null, r.CardOfAccountId, r.AutoApplyBalance, r.Ignored, r.BalanceConflictOn,
            r.AssociatedOn, new PersonId(r.CreatedByPersonId), r.LastValuedOn, r.AssociatedByPersonId is { } by ? new PersonId(by) : null,
            r.HouseholdName, r.Name, r.CardDebit is { } debit ? Enum.Parse<CardDebit>(debit, ignoreCase: true) : null, r.Holder, r.Product, r.CardMinPayments, r.CardCountWithdrawals);
}
