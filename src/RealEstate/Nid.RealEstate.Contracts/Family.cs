using Nid.Core.Contracts;
using NodaTime;

namespace Nid.RealEstate.Contracts;

public enum FamilyUnion { None, Pacs, Married }

/// <summary><c>Community</c>: married without a contract.</summary>
public enum MarriageRegime { Community, Separation, Other }

/// <summary><c>Partner</c>: the spouse or the PACS partner.</summary>
public enum FamilyLink { Partner, Child, Parent, Sibling, NephewNiece, Relative, Other }

/// <summary><c>Exempt</c>: a cash gift under CGI art. 790 G, which uses no allowance.</summary>
public sealed record FamilyGift(LocalDate On, decimal Amount, bool Exempt);

/// <summary>
/// A relative of an SCI's partner: a person of the household, an outside partner of the same SCI, or a name. <c>OfCouple</c>: a child of both spouses.
/// <c>Gifts</c>: what the partner gave them; <c>WillPercent</c>: what the will leaves them, for one relative at most.
/// </summary>
public sealed record FamilyRelative(
    Guid Id, FamilyLink Link, PersonId? Person, Guid? Partner, string? Name, LocalDate? BirthDate, bool OfCouple, IReadOnlyList<FamilyGift> Gifts, decimal? WillPercent);

/// <summary>
/// Succession spec, « The family situation » of one partner of an SCI. <c>SharesOfCouple</c> and <c>PartnerSharesOfCouple</c> say whether their shares and
/// their spouse's belong to the couple (community only). <c>OtherAssets</c>: a typed net amount; null, Nid's own figure for a person of the household.
/// </summary>
public sealed record FamilySituation(
    FamilyUnion Union, MarriageRegime? Regime, bool SharesOfCouple, bool PartnerSharesOfCouple, bool GiftBetweenSpouses,
    IReadOnlyList<FamilyRelative> Relatives, decimal? OtherAssets);
