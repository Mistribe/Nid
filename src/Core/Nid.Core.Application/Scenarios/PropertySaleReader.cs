using System.Globalization;
using Nid.Core.Contracts;
using Nid.Platform.Contracts;
using NodaTime;
using UnambitiousFx.Functional.Failures;

namespace Nid.Core.Application.Scenarios;

/// <summary>A sold property as the reader sees it: <c>Page</c> is the sale engine's (null when it has none), <c>Amount</c> its tax.</summary>
public sealed record TaxedSale(bool Seen, SaleItemView? Page, decimal Amount)
{
    public bool TaxUnavailable => Seen && Page is null or { Status: "finding" };
}

/// <summary>The property a scenario sells, on its own or to pay for a purchase: whether the reader sees it, and the tax on its gain.</summary>
public sealed class PropertySaleReader(
    IHouseholdTax tax, IVisibleItems visible, IItemRegistry items, IRealEstateItems realEstate, IActorAccessor actor)
{
    public const string PropertyNotFound = "scenario.property_not_found";

    private PersonId Reader => actor.Current!.PersonId!.Value;

    /// <summary>An active property the reader sees in <paramref name="scope"/>.</summary>
    public async Task<bool> SeesAsync(ItemId property, VisibilityScope scope, CancellationToken ct)
        => (await visible.ForAsync(Reader, scope, ct)).Contains(property) && await IsActiveAsync(property, ct);

    /// <summary>A registry read, whoever may see the item.</summary>
    public async Task<bool> IsActiveAsync(ItemId property, CancellationToken ct)
        => (await items.FindManyAsync([property], ct)).TryGetValue(property, out var access) && access is { ArchivedAt: null } && realEstate.IsProperty(access);

    public async Task<Failure?> RefusalAsync(ItemId property, VisibilityScope scope, string path, CancellationToken ct)
        => await SeesAsync(property, scope, ct)
            ? null
            : FieldErrors.At(new Failure(PropertyNotFound, "No such property, or not one you can see.", null), path);

    /// <summary>The sale engine's tax on the sale's date (today when past), for the price less the agency fees.</summary>
    public async Task<TaxedSale> TaxAsync(SaleScenario sale, VisibilityScope scope, LocalDate today, CancellationToken ct)
    {
        if (!await SeesAsync(sale.Property, scope, ct)) return new(false, null, 0m);
        var on = sale.SaleOn < today ? today : sale.SaleOn;
        if (!(await tax.PropertySaleAsync(Reader, sale.Property, today, on, sale.Price - sale.AgencyFees, ct)).TryGetValue(out var page))
            return new(true, null, 0m);
        static decimal D(string? amount) => amount is null ? 0m : decimal.Parse(amount, CultureInfo.InvariantCulture);
        return new(true, page, D(page!.IncomeTax) + D(page.SocialTax) + D(page.Surtax));
    }
}
