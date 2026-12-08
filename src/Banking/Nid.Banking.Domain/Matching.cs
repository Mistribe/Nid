using NodaTime;
using NodaTime.Text;

namespace Nid.Banking.Domain;

/// <summary>A bank line as the matching rules read it: <see cref="Amount"/> signed (debit negative), <see cref="Stem"/> the label stem.</summary>
public sealed record Line(Guid Id, Guid Account, LocalDate BookedOn, decimal Amount, string Currency, string Stem);

/// <summary>
/// An expected charge: <see cref="Amount"/> positive, <see cref="Credit"/> gives the direction, <see cref="Delay"/> the days the bank
/// usually takes it after its date (<see cref="ChargeDelay"/>). <see cref="Spread"/>: the share of <see cref="Amount"/> a line may differ by
/// and still agree (an income's pay, which varies); 0 for an exact amount. <see cref="Above"/>: any amount above it agrees too (an
/// income's pay whose line names its source, a bonus paid with it).
/// </summary>
public sealed record Due(int Index, LocalDate DueOn, decimal Amount, bool Credit, string Currency, int ToleranceDays, int Delay = 0, decimal Spread = 0m, bool Above = false);

/// <summary>Spec §6.3: which expected charges a line may be.</summary>
public static class ChargeMatch
{
    public const decimal ForeignTolerance = 0.03m;

    /// <summary>The days between the line and the day the bank usually takes the charge.</summary>
    public static int Gap(Line line, Due charge) => Math.Abs(Period.DaysBetween(charge.DueOn.PlusDays(charge.Delay), line.BookedOn));

    /// <summary>Indexes of the charges of the line's direction within tolerance of their date or of their usual day, nearest usual day first.</summary>
    public static IReadOnlyList<int> Near(Line line, IReadOnlyList<Due> charges)
        => charges
            .Where(c => c.Credit == line.Amount > 0 && Math.Min(Gap(line, c), Gap(line, c with { Delay = 0 })) <= c.ToleranceDays)
            .OrderBy(c => Gap(line, c)).ThenBy(c => c.Index)
            .Select(c => c.Index)
            .ToList();

    /// <summary>true: as expected; false: differs; null: foreign charge without a converted amount.</summary>
    public static bool? Agrees(Line line, Due charge, decimal? convertedToLineCurrency)
    {
        var amount = Math.Abs(line.Amount);
        if (string.Equals(line.Currency, charge.Currency, StringComparison.Ordinal))
        {
            var gap = Math.Round(amount, 2) - Math.Round(charge.Amount, 2);
            return Math.Abs(gap) <= Math.Round(charge.Amount * charge.Spread, 2) || charge.Above && gap >= 0;
        }
        return convertedToLineCurrency is { } converted
            ? Math.Abs(amount - converted) <= converted * Math.Max(ForeignTolerance, charge.Spread) || charge.Above && amount >= converted
            : null;
    }

    /// <summary>
    /// #863: whether lines of one label paid two different amounts at most <paramref name="days"/> days apart, too close to be two charges: a
    /// payment intermediary's label, which says nothing of what it paid. A price change never does: its lines are a period apart.
    /// </summary>
    public static bool SeveralAmounts(IEnumerable<Line> lines, int days)
    {
        var sorted = lines.OrderBy(l => l.BookedOn).ToList();
        return sorted.Zip(sorted.Skip(1)).Any(p => Math.Round(p.First.Amount, 2) != Math.Round(p.Second.Amount, 2)
            && Period.DaysBetween(p.First.BookedOn, p.Second.BookedOn) <= days);
    }

    /// <summary>
    /// #836: whether the lines near <paramref name="charge"/> (its direction, within its tolerance) add up to it: a cost or an instalment
    /// debited in two lines. Only lines of the charge's currency count.
    /// </summary>
    public static bool PaidInParts(IEnumerable<Line> lines, Due charge)
    {
        var near = lines.Where(l => Near(l, [charge]).Count > 0).ToList();
        return near.All(l => string.Equals(l.Currency, charge.Currency, StringComparison.Ordinal))
            && Math.Round(Math.Abs(near.Sum(l => l.Amount)), 2) == Math.Round(charge.Amount, 2);
    }

    /// <summary>
    /// Whether <paramref name="linked"/>, the lines linked to the charge, already pay it in full. In another currency one line does.
    /// </summary>
    public static bool Paid(Due charge, IEnumerable<Line> linked)
    {
        var own = linked.Where(l => l.Amount > 0 == charge.Credit).ToList();
        return own.Count > 0 && (own.Any(l => !string.Equals(l.Currency, charge.Currency, StringComparison.Ordinal))
            || Math.Round(Math.Abs(own.Sum(l => l.Amount)), 2) >= Math.Round(charge.Amount * (1 - charge.Spread), 2));
    }

    /// <summary>The single near charge that agrees, or null (none, or two or more).</summary>
    public static int? SingleCandidate(Line line, IReadOnlyList<Due> charges, Func<Due, decimal?> converted)
    {
        var byIndex = charges.ToDictionary(c => c.Index);
        var agreeing = Near(line, charges).Where(i => ChargeMatch.Agrees(line, byIndex[i], converted(byIndex[i])) == true).Take(2).ToList();
        return agreeing.Count == 1 ? agreeing[0] : null;
    }
}

/// <summary>
/// #851: which of an item's charges a key names, without its date: « cost:{id} », « insurance », « rent »; "" for the item's plain
/// charge (a loan's instalment, a subscription's price), which a pack already paid (« purchase:{id} ») counts as.
/// </summary>
public static class ChargeFamily
{
    public static string Of(string key)
        => key.StartsWith("purchase:", StringComparison.Ordinal) ? "" : key.LastIndexOf(':') is >= 0 and var end ? key[..end] : "";

    /// <summary>The planned cost a property's charge key names; null for any other charge.</summary>
    public static Guid? CostOf(string? key)
        => key is not null && Of(key) is var family && family.StartsWith("cost:", StringComparison.Ordinal) && Guid.TryParse(family["cost:".Length..], out var cost)
            ? cost
            : null;
}

/// <summary>The days the bank usually takes a charge after its date, learnt from the lines already linked to it.</summary>
public static class ChargeDelay
{
    public const int Links = 6;

    /// <summary>
    /// The median of the last <see cref="Links"/> lines linked to a charge of <paramref name="family"/>, 0 when none. A key without a day
    /// (a rent's month, a pack) tells nothing.
    /// </summary>
    public static int Usual(string family, IEnumerable<(string? Key, LocalDate BookedOn)> links)
    {
        var delays = links
            .Where(l => l.Key is not null && ChargeFamily.Of(l.Key) == family)
            .Select(l => (Due: LocalDatePattern.Iso.Parse(l.Key![(l.Key!.LastIndexOf(':') + 1)..]), l.BookedOn))
            .Where(l => l.Due.Success)
            .OrderByDescending(l => l.BookedOn)
            .Take(Links)
            .Select(l => Period.DaysBetween(l.Due.Value, l.BookedOn))
            .Order()
            .ToList();
        return delays.Count == 0 ? 0 : delays[(delays.Count - 1) / 2];
    }
}

/// <summary>Spec §6.3 step 1: a debit and a credit on two accounts are one transfer.</summary>
public static class InternalTransfers
{
    public const int Days = 3;

    private static int Gap(Line a, Line b) => Math.Abs(Period.Between(a.BookedOn, b.BookedOn, PeriodUnits.Days).Days);

    /// <summary>The pairs, nearest first; two accounts pair only when <paramref name="pairable"/> says so (all, when null).</summary>
    public static IReadOnlyList<(Guid Debit, Guid Credit)> Pair(IReadOnlyList<Line> lines, Func<Guid, Guid, bool>? pairable = null)
    {
        var debits = lines.Where(l => l.Amount < 0).OrderBy(l => l.BookedOn).ThenBy(l => l.Id).ToList();
        var credits = lines.Where(l => l.Amount > 0).OrderBy(l => l.BookedOn).ThenBy(l => l.Id).ToList();
        var candidates = (
            from d in debits
            from c in credits
            where d.Account != c.Account
                && string.Equals(d.Currency, c.Currency, StringComparison.Ordinal)
                && Math.Round(-d.Amount, 2) == Math.Round(c.Amount, 2)
                && Gap(d, c) <= Days
                && (pairable?.Invoke(d.Account, c.Account) ?? true)
            select (Debit: d, Credit: c, Days: Gap(d, c)))
            .OrderBy(p => p.Days) // stable: ties keep the debit, then credit, booking order
            .ToList();

        var used = new HashSet<Guid>();
        var pairs = new List<(Guid, Guid)>();
        foreach (var (debit, credit, _) in candidates)
            if (!used.Contains(debit.Id) && !used.Contains(credit.Id))
            {
                used.Add(debit.Id);
                used.Add(credit.Id);
                pairs.Add((debit.Id, credit.Id));
            }
        return pairs;
    }
}

/// <summary>Spec §6.3 step 2: a checking-account debit that pays a card's lines since its previous settlement.</summary>
public static class CardSettlement
{
    public const int FirstWindowDays = 45;

    public static bool Settles(Line debit, IReadOnlyList<Line> cardLines, LocalDate since)
    {
        var inWindow = cardLines.Where(l => l.BookedOn >= since && l.BookedOn < debit.BookedOn).ToList();
        return inWindow.Count > 0 && Math.Round(inWindow.Sum(l => l.Amount), 2) == Math.Round(debit.Amount, 2);
    }
}

/// <summary>
/// #416: an immediate-debit card's line and its echo, the same debit on the checking account the card is attached to within
/// <see cref="InternalTransfers.Days"/> days (#831: or the same credit, a refund; never a debit for a credit). One echo per card line and one
/// card line per echo, nearest first. #830: identical lines
/// (same amount and currency, the echoes booked one day and the card lines one day) are interchangeable, so as many echoes as card lines
/// pair one to one; any other tie (two candidates equally near, unequal counts) links to none of them.
/// </summary>
public static class CardEchoes
{
    /// <summary>The start of an echo link's target key, which names the card line it echoes.</summary>
    public const string KeyPrefix = "line:";

    /// <summary>The target key of the link from an echo to <paramref name="cardLine"/>.</summary>
    public static string Key(Guid cardLine) => $"{KeyPrefix}{cardLine:N}";

    public static IReadOnlyList<(Guid Echo, Guid CardLine)> Pair(IReadOnlyList<Line> checking, IReadOnlyList<Line> card)
    {
        var candidates = (
            from d in checking
            from c in card
            where d.Amount != 0 && Math.Sign(d.Amount) == Math.Sign(c.Amount)
                && string.Equals(d.Currency, c.Currency, StringComparison.Ordinal)
                && Math.Round(d.Amount, 2) == Math.Round(c.Amount, 2)
                && Math.Abs(Period.DaysBetween(c.BookedOn, d.BookedOn)) <= InternalTransfers.Days
            select (Echo: d, CardLine: c, Days: Math.Abs(Period.DaysBetween(c.BookedOn, d.BookedOn))))
            .ToList();

        var used = new HashSet<Guid>();
        var pairs = new List<(Guid, Guid)>();
        foreach (var level in candidates.GroupBy(p => p.Days).OrderBy(g => g.Key))
        {
            var open = level.Where(p => !used.Contains(p.Echo.Id) && !used.Contains(p.CardLine.Id)).ToList();
            // Each group is every echo of a day against every card line of a day, all of one amount: its lines are interchangeable.
            var groups = open.GroupBy(p => (EchoOn: p.Echo.BookedOn, CardOn: p.CardLine.BookedOn, Amount: Math.Round(p.Echo.Amount, 2), p.Echo.Currency))
                .Select(g => (Echoes: g.Select(p => p.Echo.Id).Distinct().Order().ToList(), CardLines: g.Select(p => p.CardLine.Id).Distinct().Order().ToList()))
                .ToList();
            var inTwo = groups.SelectMany(g => g.Echoes.Concat(g.CardLines)).CountBy(id => id).Where(c => c.Value > 1).Select(c => c.Key).ToHashSet();
            foreach (var (echoes, cardLines) in groups)
                if (echoes.Count == cardLines.Count && !echoes.Concat(cardLines).Any(inTwo.Contains))
                    pairs.AddRange(echoes.Zip(cardLines));
            // A tied line is out for good: a farther candidate is no surer than the two near ones.
            used.UnionWith(open.SelectMany(p => new[] { p.Echo.Id, p.CardLine.Id }));
        }
        return pairs;
    }
}

/// <summary>
/// #353: the checking account a card most likely belongs to, as a suggestion. The bank never says (Enable Banking has no such field):
/// the only checking account of the card's own connection, else the one whose lines echo the card's — the same debit within
/// <see cref="InternalTransfers.Days"/> days (immediate debit) or a debit paying the card's lines of the month or two before (deferred).
/// </summary>
public static class CardParents
{
    /// <param name="sameConnection">Whether a candidate is seen by a connection that sees the card: those are tried first.</param>
    public static Guid? Suggest(IReadOnlyList<Line> card, IReadOnlyList<(Guid Account, bool SameConnection, IReadOnlyList<Line> Lines)> candidates)
    {
        var pool = candidates.Any(c => c.SameConnection) ? candidates.Where(c => c.SameConnection).ToList() : candidates.ToList();
        if (pool.Count == 1)
            return pool[0].Account;
        var scores = pool.Select(c => (c.Account, Score: Score(card, c.Lines))).Where(s => s.Score > 0).OrderByDescending(s => s.Score).ToList();
        // A tie is no suggestion.
        return scores is [var best, ..] && (scores.Count == 1 || scores[1].Score < best.Score) ? best.Account : null;
    }

    private static int Score(IReadOnlyList<Line> card, IReadOnlyList<Line> checking)
    {
        var debits = checking.Where(l => l.Amount < 0).ToList();
        var mirrored = card.Count(c => c.Amount < 0
            && debits.Any(d => Math.Round(d.Amount, 2) == Math.Round(c.Amount, 2) && Math.Abs(Period.DaysBetween(c.BookedOn, d.BookedOn)) <= InternalTransfers.Days));
        // ponytail: a deferred card's cycle is taken as calendar months, the usual French one; another cycle scores by its mirrored lines only.
        var settled = debits.Count(d => card.Count > 0 && new[] { d.BookedOn.With(DateAdjusters.StartOfMonth), d.BookedOn.PlusMonths(-1).With(DateAdjusters.StartOfMonth) }
            .Any(since => CardSettlement.Settles(d, card, since)));
        // Either pattern, not both: a debit that echoes a single card line also « pays » it.
        return Math.Max(mirrored, settled);
    }
}
