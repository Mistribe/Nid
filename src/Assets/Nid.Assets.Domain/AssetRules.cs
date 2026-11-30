using Nid.Assets.Contracts;
using NodaTime;
using UnambitiousFx.Functional.Failures;

namespace Nid.Assets.Domain;

/// <summary>The editable fields of an asset, as a request sends them: an edit replaces every one.</summary>
public sealed record AssetDetails(
    string Kind, decimal? PurchasePrice, LocalDate? PurchasedOn, string? Note, decimal? WeightGrams, decimal? Fineness,
    LocalDate? RegisteredOn = null, int? MileageKm = null, LocalDate? MileageOn = null, int? FiscalHp = null, string? Energy = null,
    decimal? DepreciationRate = null, LocalDate? NextInspectionOn = null, LocalDate? NextServiceOn = null);

/// <summary>#650: a vehicle's mileage on a date; each mileage written is kept, one per day.</summary>
public sealed record MileageReading(LocalDate On, int Km);

/// <summary>The bounds of an asset's fields. The first refusal wins; null when there is none.</summary>
public static class AssetRules
{
    public const decimal FinenessMax = 1000m;
    private const decimal AmountBound = 1_000_000_000_000m;
    private const decimal WeightBound = 1_000_000_000m; // numeric(12,3)

    public static Failure? Check(AssetDetails d, LocalDate today)
    {
        if (!AssetKinds.All.Contains(d.Kind))
            return Refuse(AssetsCodes.UnknownKind, "kind", $"'{d.Kind}' is not an asset kind.");
        if ((d.PurchasePrice is null) != (d.PurchasedOn is null))
            return Refuse(AssetsCodes.PurchaseIncomplete, d.PurchasePrice is null ? "purchasePrice" : "purchasedOn", "A purchase has a price and a date, or neither.");
        if (d.PurchasePrice is { } price)
        {
            if (price <= 0m || decimal.Round(price, 2) != price || price >= AmountBound)
                return Refuse(AssetsCodes.InvalidPurchase, "purchasePrice", "A price is above zero, with at most two decimals, below 10^12.");
            if (d.PurchasedOn > today)
                return Refuse(AssetsCodes.InvalidPurchase, "purchasedOn", "A purchase is not dated after today.");
        }
        if (VehicleCheck(d, today) is { } vehicle)
            return vehicle;
        if (d.Kind != AssetKinds.PreciousMetal)
            return d.WeightGrams is not null ? Refuse(AssetsCodes.MetalOnly, "weightGrams", "A weight is for a precious metal only.")
                : d.Fineness is not null ? Refuse(AssetsCodes.MetalOnly, "fineness", "A fineness is for a precious metal only.")
                : null;
        if (d.WeightGrams is { } w && (w <= 0m || w >= WeightBound || decimal.Round(w, 3) != w))
            return Refuse(AssetsCodes.InvalidWeight, "weightGrams", "A weight is above zero, with at most three decimals.");
        if (d.Fineness is { } f && (f <= 0m || f > FinenessMax || decimal.Round(f, 1) != f))
            return Refuse(AssetsCodes.InvalidFineness, "fineness", "A fineness is above 0 and at most 1000, with at most one decimal.");
        return null;
    }

    private const int MileageBound = 10_000_000;

    private static Failure? VehicleCheck(AssetDetails d, LocalDate today)
    {
        if (d.Kind != AssetKinds.Vehicle)
            return d.RegisteredOn is not null ? Refuse(AssetsCodes.VehicleOnly, "registeredOn", "A registration date is for a vehicle only.")
                : d.MileageKm is not null ? Refuse(AssetsCodes.VehicleOnly, "mileageKm", "A mileage is for a vehicle only.")
                : d.MileageOn is not null ? Refuse(AssetsCodes.VehicleOnly, "mileageOn", "A mileage date is for a vehicle only.")
                : d.FiscalHp is not null ? Refuse(AssetsCodes.VehicleOnly, "fiscalHp", "A fiscal horsepower is for a vehicle only.")
                : d.Energy is not null ? Refuse(AssetsCodes.VehicleOnly, "energy", "An energy is for a vehicle only.")
                : d.DepreciationRate is not null ? Refuse(AssetsCodes.VehicleOnly, "depreciationRate", "A depreciation rate is for a vehicle only.")
                : d.NextInspectionOn is not null ? Refuse(AssetsCodes.VehicleOnly, "nextInspectionOn", "A technical inspection date is for a vehicle only.")
                : d.NextServiceOn is not null ? Refuse(AssetsCodes.VehicleOnly, "nextServiceOn", "A service date is for a vehicle only.")
                : null;
        if (d.RegisteredOn > today)
            return Refuse(AssetsCodes.InvalidDate, "registeredOn", "A registration is not dated after today.");
        if ((d.MileageKm is null) != (d.MileageOn is null))
            return Refuse(AssetsCodes.MileageIncomplete, d.MileageKm is null ? "mileageKm" : "mileageOn", "A mileage has a reading and a date, or neither.");
        if (d.MileageKm is < 0 or >= MileageBound)
            return Refuse(AssetsCodes.InvalidMileage, "mileageKm", "A mileage is at least 0 and below 10 000 000 km.");
        if (d.MileageOn > today)
            return Refuse(AssetsCodes.InvalidDate, "mileageOn", "A mileage is not dated after today.");
        if (d.FiscalHp is < 1 or > 99)
            return Refuse(AssetsCodes.InvalidFiscalHp, "fiscalHp", "Fiscal horsepower is between 1 and 99.");
        if (d.Energy is not null && !AssetEnergies.All.Contains(d.Energy))
            return Refuse(AssetsCodes.InvalidEnergy, "energy", $"'{d.Energy}' is not an energy; one of {string.Join(", ", AssetEnergies.All)}.");
        if (d.DepreciationRate is { } rate && (rate <= 0m || rate >= 100m || decimal.Round(rate, 2) != rate))
            return Refuse(AssetsCodes.InvalidDepreciationRate, "depreciationRate", "A depreciation rate is above 0 and below 100 (% a year), with at most two decimals.");
        return null;
    }

    /// <summary>A value is always present: a purchase price, or at least one valuation.</summary>
    public static bool HasValue(AssetDetails d, int valuationCount) => d.PurchasePrice is not null || valuationCount > 0;

    private static Failure Refuse(string code, string field, string message)
        => new(code, message, new Dictionary<string, object?> { ["field"] = field });
}
