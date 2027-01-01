using System.Text.Json;
using Nid.Core.Contracts;
using Nid.RealEstate.Contracts;
using Nid.RealEstate.Domain;
using NodaTime;
using UnambitiousFx.Functional;
using UnambitiousFx.Functional.Failures;

namespace Nid.RealEstate.Application.Dvf;

/// <summary>#11: a property's value suggested from the stored public sales near it; read-only, never calls the geocoder.</summary>
public sealed class DvfSuggestions(IPropertyStore properties, IItemRegistry items, IHouseholdSettings household, IDvfSaleStore sales, IProposalSubmitter proposals)
{
    public const string SourceLabel = "Ventes publiques (DVF)";

    private static readonly JsonElement Empty = JsonDocument.Parse("{}").RootElement.Clone();

    /// <summary>The suggestion of <paramref name="today"/>, or the first reason none can be made.</summary>
    public async Task<Result<DvfSuggestion>> ComputeAsync(ItemId item, LocalDate today, CancellationToken ct)
    {
        if (!(await household.ReadAsync(ct)).DvfEnabled)
            return Refuse(DvfCodes.Disabled, "Public sales data is turned off for the household.");
        var loaded = await PropertyCheck.LoadWritableAsync(properties, items, item, ct);
        if (!loaded.TryGetValue(out var found))
            return Result.Failure<DvfSuggestion>(loaded.TryGetFailure(out var missing) ? missing! : throw new InvalidOperationException());
        var (property, access) = found;
        var dvf = await properties.FindDvfAsync(item, ct);
        if (dvf is not { OptedIn: true, Dwelling: { } dwelling })
            return Refuse(DvfCodes.NotOptedIn, "This property is not opted in to public sales data.");
        if (!DvfRules.Eligible(property.Details.Type))
            return Refuse(DvfCodes.NotEligible, "Only a home or a rental has public sales to compare with.");
        if (property.Details.SurfaceM2 is not { } surface || surface <= 0m)
            return Refuse(DvfCodes.NoSurface, "The property has no surface to compare prices per m² with.");
        if (access.Currency != "EUR")
            return Refuse(DvfCodes.NotEuro, "Public sales are in euros: the property is in another currency.");
        if (DvfRules.CurrentLocation(property.Details.Type, dvf, property.Details.PostalAddress) is not { } location)
            return Refuse(DvfCodes.NotLocated, "The property's address is not located yet.");
        if (DvfDepartements.Of(location.CityCode) is not { } departement || !DvfDepartements.Covered(departement))
            return Refuse(DvfCodes.NotCovered, "The public sales files do not cover this département.");
        if (!(await sales.LoadsAsync(ct)).Any(l => l.Departement == departement))
            return Refuse(DvfCodes.NoSales, "No public sales are loaded for this département yet.");

        var subject = new DvfSubject(dwelling, surface, location.Latitude, location.Longitude);
        var near = await sales.NearAsync(DvfSuggest.Area(subject), location.Latitude, location.Longitude, ct);
        // Cut at the cap, the read holds every sale only below its farthest one (a sale tied with it may be cut): no radius from there is trusted.
        // 10 m of margin: the read sorts on a flat map, the distance is great-circle (about 0.1 % apart).
        int? trusted = near.Count >= DvfSaleCaps.Near
            ? near.Max(s => DvfSuggest.DistanceM(location.Latitude, location.Longitude, s.Latitude, s.Longitude)) - 10
            : null;
        return DvfSuggest.Compute(subject, near, today, trusted) is { } suggestion
            ? Result.Success(suggestion)
            : Refuse(DvfCodes.TooFewSales, "Too few comparable sales nearby: check the property's surface.");
    }

    /// <summary>
    /// Proposes today's suggestion as the ambient actor (a person); <c>true</c> when stored, <c>false</c> when the same one was pending.
    /// The handler computes it: the payload sent is empty.
    /// </summary>
    public Task<Result<bool>> ProposeAsync(ItemId item, CancellationToken ct)
        => proposals.SubmitAsync(DvfSuggestionProposal.KindName, item, Empty, SourceLabel, ct);

    private static Result<DvfSuggestion> Refuse(string code, string message) => Result.Failure<DvfSuggestion>(new Failure(code, message, null));
}
