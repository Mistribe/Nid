using Nid.Core.Application.Dashboard;
using Nid.Core.Contracts;
using Nid.Core.Domain.Scenarios;
using Nid.Platform.Contracts;
using UnambitiousFx.Functional;
using UnambitiousFx.Synapse.Abstractions;

namespace Nid.Core.Application.Scenarios;

/// <summary>
/// The down payment of a purchase still being typed, its loans not known yet: <c>Costs</c> is the price and every fee, <c>Envelopes</c>
/// what each one gives. Nothing is written.
/// </summary>
public sealed record SummarizeFundingQuery(VisibilityScope Scope, IReadOnlyList<decimal> Costs, IReadOnlyList<decimal> Envelopes, PurchaseSale? Sale)
    : IQuery<FundingSummaryView>;

/// <summary><c>DownPayment</c> holds <c>FromSale</c>, the sale's part of it; <c>ToBorrow</c> is what it leaves of <c>Cost</c>, never negative.</summary>
public sealed record FundingSummaryView(DashboardMoneyView Cost, DashboardMoneyView DownPayment, DashboardMoneyView FromSale, DashboardMoneyView ToBorrow);

[RequestHandler<SummarizeFundingQuery, FundingSummaryView>]
public sealed class SummarizeFundingHandler(ScenarioFactsReader facts, IHouseholdSettings household) : IRequestHandler<SummarizeFundingQuery, FundingSummaryView>
{
    public async ValueTask<Result<FundingSummaryView>> HandleAsync(SummarizeFundingQuery query, CancellationToken ct = default)
    {
        var netSeller = 0m;
        if (query.Sale is { } sale)
        {
            var read = await facts.NetSellerAsync(sale, query.Scope, ct);
            if (read.TryGetFailure(out var failure)) return Result.Failure<FundingSummaryView>(failure!);
            read.TryGetValue(out netSeller);
        }
        var currency = await household.ReferenceCurrencyAsync(ct);
        var cost = query.Costs.Sum();
        var plan = ScenarioRules.DownPayment(cost, query.Envelopes.Sum(), netSeller);
        DashboardMoneyView Money(decimal amount) => CapacityView.Money(amount, currency);
        return Result.Success(new FundingSummaryView(Money(cost), Money(plan.Total), Money(plan.FromSale), Money(plan.ToBorrow)));
    }
}
