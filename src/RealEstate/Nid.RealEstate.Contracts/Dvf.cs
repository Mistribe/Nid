using Nid.Core.Contracts;
using NodaTime;

namespace Nid.RealEstate.Contracts;

public static class DvfCodes
{
    public const string Disabled = "realestate.dvf_disabled";
    public const string NotEligible = "realestate.dvf_not_eligible";
    public const string InvalidDwelling = "realestate.invalid_dwelling";
    public const string GeocoderUnavailable = "realestate.geocoder_unavailable";
}

/// <summary>Public sales data (DVF) settings: the host registers the defaults (not bound from configuration: nothing needs to change them yet).</summary>
public sealed class DvfOptions
{
    public string GeocoderUrl { get; set; } = "https://data.geopf.fr/geocodage/search";

    /// <summary>Below this score the geocoder's best match is too vague to trust.</summary>
    public decimal MinScore { get; set; } = 0.6m;
}

/// <summary>The geocoder's best match for an address; <see cref="CityCode"/> is the INSEE commune code.</summary>
public sealed record GeocodeMatch(decimal Latitude, decimal Longitude, string Label, decimal Score, string CityCode);

/// <summary>Wire <c>flat</c> / <c>house</c> through <see cref="LoanWire"/>.</summary>
public enum Dwelling { Flat, House }

/// <summary>Where the geocoder put a property; <c>Address</c> is the text that was sent.</summary>
public sealed record PropertyLocation(decimal Latitude, decimal Longitude, string Label, decimal Score, string CityCode, string Address, Instant LocatedAt);

/// <summary>
/// A property's DVF block. <c>UnlocatedAddress</c> is the text last sent that found nothing (or scored below the minimum),
/// so it is not sent again.
/// </summary>
public sealed record PropertyDvf(bool OptedIn, PersonId? OptedInBy, Dwelling? Dwelling, PropertyLocation? Location, string? UnlocatedAddress)
{
    public static readonly PropertyDvf Off = new(false, null, null, null, null);
}

/// <summary>One single-dwelling sale of the public sales files: <c>MutationId</c> is the file's <c>id_mutation</c>, <c>Price</c> its <c>valeur_fonciere</c>.</summary>
public sealed record DvfSale(string MutationId, LocalDate SoldOn, string CommuneCode, Dwelling Dwelling, decimal SurfaceM2, int? Rooms, decimal Price, decimal Latitude, decimal Longitude);

/// <summary>What a pass over a sales file kept, by département; <c>Stopped</c> when the caller asked to stop (<c>Sales</c> is then empty).</summary>
public sealed record DvfRead(IReadOnlyDictionary<string, IReadOnlyList<DvfSale>> Sales, bool Stopped);
