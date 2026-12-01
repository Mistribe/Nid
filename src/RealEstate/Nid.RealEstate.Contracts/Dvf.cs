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
