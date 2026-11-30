using Microsoft.EntityFrameworkCore;
using Nid.Core.Contracts;
using Nid.Subscriptions.Contracts;

namespace Nid.Subscriptions.Infrastructure.Persistence;

public sealed class SubscriptionLabels(SubscriptionsDbContext db) : ISubscriptionLabels
{
    public async Task<IReadOnlyDictionary<ItemId, IReadOnlyList<string>>> LabelKeysAsync(IReadOnlyCollection<ItemId> subscriptions, CancellationToken ct)
    {
        var ids = subscriptions.Select(s => s.Value).ToList();
        var rows = await db.Subscriptions.AsNoTracking().Where(s => ids.Contains(s.ItemId))
            .Join(db.Providers, s => s.ProviderKey, p => p.Key, (s, p) => new { s.ItemId, p.LabelKeys })
            .ToListAsync(ct);
        var found = rows.ToDictionary(r => new ItemId(r.ItemId), r => (IReadOnlyList<string>)r.LabelKeys);
        // What the subscription says it is comes before what its provider sells: a car insurance from a provider labelled « car ».
        foreach (var insurance in await db.Insurances.AsNoTracking().Where(i => ids.Contains(i.ItemId)).Select(i => new { i.ItemId, i.Kind }).ToListAsync(ct))
            found[new ItemId(insurance.ItemId)] =
                [insurance.Kind == "health" ? "health-insurance" : "insurance", .. found.GetValueOrDefault(new ItemId(insurance.ItemId)) ?? []];
        return found;
    }
}
