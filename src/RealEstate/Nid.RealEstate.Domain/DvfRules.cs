using Nid.RealEstate.Contracts;

namespace Nid.RealEstate.Domain;

public static class DvfRules
{
    /// <summary>Only a dwelling has public sales to compare with.</summary>
    public static bool Eligible(PropertyType type)
        => type is PropertyType.PrimaryResidence or PropertyType.SecondaryResidence or PropertyType.Rental;

    /// <summary>Opted in, with an address that is not the one already sent (found or not).</summary>
    public static bool NeedsGeocoding(PropertyDvf dvf, string? postalAddress)
        => dvf.OptedIn && !string.IsNullOrWhiteSpace(postalAddress)
            && !string.Equals(postalAddress.Trim(), (dvf.Location?.Address ?? dvf.UnlocatedAddress)?.Trim(), StringComparison.Ordinal);

    public static bool Accept(GeocodeMatch? match, decimal minScore) => match is not null && match.Score >= minScore;
}
