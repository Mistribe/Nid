using Nid.Core.Contracts;
using Nid.Platform.Contracts;
using Nid.Tax.Contracts;
using Nid.Tax.Domain;
using UnambitiousFx.Functional;
using UnambitiousFx.Functional.Failures;
using UnambitiousFx.Synapse.Abstractions;

namespace Nid.Tax.Application;

/// <summary>
/// The withholding rates really applied in a year (a modulation, a new rate), all of them: a change left out is removed. Then the
/// estimate they give. <c>Version</c> is the estimate's <c>AppliedRates.Version</c>, null when the year had none.
/// </summary>
public sealed record SaveWithholdingRatesCommand(int Year, IReadOnlyList<WithholdingRateChange> Changes, VisibilityScope Scope, uint? Version = null)
    : ICommand<TaxEstimateView>;

[RequestHandler<SaveWithholdingRatesCommand, TaxEstimateView>]
public sealed class SaveWithholdingRatesHandler(TaxEstimates estimates, ITaxWithholdingStore store, IHouseholdCalendar calendar)
    : IRequestHandler<SaveWithholdingRatesCommand, TaxEstimateView>
{
    public async ValueTask<Result<TaxEstimateView>> HandleAsync(SaveWithholdingRatesCommand command, CancellationToken ct = default)
    {
        var today = await calendar.TodayAsync(ct);
        if (TaxEstimates.CheckYear(command.Year, today) is { } failure)
            return Result.Failure<TaxEstimateView>(failure);
        if (!TaxChecks.WithholdingOk(command.Changes))
            return Result.Failure<TaxEstimateView>(new Failure(TaxCodes.InvalidWithholding,
                "A month from 1 to 12 has one change, of origin administration or modulation, with at least a rate (0 to 60 %, one decimal) or a rental instalment.", null));
        if (!await store.SaveAsync(command.Year, [.. command.Changes.OrderBy(c => c.FromMonth)], command.Version, ct))
            return Result.Failure<TaxEstimateView>(new ConflictFailure("The year's withholding rates changed since they were read: reload them.") { Code = TaxCodes.WithholdingConflict });
        return await estimates.EstimateAsync(command.Year, command.Scope, today, ct);
    }
}
