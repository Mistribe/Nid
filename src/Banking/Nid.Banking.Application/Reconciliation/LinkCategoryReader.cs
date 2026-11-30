using Nid.Banking.Contracts;
using Nid.Banking.Domain;
using Nid.Core.Contracts;
using Nid.RealEstate.Contracts;
using Nid.Subscriptions.Contracts;

namespace Nid.Banking.Application.Reconciliation;

/// <summary>The category key a link gives its line (<see cref="LinkCategory.KeyFor"/>), reading only what the link's target needs.</summary>
public sealed class LinkCategoryReader(IItemRegistry items, ISubscriptionLabels labels, IPropertyCostCategories costs)
{
    public async Task<string?> KeyAsync(BankLink link, string? charge, bool credit, CancellationToken ct)
        => (await KeysAsync([(link, charge, credit)], ct))[0];

    /// <summary><see cref="KeyAsync"/> for many links, in the same order, in as many reads whatever their number.</summary>
    public async Task<IReadOnlyList<string?>> KeysAsync(IReadOnlyList<(BankLink Link, string? Charge, bool Credit)> links, CancellationToken ct)
    {
        // A link does not keep its charge's kind, but a real-estate one's key tells an insurance and a planned cost.
        links = [.. links.Select(l => l with { Charge = l.Charge ?? KindOf(l.Link) })];
        // The item's kind tells a property from a loan, only when no charge does.
        var estate = links.Where(l => l.Charge is null && l.Link.TargetModule == "realestate").Select(l => l.Link.TargetItem).OfType<ItemId>().Distinct().ToList();
        var subscribed = links.Where(IsSubscription).Select(l => l.Link.TargetItem).OfType<ItemId>().Distinct().ToList();
        var planned = links.Select(CostOf).OfType<Guid>().Distinct().ToList();
        var costCategories = planned.Count == 0 ? null : await costs.CategoriesAsync(planned, ct);
        var kinds = await items.FindManyAsync(estate, ct);
        var labelled = subscribed.Count == 0 ? null : await labels.LabelKeysAsync(subscribed, ct);
        return links.Select(l => LinkCategory.KeyFor(
            l.Link.Outcome, l.Charge, l.Link.TargetModule,
            l.Charge is null && l.Link is { TargetModule: "realestate", TargetItem: { } item } ? kinds.GetValueOrDefault(item)?.Kind : null,
            l.Credit,
            IsSubscription(l) && l.Link.TargetItem is { } subscription ? labelled?.GetValueOrDefault(subscription) ?? [] : [],
            CostOf(l) is { } cost ? costCategories?.GetValueOrDefault(cost) : null)).ToList();
    }

    private static string? KindOf(BankLink link)
        => link is not { TargetModule: "realestate", TargetKey: { } key } ? null
            : ChargeFamily.CostOf(key) is not null ? ChargeKinds.PropertyCost
            : ChargeFamily.Of(key) == "insurance" ? ChargeKinds.LoanInsurance
            : null;

    private static Guid? CostOf((BankLink Link, string? Charge, bool Credit) l)
        => l.Charge == ChargeKinds.PropertyCost ? ChargeFamily.CostOf(l.Link.TargetKey) : null;

    private static bool IsSubscription((BankLink Link, string? Charge, bool Credit) l)
        => l.Charge == ChargeKinds.Subscription || l.Link.TargetModule == "subscriptions";
}
