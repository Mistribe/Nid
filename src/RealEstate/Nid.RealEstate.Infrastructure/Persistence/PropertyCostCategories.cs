using Microsoft.EntityFrameworkCore;
using Nid.RealEstate.Contracts;

namespace Nid.RealEstate.Infrastructure.Persistence;

public sealed class PropertyCostCategories(RealEstateDbContext db) : IPropertyCostCategories
{
    public async Task<IReadOnlyDictionary<Guid, string>> CategoriesAsync(IReadOnlyCollection<Guid> costs, CancellationToken ct)
        => await db.RecurringCosts.AsNoTracking().Where(c => costs.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Category, ct);
}
