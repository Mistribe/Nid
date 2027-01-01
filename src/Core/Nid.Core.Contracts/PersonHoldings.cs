using NodaTime;
using UnambitiousFx.Functional;

namespace Nid.Core.Contracts;

/// <summary>
/// Succession spec, « Other assets »: a person's own part of an item of the net worth, in euros to the cent, a debt negative. <c>Amount</c> null:
/// the item has no value, or its currency no rate. <c>Retirement</c>: a PER.
/// </summary>
public sealed record PersonHolding(ItemId Item, string Module, string Name, decimal? Amount, bool LifeInsurance, bool Retirement);

public interface IPersonHoldings
{
    /// <summary>What <paramref name="person"/> holds among the items <paramref name="reader"/> may see: another reader may get more, or less.</summary>
    Task<Result<IReadOnlyList<PersonHolding>>> ForAsync(PersonId reader, PersonId person, LocalDate today, CancellationToken ct);
}
