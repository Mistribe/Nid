using Nid.Core.Contracts;
using Nid.Tax.Contracts;
using Nid.Tax.Domain;
using Nid.Platform.Contracts;
using UnambitiousFx.Functional;
using UnambitiousFx.Synapse.Abstractions;

namespace Nid.Tax.Application;

/// <summary>Tax estimate spec §8: the calculation of given inputs; nothing is read nor stored.</summary>
public sealed record SimulateTaxQuery(TaxInputs Inputs, VisibilityScope? Scope = null) : IQuery<TaxResultView>;

[RequestHandler<SimulateTaxQuery, TaxResultView>]
public sealed class SimulateTaxHandler(IHouseholdCalendar calendar, TaxEstimates estimates) : IRequestHandler<SimulateTaxQuery, TaxResultView>
{
    public async ValueTask<Result<TaxResultView>> HandleAsync(SimulateTaxQuery query, CancellationToken ct = default)
    {
        var inputs = query.Inputs;
        var today = await calendar.TodayAsync(ct);
        if ((TaxEstimates.CheckYear(inputs.Year, today) ?? TaxEstimates.CheckInputs(inputs)) is { } failure)
            return Result.Failure<TaxResultView>(failure);
        var simulated = TaxCalculator.Compute(inputs);
        // #759: the safe cut over the months a rate asked today still reaches, as the estimate's « Baisse sans risque ».
        if (query.Scope is not { } scope) return Result.Success(TaxResultView.Of(simulated.CutFrom(today)));
        var estimate = await estimates.ComputeAsync(inputs.Year, scope, today, ct);
        if (estimate.TryGetFailure(out var estimateFailure)) return Result.Failure<TaxResultView>(estimateFailure!);
        estimate.TryGetValue(out var before);
        // The recorded rates are the same people's, in the estimate's order: the simulated balance compares like with like.
        var people = before!.Withholding.Declarants;
        if (people.Count == simulated.Withholding.Declarants.Count)
            simulated = simulated with
            {
                Withholding = simulated.Withholding with { Declarants = simulated.Withholding.Declarants.Select((d, i) => d with { Person = people[i].Person }).ToList() },
            };
        simulated = (await estimates.AppliedAsync(simulated, today, ct)).CutFrom(today);
        return Result.Success(TaxResultView.Of(simulated) with
        {
            Differences = new TaxDifferencesView(
                TaxEstimates.Amount(simulated.TotalTax - before.TotalTax), TaxEstimates.Amount(simulated.NetAfterTaxMonthly - before.NetAfterTaxMonthly),
                TaxEstimates.Amount(simulated.Withholding.Balance - before.Withholding.Balance)),
        });
    }
}
