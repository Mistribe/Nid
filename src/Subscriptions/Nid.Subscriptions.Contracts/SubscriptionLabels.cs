using Nid.Core.Contracts;

namespace Nid.Subscriptions.Contracts;

/// <summary>What subscriptions are, by their insurance details and their providers' catalog labels, for the category a bank line linked to one takes.</summary>
public interface ISubscriptionLabels
{
    /// <summary>
    /// Each subscription's provider <c>label_keys</c>, in catalog order, after <c>insurance</c> (<c>health-insurance</c> for a health one)
    /// when it has insurance details; a subscription with neither is absent. A registry-level read, no access check: the caller already
    /// checked the link.
    /// </summary>
    Task<IReadOnlyDictionary<ItemId, IReadOnlyList<string>>> LabelKeysAsync(IReadOnlyCollection<ItemId> subscriptions, CancellationToken ct);
}
