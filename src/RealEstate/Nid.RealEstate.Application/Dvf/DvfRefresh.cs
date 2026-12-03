using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Nid.Core.Contracts;
using Nid.Platform.Contracts;
using Nid.RealEstate.Contracts;
using Nid.RealEstate.Domain;

namespace Nid.RealEstate.Application.Dvf;

/// <summary>What one refresh did: suggestions stored, and properties left without one because no adult can review it.</summary>
public sealed record DvfRefreshed(int Suggested, int Unreviewable);

/// <summary>
/// #11 §5.6: after a load replaced the sales of some départements, each opted-in property whose comparables lie there gets today's
/// suggestion, proposed only when it moved past <see cref="DvfOptions.Threshold"/> from the latest valuation and is not already the
/// pending amount. It is submitted as the adult who opted the property in, else another signed-in adult who can write it
/// (<see cref="Actor.BankSync"/>); one property's failure never stops the others.
/// </summary>
public sealed partial class DvfRefresh(
    IServiceScopeFactory scopes, DvfSuggestions suggestions, IPersonRegistry persons, IAccessPolicy policy, IHouseholdCalendar calendar,
    DvfOptions options, ILogger<DvfRefresh> log)
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Refreshing the DVF suggestion of {Item} threw {Exception}")]
    private partial void LogThrew(Guid item, string exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The DVF suggestion of {Item} was refused {Code}")]
    private partial void LogRefused(Guid item, string? code);

    public async Task<DvfRefreshed> RunAsync(IReadOnlyList<DvfCandidate> candidates, IReadOnlySet<string> refreshed, CancellationToken ct)
    {
        int suggested = 0, unreviewable = 0;
        var today = await calendar.TodayAsync(ct);
        foreach (var candidate in candidates)
        {
            try
            {
                if (DvfRules.CurrentLocation(candidate.Type, candidate.Dvf, candidate.PostalAddress) is not { } location
                    || DvfDepartements.Of(location.CityCode) is not { } home
                    || !DvfDepartements.Plan([home]).Load.Overlaps(refreshed))
                    continue;
                if (!(await suggestions.ComputeAsync(candidate.Item, today, ct)).TryGetValue(out var suggestion))
                    continue;
                if (await ReviewerAsync(candidate, ct) is not { } reviewer)
                {
                    unreviewable++;
                    continue;
                }

                await using var scope = scopes.CreateAsyncScope();
                var services = scope.ServiceProvider;
                services.GetRequiredService<IActorAccessor>().Current = Actor.BankSync(reviewer);
                if (!(await services.GetRequiredService<IValuations>().LatestAsync(candidate.Item, today, ct)).TryGetValue(out var latest)
                    || !DvfSuggest.Moved(suggestion!.Value, latest!.Value?.Value.Amount, options.Threshold))
                    continue;
                // The same amount already waiting: a new one would only supersede it and notify again.
                var pending = await services.GetRequiredService<IProposalSubmitter>().PendingAsync(DvfSuggestionProposal.KindName, candidate.Item, ct);
                if (pending.Any(p => DvfSuggestionProposal.Read(p).TryGetValue(out var shown) && shown.Amount == suggestion.Value))
                    continue;
                var proposed = await services.GetRequiredService<DvfSuggestions>().ProposeAsync(candidate.Item, ct);
                if (proposed.TryGetValue(out var created))
                    suggested += created ? 1 : 0;
                else
                    LogRefused(candidate.Item.Value, proposed.TryGetFailure(out var failure) ? failure!.Code : null);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                LogThrew(candidate.Item.Value, e.GetType().Name);
            }
        }
        return new DvfRefreshed(suggested, unreviewable);
    }

    /// <summary>The adult who opted in when they still can, else the first signed-in adult who writes the property; null when none.</summary>
    private async Task<PersonId?> ReviewerAsync(DvfCandidate candidate, CancellationToken ct)
    {
        var adults = (await persons.ListAsync(ct)).Where(p => p is { Kind: PersonKind.Adult, IsPending: false }).Select(p => p.Id).ToList();
        if (candidate.Dvf.OptedInBy is { } by && adults.Remove(by))
            adults.Insert(0, by);
        foreach (var adult in adults)
            if ((await policy.CheckAsync(adult, candidate.Item, AccessKind.Write, ct)).IsSuccess)
                return adult;
        return null;
    }
}
