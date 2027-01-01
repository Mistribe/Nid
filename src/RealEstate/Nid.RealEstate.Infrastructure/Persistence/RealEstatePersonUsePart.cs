using Microsoft.EntityFrameworkCore;
using Nid.Core.Contracts;

namespace Nid.RealEstate.Infrastructure.Persistence;

/// <summary>#156: the family situations of SCI partners that name a person as a relative.</summary>
public sealed class RealEstatePersonUsePart(RealEstateDbContext db) : IPersonUsePart
{
    public async Task<IReadOnlyList<DeletionCount>> UsesAsync(PersonId person, CancellationToken ct)
        => [new("family_situations", await db.PartnerRelatives.CountAsync(r => r.PersonId == person.Value, ct))];
}
