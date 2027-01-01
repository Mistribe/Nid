using Nid.Core.Contracts;
using NodaTime;
using UnambitiousFx.Functional;

namespace Nid.Core.Application.Dashboard;

/// <summary>The dashboard's holdings, by one person's part: their own amount when the holding knows it (an SCI), their share of it otherwise.</summary>
public sealed class PersonHoldingsReader(IEnumerable<INetWorthContribution> netWorth, IFxRates fx) : IPersonHoldings
{
    public async Task<Result<IReadOnlyList<PersonHolding>>> ForAsync(PersonId reader, PersonId person, LocalDate today, CancellationToken ct)
    {
        var worth = await Contributions.CollectAsync(netWorth, c => c.NetWorthAsync(reader, VisibilityScope.Me, today, ct));
        if (worth.TryGetFailure(out var failure))
            return Result.Failure<IReadOnlyList<PersonHolding>>(failure!);
        worth.TryGetValue(out var parts);
        var held = parts!.SelectMany(p => p.Holdings).Where(h => h.Owners.Any(o => o.PersonId == person)).ToList();
        var foreign = held.Where(h => h.Value is not null).Select(h => h.Value!.Value.Currency).Where(c => c != Currency.Eur).Distinct().ToList();
        var rates = foreign.Count == 0 ? RateTable.Empty(today, 0) : await fx.LoadAsync([.. foreign, Currency.Eur], today, today, ct);

        decimal? Part(Holding holding)
        {
            if (holding.Value is not { } value)
                return null;
            var own = holding.ByPerson is { } amounts
                ? amounts.GetValueOrDefault(person)
                : value.Amount * holding.Owners.Where(o => o.PersonId == person).Sum(o => o.ShareBp) / 10_000m;
            return !rates.TryConvert(own, value.Currency, Currency.Eur, today, projected: false, out var euros, out _) ? null
                : Math.Round(euros, 2, MidpointRounding.AwayFromZero);
        }

        return Result.Success<IReadOnlyList<PersonHolding>>(
            held.Select(h => new PersonHolding(h.Item, h.Module, h.Name, Part(h), h.LifeInsurance, h.UnlocksAtRetirement)).ToList());
    }
}
