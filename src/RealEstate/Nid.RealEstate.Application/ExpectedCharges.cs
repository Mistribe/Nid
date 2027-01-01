using System.Globalization;
using Nid.Core.Contracts;
using Nid.RealEstate.Contracts;
using Nid.RealEstate.Domain;
using NodaTime;
using UnambitiousFx.Functional;

namespace Nid.RealEstate.Application;

/// <summary>
/// 5C spec §6.1, over the loans and properties the reader sees in the scope: a loan's instalment with its insurance, a planned cost's
/// occurrences, and the rent of each month a tenancy covers (a credit, one per property and month). An insurance paid apart (a delegated
/// one) is left out of the instalment and expected on its own, the same day, keyed <c>insurance:</c> and the day. An archived item keeps
/// what was due before its archive day, so a past month still matches the bank.
/// </summary>
public sealed class RealEstateExpectedCharges(IVisibleItems visible, IItemRegistry items, IPropertyStore properties, ILoanStore loans, IHouseholdCalendar calendar)
    : IExpectedCharges
{
    /// <summary>Issue #514: the kinds of charge of the loans and properties, each on its page.</summary>
    public static readonly ChargeKind LoanInstalment = new(ChargeKinds.LoanInstalment, CalendarModules.Loans);
    public static readonly ChargeKind LoanInsurance = new(ChargeKinds.LoanInsurance, CalendarModules.Loans);
    public static readonly ChargeKind PropertyCost = new(ChargeKinds.PropertyCost, CalendarModules.Properties);
    public static readonly ChargeKind Rent = new(ChargeKinds.Rent, CalendarModules.Properties);

    private static string Day(LocalDate on) => on.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public async Task<Result<IReadOnlyList<ExpectedCharge>>> ChargesAsync(PersonId reader, VisibilityScope scope, LocalDate from, LocalDate to, CancellationToken ct)
    {
        var ids = await visible.ForAsync(reader, scope, includeArchived: true, ct);
        var owing = await loans.FindManyAsync(ids, ct);
        var found = await properties.FindManyAsync(ids, ct);
        var accesses = await items.FindManyAsync([.. owing.Select(l => l.ItemId), .. found.Select(p => p.ItemId)], ct); // batched reads spec §3
        var zone = await calendar.ZoneAsync(ct);
        var charges = new List<ExpectedCharge>();

        foreach (var loan in owing)
        {
            if (!accesses.TryGetValue(loan.ItemId, out var item))
                continue;
            var terms = LoanReading.Terms(LoanReading.CurrencyOf(item), loan.Contract, loan.Fees, loan.Repayments);
            var apart = loan.Contract.Insurances.Where(i => i.PaidApart).Select(i => i.Insurance).ToList();
            IReadOnlyList<string> hints = loan.Lender is { } lender ? [lender] : [];
            foreach (var row in LoanReading.Schedule(terms, loan).Rows.Where(r => r.DueDate >= from && r.DueDate <= to && Archiving.CountsOn(item, zone, r.DueDate)))
            {
                // The balance before the payment, which a rate on the remaining balance reads.
                var before = row.Balance + row.Principal + (row.EarlyRepayment ?? 0m);
                var separate = Math.Min(row.Insurance, apart.Sum(i => LoanScheduleBuilder.InsuranceDue(i, terms.Principal, row.DueDate, before)));
                if (row.Payment + row.Insurance - separate != 0m)
                    charges.Add(new ExpectedCharge("realestate", loan.ItemId, item.DisplayName, LoanInstalment, Day(row.DueDate), row.DueDate,
                        PropertyFacts.MoneyOf(row.Payment + row.Insurance - separate, terms.Currency), false, 5, hints));
                if (separate != 0m)
                    charges.Add(new ExpectedCharge("realestate", loan.ItemId, item.DisplayName, LoanInsurance, $"insurance:{Day(row.DueDate)}",
                        row.DueDate, PropertyFacts.MoneyOf(separate, terms.Currency), false, 5, []));
            }
        }

        foreach (var stored in found)
        {
            if (!accesses.TryGetValue(stored.ItemId, out var item))
                continue;
            var property = stored.Until(DashboardParts.ArchiveDay(item, zone));
            var currency = LoanReading.CurrencyOf(item);
            foreach (var (id, cost, _) in property.Costs.Where(c => c.Cost.Amount != 0m))
                foreach (var on in PropertyMath.DueBetween(cost, from, to.PlusDays(1)))
                    charges.Add(new ExpectedCharge("realestate", property.ItemId, item.DisplayName, PropertyCost, $"cost:{id:N}:{Day(on)}", on,
                        PropertyFacts.MoneyOf(cost.Amount, currency), false, 5, [cost.Category]));

            // A revised lease is two tenancies in the month it changes: their parts add up to the month's rent.
            for (var month = new LocalDate(from.Year, from.Month, 1); month <= to; month = month.PlusMonths(1))
            {
                var rents = property.Tenancies
                    .Select(t => (t.Tenancy.Label, Rent: PropertyMath.RentIn(t.Tenancy, month)))
                    .Where(r => r.Rent is { Amount: not 0m }).ToList();
                if (rents.Count == 0)
                    continue;
                var due = rents.Min(r => r.Rent!.Value.From);
                if (due >= from && due <= to)
                    charges.Add(new ExpectedCharge("realestate", property.ItemId, item.DisplayName, Rent,
                        $"rent:{month.ToString("yyyy-MM", CultureInfo.InvariantCulture)}", due,
                        PropertyFacts.MoneyOf(rents.Sum(r => r.Rent!.Value.Amount), currency), true, 10, [rents[0].Label]));
            }
        }
        return Result.Success<IReadOnlyList<ExpectedCharge>>(charges);
    }
}
