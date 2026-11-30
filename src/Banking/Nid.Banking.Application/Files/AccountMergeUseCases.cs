using System.Globalization;
using System.Text.Json.Serialization;
using Nid.Banking.Application.Operations;
using Nid.Banking.Application.Reconciliation;
using Nid.Banking.Contracts;
using Nid.Core.Contracts;
using Nid.Documents.Contracts;
using Nid.Platform.Contracts;
using UnambitiousFx.Functional;
using UnambitiousFx.Functional.Failures;
using UnambitiousFx.Synapse.Abstractions;

namespace Nid.Banking.Application.Files;

/// <summary>
/// #873: an account fed by statement files alone (a « Relevé » made before #832) merged into the account the files belong to. Without
/// <paramref name="Into"/>, the accounts it may go into; with it, previewed (<paramref name="Confirm"/> false: nothing written) or merged.
/// <paramref name="KeepProbablyKnown"/> moves the lines D23 holds back for the target's own bank lines instead of dropping them.
/// </summary>
public sealed record MergeBankAccountCommand(Guid Id, Guid? Into, bool Confirm, bool KeepProbablyKnown)
    : ICommand<BankAccountMergeView>, IBrowserOnly, IRecordsSecurityEvent, IBankAccountScoped
{
    Guid IBankAccountScoped.BankAccountId => Id;

    public AccessKind Access => AccessKind.Write;

    /// <summary>A written merge, under the target's envelope when it has one; counts only, never a label, an amount or an IBAN.</summary>
    public SecurityEvent? EventFor(object response)
        => response is BankAccountMergeView { Written: true, Into: { } into } view
            ? new SecurityEvent(SecurityEventNames.BankAccountMerged, new PersonId(view.MergerId), view.EnvelopeId is { } envelope ? [new ItemId(envelope)] : [],
                new Dictionary<string, string>
                {
                    ["account"] = Id.ToString(), ["into"] = into.ToString(), ["moved"] = Count(view.MovedCount), ["known"] = Count(view.KnownCount),
                    ["probably_known"] = Count(view.ProbablyKnownCount), ["kept"] = KeepProbablyKnown ? "true" : "false",
                })
            : null;

    private static string Count(int count) => count.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// What a merge finds: <paramref name="MovedCount"/> lines moved (or that would be), <paramref name="KnownCount"/> the target holds already,
/// <paramref name="ProbablyKnownCount"/> D23 holds back for the target's bank lines, moved and counted moved only when kept. Without a target,
/// <paramref name="Accounts"/> are those the actor may pick, and every count is zero.
/// </summary>
public sealed record BankAccountMergeView(
    IReadOnlyList<StatementImportAccount> Accounts, Guid? Into, int MovedCount, int KnownCount, int ProbablyKnownCount, bool Written,
    [property: JsonIgnore] Guid MergerId = default, [property: JsonIgnore] Guid? EnvelopeId = null);

/// <summary>
/// A preview runs the merge as a confirmation would, in one unit of work it never commits, like a statement import. A line the target holds
/// already (same ref or fingerprint) or holds back by D23 is dropped; what the household put on it goes to its twin when the twin has none,
/// its receipts always. Only the source's owner merges it, into an account they write; its file source follows only to an account they own,
/// since a file source makes its connection's person an owner (#832).
/// </summary>
[RequestHandler<MergeBankAccountCommand, BankAccountMergeView>]
public sealed class MergeBankAccountHandler(
    IContextAccessor context, BankingAccess access, IConnectionStore connections, IAccountStore accounts, ITransactionStore transactions, IDocumentLinks documents,
    ReceiptAnchors receipts, IHouseholdCalendar calendar, IUnitOfWork unitOfWork, BankReconciliation reconciliation)
    : IRequestHandler<MergeBankAccountCommand, BankAccountMergeView>
{
    public async ValueTask<Result<BankAccountMergeView>> HandleAsync(MergeBankAccountCommand command, CancellationToken ct = default)
    {
        var merged = await MergeAsync(command, ct);
        // Once the merge's unit of work is over: the target's rules and links see the merged history.
        if (merged.TryGetValue(out var view) && view.Written && view.Into is { } into)
            await reconciliation.RunAsync([into], await calendar.TodayAsync(ct), ct);
        return merged;
    }

    private async Task<Result<BankAccountMergeView>> MergeAsync(MergeBankAccountCommand command, CancellationToken ct)
    {
        var source = CheckedResources.Of<BankAccount>(context, command)!;
        if (source.Envelope is not null)
            return BankingAccess.Fail<BankAccountMergeView>(BankingCodes.MergeEnvelope, "Detach this bank account from its envelope first.");
        if (!await access.OwnsAsync(source, ct))
            return Result.Failure<BankAccountMergeView>(new UnauthorizedFailure("Only whose bank account this is merges it into another.", null));
        if (!(await accounts.StatementOnlyAsync([source.Id], ct)).Contains(source.Id))
            return BankingAccess.Fail<BankAccountMergeView>(BankingCodes.MergeSource, "Only an account fed by statement files alone is merged into another.");
        if (command.Into is not { } into)
            return Result.Success(new BankAccountMergeView(
                [.. (await ImportStatementHandler.PickableAsync(access, accounts, source.Currency, source.Kind == BankAccountKind.Card, ct)).Where(a => a.Id != source.Id)],
                null, 0, 0, 0, false));
        if (into == source.Id)
            return Mismatch();
        var found = await access.AccountAsync(into, AccessKind.Write, ct);
        if (!found.TryGetValue(out var target))
            return BankingAccess.Failed<BankAccountMergeView, BankAccount>(found);
        if ((target!.Kind == BankAccountKind.Card) != (source.Kind == BankAccountKind.Card))
            return Mismatch();
        if (target.Currency != source.Currency)
            return BankingAccess.Fail<BankAccountMergeView>(BankingCodes.CurrencyMismatch, "The two bank accounts are in different currencies.");

        await using var transaction = await unitOfWork.BeginAsync(ct);
        // The import's lock, for its creator, whose file connection feeds it: an import of theirs into the source waits for the merge, then finds
        // the target by the moved file key. ponytail: another adult's file source on the same account (rare) is not locked.
        await connections.FileConnectionAsync(source.CreatedBy, ct);
        // In the order an import wrote them: D23 holds back the same day's first.
        var lines = (await transactions.FindManyAsync(await transactions.IdsOfAsync([source.Id], ct), ct)).OrderBy(l => l.BookedOn).ThenBy(l => l.Id).ToList();
        var near = await transactions.NearAsync(target.Id, [.. lines.Select(l => (l.BookedOn, l.Amount))], ct);
        var dropped = new Dictionary<Guid, Guid>();
        foreach (var line in lines)
            if (near.FirstOrDefault(t => t.ProviderRef == line.ProviderRef || t.Fingerprint == line.Fingerprint) is { } twin)
                dropped[line.Id] = twin.Id;
        var known = dropped.Count;
        var open = lines.Where(l => !dropped.ContainsKey(l.Id)).ToList();
        var twins = await ProbablyKnown.TwinsAsync(transactions, target.Id,
            [.. open.Select(l => new NewBankTransaction(l.ProviderRef, l.BookedOn, l.ValueOn, l.Amount, l.Currency, l.Label, l.Counterparty, l.Remittance, l.FetchedVia, l.BankCode))],
            "api", ct);
        for (var i = 0; i < open.Count; i++)
            if (twins[i] is { } twin && !command.KeepProbablyKnown)
                dropped[open[i].Id] = twin;

        // Receipts are additive: a dropped line's go to its twin, beside the twin's own, rather than hang on a deleted line.
        foreach (var line in await documents.TargetIdsWithLinksAsync(BankingDocumentTargets.Kind, [.. dropped.Keys], ct))
            await documents.MoveTargetAsync(new DocumentTarget(BankingDocumentTargets.Kind, line), new DocumentTarget(BankingDocumentTargets.Kind, dropped[line]), ct);
        if (!await accounts.MergeAsync(source.Id, target.Id, dropped, await access.OwnsAsync(target, ct), ct))
            return Mismatch();
        await receipts.FollowAsync(target.Id, ct);

        var view = new BankAccountMergeView([], target.Id, lines.Count - dropped.Count, known, twins.Count(t => t is not null), command.Confirm,
            access.Person.Value, target.Envelope?.Value);
        if (!command.Confirm)
            return Result.Success(view); // rolled back
        await transaction.CommitAsync(ct);
        return Result.Success(view);
    }

    private static Result<BankAccountMergeView> Mismatch()
        => BankingAccess.Fail<BankAccountMergeView>(BankingCodes.MergeTarget, "A bank account is merged into another account of its kind and IBAN.");
}
