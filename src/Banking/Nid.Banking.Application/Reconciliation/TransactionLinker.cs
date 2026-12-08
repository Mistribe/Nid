using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nid.Assets.Contracts;
using Nid.Banking.Application.Sync;
using Nid.Banking.Contracts;
using Nid.Banking.Domain;
using Nid.Core.Contracts;
using Nid.Income.Contracts;
using Nid.Platform.Contracts;
using NodaTime;
using UnambitiousFx.Functional;
using UnambitiousFx.Functional.Failures;

namespace Nid.Banking.Application.Reconciliation;

/// <summary>
/// 5C spec §6.2, D20: a line linked to a charge of an item, by a person (the web, an approved proposal) or by their rule, with the
/// outcome's follow-up: a price change of a subscription, a rent's cash-in, nothing else. Anything that asks a human is only made for a
/// line booked within the last <see cref="AskDays"/> days.
/// </summary>
public sealed class TransactionLinker(
    ExpectedChargeReader charges, ITransactionStore transactions, ILinkStore links, IRuleStore rules, IFlows flows, IItemRegistry items,
    IAccessPolicy policy, BankingAccess access, IProposalSubmitter proposals, IActorAccessor actor, IClock clock, LinkCategoryReader categories,
    IWritableVehicles vehicles)
{
    public const int AskDays = 45;

    /// <summary>How far a person's link that names no charge looks for the one it pays.</summary>
    private const int NearestDays = 15;

    /// <summary>#649: a vehicle's running cost, paid by an expense line; it has no expected charge, so it is offered as a candidate of its own.</summary>
    public const string Assets = "assets";

    /// <summary>The modules whose items a line may pay.</summary>
    public static bool Linkable(string? module) => module is "subscriptions" or "realestate" or "childcare" or "income" or Assets;

    /// <summary>
    /// The line, when the actor may link it to <paramref name="item"/> (<see cref="LineAsync"/>) and it is unlinked
    /// (<see cref="BankingCodes.TransactionLinked"/>).
    /// </summary>
    public async Task<Result<BankTransaction>> CheckAsync(Guid transaction, string module, ItemId item, CancellationToken ct)
    {
        var found = await LineAsync(transaction, module, item, ct);
        return found.TryGetValue(out var line) && line!.LinkState != TransactionLinkState.Unlinked
            ? Result.Failure<BankTransaction>(new ConflictFailure("This line is already linked or ignored.") { Code = BankingCodes.TransactionLinked })
            : found;
    }

    /// <summary>
    /// The line, whatever its state, when the actor may link it to <paramref name="item"/>: they write its account, as unlinking asks (not
    /// found when they cannot read it, forbidden when they only read it), write the item, and the item is of a linkable
    /// <paramref name="module"/> (<see cref="BankingCodes.LinkTarget"/>).
    /// </summary>
    public async Task<Result<BankTransaction>> LineAsync(Guid transaction, string module, ItemId item, CancellationToken ct)
    {
        if (await transactions.FindAsync(transaction, ct) is not { } line)
            return Result.Failure<BankTransaction>(new NotFoundFailure("bank transaction", transaction.ToString()));
        if ((await access.AccountAsync(line.Account, AccessKind.Write, ct)).TryGetFailure(out var denied))
            return Result.Failure<BankTransaction>(denied is UnauthorizedFailure ? denied : new NotFoundFailure("bank transaction", transaction.ToString()));
        if (!Linkable(module))
            return BankingAccess.Fail<BankTransaction>(BankingCodes.LinkTarget, "A line pays a subscription, a loan, a property, a childminder or a vehicle's running cost, or is an income's payment.");
        // Write first: an item the actor cannot read is not found, whatever its module.
        var write = await policy.CheckAsync(access.Person, item, AccessKind.Write, ct);
        if (!write.IsSuccess)
            return BankingAccess.Failed<BankTransaction>(write);
        if ((await items.FindAsync(item, ct))?.Module != module)
            return BankingAccess.Fail<BankTransaction>(BankingCodes.LinkTarget, "This item is not of that module.");
        if (module == Assets && (line.Amount >= 0 || !await vehicles.IsWritableVehicleAsync(access.Person, item, ct)))
            return BankingAccess.Fail<BankTransaction>(BankingCodes.LinkTarget, "An expense line pays a running cost of a vehicle.");
        return Result.Success(line);
    }

    /// <summary>The item the line is linked to, its charge's key, and its name when the actor reads it; null when it is linked to none.</summary>
    public async Task<(ItemId Item, string? Key, string? Name)?> LinkedToAsync(Guid transaction, CancellationToken ct)
    {
        if ((await links.ForTransactionsAsync([transaction], ct)).GetValueOrDefault(transaction) is not { TargetItem: { } item } link)
            return null;
        var readable = (await policy.CheckAsync(access.Person, item, AccessKind.Read, ct)).IsSuccess;
        return (item, link.TargetKey, readable ? (await items.FindAsync(item, ct))?.DisplayName : null);
    }

    /// <summary>
    /// The charge a line of <paramref name="item"/> pays, as <paramref name="person"/> may write it: the one of <paramref name="key"/>, else
    /// the nearest within tolerance (<see cref="Unpaid"/>, one of the line's amount first), else (a debit only) the nearest of the line's
    /// amount within <see cref="NearestDays"/> that other lines do not already pay, when the item has one kind of charge; null when none.
    /// </summary>
    public async Task<ExpectedCharge?> ChargeAsync(BankTransaction line, ItemId item, string? key, PersonId person, CancellationToken ct)
    {
        var own = await OwnAsync(line, item, person, ct);
        if (key is not null)
            return own.FirstOrDefault(c => c.Key == key);
        var linked = await OtherLinksAsync(line, item, ct);
        var near = Unpaid(Near(line, own, linked), linked);
        if ((await AgreeingAsync(line, near, ct) ?? near.FirstOrDefault()) is { } charge)
            return charge;
        var debits = own.Where(c => !c.Credit).ToList();
        if (line.Amount >= 0 || debits.Select(c => ChargeFamily.Of(c.Key)).Distinct().Count() != 1)
            return null;
        return await AgreeingAsync(line, debits.OrderBy(Gap).TakeWhile(c => Gap(c) <= NearestDays).Where(c => !Paid(c, linked)), ct);

        int Gap(ExpectedCharge c) => ChargeMatch.Gap(LineOf(line), DueOf(c, 0, DelayOf(line, c, linked)));
    }

    /// <summary>
    /// #851: the charge a rule links a line to: the nearest of the charge it was made from (<see cref="Unpaid"/>, one of the line's
    /// amount first). A rule made before rules kept it takes the item's plain charge (a loan's instalment), or its only one; between two
    /// others it does not guess. Nor does it take a charge of another amount when other lines already pay it, when the label is a payment
    /// intermediary's (#885, <see cref="TransactionLabel.IsIntermediary"/>) or when the label paid several (#863, #836,
    /// <see cref="ChargeMatch.SeveralAmounts"/>: the tax office), unless the label's lines near that charge pay it in parts
    /// (<see cref="ChargeMatch.PaidInParts"/>). A label of one line a period keeps a price change or a varying bill linked.
    /// </summary>
    private async Task<ExpectedCharge?> RuleChargeAsync(BankTransaction line, BankRule rule, CancellationToken ct)
    {
        var paid = await OtherLinksAsync(line, rule.TargetItem, ct);
        var own = await OwnAsync(line, rule.TargetItem, rule.CreatedBy, ct);
        var near = Near(line, own, paid);
        var family = rule.TargetCharge
            ?? (near.Select(c => ChargeFamily.Of(c.Key)).Distinct().ToList() is [var only] ? only : "");
        near = Unpaid(near.Where(c => ChargeFamily.Of(c.Key) == family).ToList(), paid);
        if (await AgreeingAsync(line, near, ct) is { } agreeing)
            return agreeing;
        // A credit of an income's label far from any of its pays, the source paying around it: a bonus paid on its own.
        if (near.Count == 0 && rule.TargetModule == "income" && line.Amount > 0 && own.Count > 0)
            return await UnrecordedAsync(line, rule.TargetItem, ct);
        if (TransactionLabel.IsIntermediary(line.NormalizedLabel) || near.FirstOrDefault() is not { } charge || Paid(charge, paid))
            return null;
        // The account's lines of the label in the last year, of the line's direction.
        var label = (await transactions.ListAsync([line.Account], line.BookedOn.PlusYears(-1), null, 0, int.MaxValue, ct))
            .Where(l => l.Amount > 0 == line.Amount > 0 && TransactionLabel.RuleMatches(rule.LabelStem, l.NormalizedLabel)).ToList();
        if (!ChargeMatch.SeveralAmounts(label.Select(LineOf), charge.ToleranceDays))
            return charge;
        // A part is a line no one linked elsewhere: unlinked, or linked to this very charge.
        var linked = await links.ForTransactionsAsync([.. label.Where(l => l.LinkState == TransactionLinkState.Linked).Select(l => l.Id)], ct);
        var parts = label.Where(l => l.LinkState == TransactionLinkState.Unlinked
            || linked.GetValueOrDefault(l.Id) is { } link && link.TargetItem == rule.TargetItem && link.TargetKey == charge.Key);
        return ChargeMatch.PaidInParts(parts.Select(LineOf), DueOf(charge, 0, DelayOf(line, charge, paid))) ? charge : null;
    }

    /// <summary>The first whose amount is the line's (<see cref="AgreesAsync"/>); null when none.</summary>
    private async Task<ExpectedCharge?> AgreeingAsync(BankTransaction line, IEnumerable<ExpectedCharge> among, CancellationToken ct)
    {
        foreach (var charge in among)
            if (await AgreesAsync(line, charge, ct) == true)
                return charge;
        return null;
    }

    /// <summary><see cref="ChargeMatch.Agrees"/> at Nid's rate of the line's day.</summary>
    private async Task<bool?> AgreesAsync(BankTransaction line, ExpectedCharge charge, CancellationToken ct)
    {
        var converted = (await charges.ConverterAsync([charge], line.BookedOn, line.BookedOn, ct))(charge, line.BookedOn, line.Currency.Code);
        return ChargeMatch.Agrees(LineOf(line), DueOf(charge, 0), converted);
    }

    private static bool Paid(ExpectedCharge charge, List<(BankLink Link, BankTransaction Line)> linked)
        => ChargeMatch.Paid(DueOf(charge, 0), linked.Where(x => x.Link.TargetKey == charge.Key).Select(x => LineOf(x.Line)));

    /// <summary>The charges other lines do not already pay; all of them when none is left (the rent that follows one paid late).</summary>
    private static List<ExpectedCharge> Unpaid(List<ExpectedCharge> near, List<(BankLink Link, BankTransaction Line)> linked)
        => near.Where(c => !Paid(c, linked)).ToList() is { Count: > 0 } unpaid ? unpaid : near;

    private async Task<List<ExpectedCharge>> OwnAsync(BankTransaction line, ItemId item, PersonId person, CancellationToken ct)
        => (await charges.LinkableAsync(person, line.BookedOn.PlusDays(-AskDays), line.BookedOn.PlusDays(AskDays), ct))
            .Where(c => c.Item == item).ToList();

    /// <summary>The item's links but the line's own, with their lines.</summary>
    private async Task<List<(BankLink Link, BankTransaction Line)>> OtherLinksAsync(BankTransaction line, ItemId item, CancellationToken ct)
        => (await links.ForItemsAsync([item], ct)).Where(x => x.Line.Id != line.Id).ToList();

    /// <summary>The charge's usual delay on the line's account.</summary>
    private static int DelayOf(BankTransaction line, ExpectedCharge charge, List<(BankLink Link, BankTransaction Line)> linked)
        => ChargeDelay.Usual(ChargeFamily.Of(charge.Key), linked.Where(x => x.Line.Account == line.Account).Select(x => (x.Link.TargetKey, x.Line.BookedOn)));

    private static List<ExpectedCharge> Near(BankTransaction line, List<ExpectedCharge> own, List<(BankLink Link, BankTransaction Line)> linked)
        => ChargeMatch.Near(LineOf(line), [.. own.Select((c, i) => DueOf(c, i, DelayOf(line, c, linked)))]).Select(i => own[i]).ToList();

    /// <summary>
    /// A person's link (the web, an approved proposal): the link, their rule for the line's stem (unless it is empty), the follow-up, then
    /// that rule on the account's other unlinked lines of the stem. Checked by <see cref="CheckAsync"/> first.
    /// </summary>
    public async Task<Result<BankLink>> LinkAsync(
        BankTransaction line, string module, ItemId item, string? key, PersonId by, LocalDate today, CancellationToken ct, string? category = null)
    {
        var charge = await ChargeAsync(line, item, key, by, ct);
        if (charge is null && key is null && module == "income" && line.Amount > 0)
            charge = await UnrecordedAsync(line, item, ct);
        // #649: the person picked the vehicle and the category: the cost is recorded now, so a line is never linked without its cost.
        string? recorded = null;
        if (module == Assets)
        {
            // #650: a line the bank files as fuel is, on a vehicle, its fuel or charging, whoever links it (web, MCP, proposal).
            var fallback = line.Category == CategorySeed.Find("transport.fuel")?.Id ? AssetCostCategories.Fuel : AssetCostCategories.Other;
            var cost = await RecordCostAsync(line, item, category ?? fallback, ct);
            if (!cost.TryGetValue(out var flow))
                return Result.Failure<BankLink>(cost.TryGetFailure(out var refused) ? refused! : throw new InvalidOperationException());
            recorded = $"flow:{flow:N}";
        }
        var link = await LinkToAsync(line, module, item, charge, $"person:{by.Value:D}", today, ct, recorded);
        var stem = TransactionLabel.Stem(line.NormalizedLabel);
        // A vehicle has no expected charge for a rule to match: its next line is linked by hand again.
        if (stem.Length == 0 || module == Assets)
            return Result.Success(link);

        var lines = await transactions.ListAsync([line.Account], null, null, 0, int.MaxValue, ct);
        var ruleStem = TransactionLabel.RuleStem(line.NormalizedLabel, lines.Where(l => l.BookedOn != line.BookedOn).Select(l => l.NormalizedLabel));
        var rule = await rules.UpsertAsync(line.Account, ruleStem, module, item, by, ct, charge is null ? null : ChargeFamily.Of(charge.Key));
        foreach (var other in lines)
            if (other.Id != line.Id && other.LinkState == TransactionLinkState.Unlinked && TransactionLabel.RuleMatches(ruleStem, other.NormalizedLabel))
                await ApplyRuleAsync(other, rule, today, ct);
        return Result.Success(link);
    }

    /// <summary>
    /// A rule's link (<c>rule:{id}</c>), made and followed up as its creator; false when no charge it may take is within tolerance, or a
    /// person unlinked the line (#837).
    /// </summary>
    public async Task<bool> ApplyRuleAsync(BankTransaction line, BankRule rule, LocalDate today, CancellationToken ct)
    {
        if (line.RuleDeclined)
            return false;
        var saved = actor.Current;
        actor.Current = Actor.BankSync(rule.CreatedBy);
        try
        {
            if (await RuleChargeAsync(line, rule, ct) is not { } charge)
                return false;
            await LinkToAsync(line, rule.TargetModule, rule.TargetItem, charge, $"rule:{rule.Id:D}", today, ct);
            await rules.TouchAsync(rule.Id, clock.GetCurrentInstant(), ct);
            return true;
        }
        finally
        {
            actor.Current = saved;
        }
    }

    /// <summary>Global Constraints « Link outcomes and their follow-ups », as the current actor.</summary>
    private async Task<BankLink> LinkToAsync(
        BankTransaction line, string module, ItemId item, ExpectedCharge? charge, string decidedBy, LocalDate today, CancellationToken ct, string? recordedKey = null)
    {
        var ask = line.BookedOn >= today.PlusDays(-AskDays);
        var key = charge?.Key ?? recordedKey;
        var paid = Math.Abs(line.Amount);
        JsonElement? followUp = null;
        string? followUpKind = null;
        LinkOutcome outcome;
        if (charge is null)
        {
            outcome = line.Amount > 0 && (await items.FindAsync(item, ct))?.Kind == "property" ? LinkOutcome.Income : LinkOutcome.AsExpected;
        }
        else if (charge.Kind.Name == ChargeKinds.Rent)
        {
            // D20: a rent already recorded (by hand, by the routine) is only linked; else its cash-in is proposed.
            outcome = LinkOutcome.Income;
            if (await RecordedRentAsync(line, item, ct) is { } flow)
                key = $"flow:{flow:N}";
            else if (ask)
                (followUpKind, followUp) = ("realestate.add_property_flow", Element(new JsonObject
                {
                    ["id"] = item.Value.ToString(),
                    ["body"] = new JsonObject
                    {
                        ["occurredOn"] = Day(line.BookedOn), ["kind"] = "income", ["amount"] = Amount(paid), ["category"] = "rent",
                        ["note"] = BankSyncCollector.SourceLabel, ["externalRef"] = $"bank:{line.Id:D}",
                    },
                }));
        }
        else if (charge.Kind.Name == ChargeKinds.Income)
        {
            // A pay slip varies: the source's amount is a reference, not a price to correct. A line above it beyond the spread carries a
            // bonus (all of it for an unrecorded one): unless it is recorded already, it is proposed as a one-off on the pay's day, which
            // then adds up to the line.
            outcome = LinkOutcome.Income;
            var bonus = paid - charge.Amount.Amount;
            if (ask && charge.Amount.Currency == line.Currency && bonus > Math.Round(charge.Amount.Amount * IncomeSpread, 2)
                && !await RecordedOneOffAsync(line, item, charge.DueOn, bonus, ct))
                (followUpKind, followUp) = ("income.add_one_off_income", Element(new JsonObject
                {
                    ["id"] = item.Value.ToString(),
                    ["body"] = new JsonObject
                    {
                        ["occurredOn"] = Day(charge.DueOn),
                        ["amount"] = new JsonObject { ["amount"] = Amount(bonus), ["currency"] = line.Currency.Code },
                        ["note"] = BankSyncCollector.SourceLabel, ["externalRef"] = $"bank:{line.Id:D}",
                    },
                }));
        }
        else
        {
            // No rate: the person's link stands, without a follow-up a guess would make.
            var agrees = await AgreesAsync(line, charge, ct);
            outcome = agrees == true ? LinkOutcome.AsExpected : LinkOutcome.PriceDiffers;
            if (agrees == false && ask && charge.Kind.Name == ChargeKinds.Subscription && charge.Amount.Currency == line.Currency)
                (followUpKind, followUp) = ("subscriptions.change_price", Element(new JsonObject
                {
                    ["chargedOn"] = Day(charge.DueOn),
                    ["amount"] = new JsonObject { ["amount"] = Amount(paid), ["currency"] = line.Currency.Code },
                }));
        }

        // An unrecorded bonus expects nothing.
        var link = new BankLink(line.Id, module, item, key, null, outcome, charge?.Amount is { Amount: > 0 } expected ? expected : null, decidedBy, clock.GetCurrentInstant());
        await links.SetAsync(link, TransactionLinkState.Linked, ct, await categories.KeyAsync(link, charge?.Kind.Name, line.Amount > 0, ct));
        // A refused follow-up (a price change the subscription's phases refuse) leaves the link as it is. §0 n°1: a follow-up carries the
        // line's amount to every reader of the item, so only when they all read its account; else the account-filtered findings speak.
        if (followUp is { } payload && await access.ItemReadersReadAsync(line.Account, item, ct))
            await proposals.SubmitAsync(followUpKind!, item, payload, BankSyncCollector.SourceLabel, ct);
        return link;
    }

    /// <summary>D20: the property's rent or charges income of the line's amount within 10 days that no other line is linked to.</summary>
    private async Task<Guid?> RecordedRentAsync(BankTransaction line, ItemId property, CancellationToken ct)
    {
        var range = DateRange.Create(line.BookedOn.PlusDays(-10), line.BookedOn.PlusDays(11));
        if (!range.TryGetValue(out var days) || !(await flows.ListAsync(property, days, new HashSet<FlowKind> { FlowKind.Income }, ct)).TryGetValue(out var found))
            return null;
        foreach (var flow in found!)
            // Another line's cash-in keeps its `rent:` link key, so FlowTakenAsync misses it: its `bank:` reference tells it.
            if (flow.Category is "rent" or "recoverable_charges" && flow.Amount.Currency == line.Currency
                && (flow.ExternalRef?.StartsWith("bank:", StringComparison.Ordinal) != true || flow.ExternalRef == $"bank:{line.Id:D}")
                && Math.Round(flow.Amount.Amount, 2) == Math.Round(line.Amount, 2) && !await links.FlowTakenAsync(flow.Id, ct))
                return flow.Id;
        return null;
    }

    /// <summary>
    /// A bonus no one recorded, paid on its own: an income's charge of the line's day that expects nothing (<c>payment:{day}</c>, the key
    /// the one-off it is recorded as gets), so all of the line is the bonus.
    /// </summary>
    private async Task<ExpectedCharge?> UnrecordedAsync(BankTransaction line, ItemId item, CancellationToken ct)
        => Money.Create(0m, line.Currency).TryGetValue(out var nothing)
            ? new ExpectedCharge("income", item, (await items.FindAsync(item, ct))?.DisplayName ?? "", new ChargeKind(ChargeKinds.Income, CalendarModules.Income),
                $"payment:{Day(line.BookedOn)}", line.BookedOn, nothing, true, 10, [])
            : null;

    /// <summary>
    /// As <see cref="RecordedRentAsync"/>: whether the source has a one-off of <paramref name="amount"/> within 10 days of
    /// <paramref name="on"/>, typed by hand or recorded from this line, so the line's bonus is not proposed again.
    /// </summary>
    private async Task<bool> RecordedOneOffAsync(BankTransaction line, ItemId source, LocalDate on, decimal amount, CancellationToken ct)
    {
        var range = DateRange.Create(on.PlusDays(-10), on.PlusDays(11));
        return range.TryGetValue(out var days) && (await flows.ListAsync(source, days, new HashSet<FlowKind> { FlowKind.Income }, ct)).TryGetValue(out var found)
            && found!.Any(f => f.Category == IncomeWire.OneOffCategory && f.Amount.Currency == line.Currency
                && (f.ExternalRef?.StartsWith("bank:", StringComparison.Ordinal) != true || f.ExternalRef == $"bank:{line.Id:D}")
                && Math.Round(f.Amount.Amount, 2) == Math.Round(amount, 2));
    }

    /// <summary>
    /// #649: the cost the line pays on the vehicle, as the current actor: one already recorded (typed by hand, or from this line before) is reused,
    /// else it is recorded with <c>bank:{lineId}</c>, which the Core keeps unique per item. A refusal (a currency the vehicle does not hold) stops the link.
    /// </summary>
    private async Task<Result<Guid>> RecordCostAsync(BankTransaction line, ItemId vehicle, string category, CancellationToken ct)
    {
        if (await RecordedCostAsync(line, vehicle, ct) is { } known)
            return Result.Success(known);
        if (!Money.Create(Math.Abs(line.Amount), line.Currency).TryGetValue(out var amount))
            return BankingAccess.Fail<Guid>(BankingCodes.LinkTarget, "A line's amount has two decimals.");
        var recorded = await flows.RecordAsync(new NewFlow(vehicle, line.BookedOn, FlowKind.Expense, amount, category, $"bank:{line.Id:D}", BankSyncCollector.SourceLabel), ct);
        return recorded.TryGetValue(out var flow) ? Result.Success(flow!.Id) : Result.Failure<Guid>(recorded.TryGetFailure(out var failure) ? failure! : throw new InvalidOperationException());
    }

    /// <summary>#649, as <see cref="RecordedRentAsync"/>: the vehicle's expense of the line's amount within 10 days that no other line is linked to.</summary>
    private async Task<Guid?> RecordedCostAsync(BankTransaction line, ItemId vehicle, CancellationToken ct)
    {
        var range = DateRange.Create(line.BookedOn.PlusDays(-10), line.BookedOn.PlusDays(11));
        if (!range.TryGetValue(out var days) || !(await flows.ListAsync(vehicle, days, new HashSet<FlowKind> { FlowKind.Expense }, ct)).TryGetValue(out var found))
            return null;
        foreach (var flow in found!)
            if (flow.Amount.Currency == line.Currency
                && (flow.ExternalRef?.StartsWith("bank:", StringComparison.Ordinal) != true || flow.ExternalRef == $"bank:{line.Id:D}")
                && Math.Round(flow.Amount.Amount, 2) == Math.Round(Math.Abs(line.Amount), 2) && !await links.FlowTakenAsync(flow.Id, ct))
                return flow.Id;
        return null;
    }

    internal static Line LineOf(BankTransaction line)
        => new(line.Id, line.Account, line.BookedOn, line.Amount, line.Currency.Code, TransactionLabel.Stem(line.NormalizedLabel));

    internal static Due DueOf(ExpectedCharge charge, int index) => DueOf(charge, index, 0);

    /// <summary>Whether the line's label carries one of an income charge's hints (the source's name, its payer).</summary>
    internal static bool NamesIncome(BankTransaction line, ExpectedCharge charge)
        => charge.Kind.Name == ChargeKinds.Income && TransactionLabel.Stem(line.NormalizedLabel) is var stem
            && charge.LabelHints.Any(h => TransactionLabel.Normalize(h) is { Length: > 0 } hint && stem.Contains(hint, StringComparison.Ordinal));

    /// <summary>The share an income's payment may differ by and still agree: a pay slip varies a little from one month to the next.</summary>
    public const decimal IncomeSpread = 0.10m;

    private static Due DueOf(ExpectedCharge charge, int index, int delay)
        => new(index, charge.DueOn, charge.Amount.Amount, charge.Credit, charge.Amount.Currency.Code, charge.ToleranceDays, delay,
            charge.Kind.Name == ChargeKinds.Income ? IncomeSpread : 0m);

    internal static string Amount(decimal amount) => amount.ToString("0.00##", CultureInfo.InvariantCulture);

    internal static string Day(LocalDate on) => on.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    internal static JsonElement Element(JsonObject json)
    {
        using var document = JsonDocument.Parse(json.ToJsonString());
        return document.RootElement.Clone();
    }
}
