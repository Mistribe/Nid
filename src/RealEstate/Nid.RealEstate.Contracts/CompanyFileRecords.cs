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

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FamilyRecord? Family { get; init; }
}

/// <summary>Succession spec: the partner's family situation, read by the rules of the screens.</summary>
public sealed record FamilyRecord
{
    public required string Union { get; init; }
    public string? Regime { get; init; }
    public bool SharesOfCouple { get; init; }
    public bool PartnerSharesOfCouple { get; init; }
    public bool GiftBetweenSpouses { get; init; }
    public required IReadOnlyList<FamilyRelativeRecord> Relatives { get; init; }
    public MoneyRecord? OtherAssets { get; init; }
}

/// <summary>One of <c>Person</c>, <c>Partner</c> (another partner of this SCI, by its <c>Id</c>) and <c>Name</c>.</summary>
public sealed record FamilyRelativeRecord
{
    public required string Link { get; init; }
    public string? Person { get; init; }
    public string? Partner { get; init; }
    public string? Name { get; init; }
    public string? BirthDate { get; init; }
    public bool OfCouple { get; init; }
    public IReadOnlyList<FamilyGiftRecord>? Gifts { get; init; }

    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.WriteAsString)]
    public decimal? WillPercent { get; init; }
}

public sealed record FamilyGiftRecord
{
    public required string On { get; init; }
    public required MoneyRecord Amount { get; init; }
    public bool Exempt { get; init; }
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
