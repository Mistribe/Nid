using Nid.Platform.Infrastructure.Audit;

namespace Nid.RealEstate.Infrastructure.Persistence;

/// <summary>1F3a spec §4.4 for the module's tables (specs 3A2 §2, 3C1 §2, 3C2 §2): every row is logged against its loan's, property's or SCI's item.</summary>
public sealed class RealEstateAuditMap : IAuditMap
{
    public IReadOnlyDictionary<Type, AuditRule> Audited { get; } = new Dictionary<Type, AuditRule>
    {
        [typeof(LoanRow)] = new(e => AuditItems.Of(e, nameof(LoanRow.ItemId))),
        [typeof(LoanPhaseRow)] = new(e => AuditItems.Of(e, nameof(LoanPhaseRow.LoanItemId))),
        [typeof(LoanInsuranceRow)] = new(e => AuditItems.Of(e, nameof(LoanInsuranceRow.LoanItemId))),
        [typeof(LoanFeeRow)] = new(e => AuditItems.Of(e, nameof(LoanFeeRow.LoanItemId))),
        [typeof(LoanEventRow)] = new(e => AuditItems.Of(e, nameof(LoanEventRow.LoanItemId))),
        [typeof(LoanBankScheduleRow)] = new(e => AuditItems.Of(e, nameof(LoanBankScheduleRow.LoanItemId))),
        [typeof(PropertyRow)] = new(e => AuditItems.Of(e, nameof(PropertyRow.ItemId))),
        [typeof(PropertyRecurringCostRow)] = new(e => AuditItems.Of(e, nameof(PropertyRecurringCostRow.PropertyItemId))),
        [typeof(PropertyTenancyRow)] = new(e => AuditItems.Of(e, nameof(PropertyTenancyRow.PropertyItemId))),
        [typeof(CompanyRow)] = new(e => AuditItems.Of(e, nameof(CompanyRow.ItemId))),
        [typeof(CompanyPartnerRow)] = new(e => AuditItems.Of(e, nameof(CompanyPartnerRow.CompanyItemId))),
        [typeof(CompanyStatementRow)] = new(e => AuditItems.Of(e, nameof(CompanyStatementRow.CompanyItemId))),
        [typeof(CompanyPartnerAccountRow)] = new(e => AuditItems.Of(e, nameof(CompanyPartnerAccountRow.CompanyItemId))),
        [typeof(PartnerFamilyRow)] = new(e => AuditItems.Of(e, nameof(PartnerFamilyRow.CompanyItemId))),
        [typeof(PartnerRelativeRow)] = new(e => AuditItems.Of(e, nameof(PartnerRelativeRow.CompanyItemId))),
        [typeof(PartnerGiftRow)] = new(e => AuditItems.Of(e, nameof(PartnerGiftRow.CompanyItemId))),
    };

    public IReadOnlySet<Type> Excluded { get; } = new HashSet<Type> { typeof(AuditEntryRow), typeof(IrlRow), typeof(IrlRunRow), typeof(DvfSaleRow), typeof(DvfLoadRow), typeof(DvfRunRow) };
}
