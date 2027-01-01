using System.Text.Json.Serialization;
using Nid.Core.Contracts;

namespace Nid.RealEstate.Contracts;

// SCI spec: the `companies` section. An SCI is one entity, its partners and statements in it, so a replacement takes it whole.

public sealed record CompanyRecord
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string HouseLabel { get; init; }
    public string? Note { get; init; }
    public required IReadOnlyList<CompanyPartnerRecord> Partners { get; init; }
    public required IReadOnlyList<CompanyStatementRecord> Statements { get; init; }
    public string Visibility { get; set; } = "shared";

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ShareLevel { get; set; }
}

/// <summary><c>Id</c> links the sums owed, within this SCI only; <c>Person</c>, or <c>Name</c> for a partner outside the household.</summary>
public sealed record CompanyPartnerRecord
{
    public required string Id { get; init; }
    public string? Person { get; init; }
    public string? Name { get; init; }
    public required int Shares { get; init; }
}

public sealed record CompanyStatementRecord
{
    public required string AsOf { get; init; }
    public required MoneyRecord HouseValue { get; init; }
    public required MoneyRecord LoanBalance { get; init; }
    public IReadOnlyList<CompanyOwedRecord>? Owed { get; init; }
    public string? Note { get; init; }
}

public sealed record CompanyOwedRecord
{
    public required string Partner { get; init; }
    public required MoneyRecord Amount { get; init; }
}
