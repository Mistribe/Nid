namespace Nid.RealEstate.Contracts;

/// <summary>The categories (<see cref="PropertyCategories.Expense"/>) of planned costs, for the category a bank line linked to one takes.</summary>
public interface IPropertyCostCategories
{
    /// <summary>By the id a <c>cost:</c> charge's key names; a deleted cost is absent. A registry-level read, no access check: the caller already checked the link.</summary>
    Task<IReadOnlyDictionary<Guid, string>> CategoriesAsync(IReadOnlyCollection<Guid> costs, CancellationToken ct);
}
