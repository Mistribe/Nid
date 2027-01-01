using Nid.Core.Contracts;
using NodaTime;

namespace Nid.RealEstate.Contracts;

public enum FamilyUnion { None, Pacs, Married }

/// <summary><c>Community</c>: married without a contract.</summary>
public enum MarriageRegime { Community, Separation, Other }

/// <summary><c>Partner</c>: the spouse or the PACS partner.</summary>
public enum FamilyLink { Partner, Child, Parent, Sibling, NephewNiece, Relative, Other }

/// <summary>A relative of an SCI's partner: a person of the household, an outside partner of the same SCI, or a name. <c>OfCouple</c>: a child of both spouses.</summary>
public sealed record FamilyRelative(Guid Id, FamilyLink Link, PersonId? Person, Guid? Partner, string? Name, LocalDate? BirthDate, bool OfCouple);

/// <summary><c>Exempt</c>: a cash gift under CGI art. 790 G, which uses no allowance.</summary>
public sealed record FamilyGift(Guid Relative, LocalDate On, decimal Amount, bool Exempt);

/// <summary>
/// Succession spec, « The family situation » of one partner of an SCI. <c>SharesOfCouple</c> and <c>PartnerSharesOfCouple</c> say whether their shares and
/// their spouse's belong to the couple (community only). <c>OtherAssets</c>: a typed net amount; null, Nid's own figure for a person of the household.
/// </summary>
public sealed record FamilySituation(
    FamilyUnion Union, MarriageRegime? Regime, bool SharesOfCouple, bool PartnerSharesOfCouple, bool GiftBetweenSpouses,
    IReadOnlyList<FamilyRelative> Relatives, IReadOnlyList<FamilyGift> Gifts, Guid? WillTo, decimal? WillPercent, decimal? OtherAssets);
