using Nid.Core.Contracts;
using Nid.RealEstate.Contracts;
using Nid.RealEstate.Domain;
using NodaTime;

namespace Nid.RealEstate.Tests;

/// <summary>SCI spec, « Partners » and « Statement »: each refusal at the body's field.</summary>
public class CompanyRulesTests
{
    private static readonly LocalDate Today = new(2026, 12, 31);
    private static readonly CompanyPartner Alice = new(Guid.NewGuid(), new PersonId(Guid.NewGuid()), null, 400);
    private static readonly CompanyPartner Paul = new(Guid.NewGuid(), null, "Paul", 200);

    private static CompanyStatement Sound() => new(Guid.NewGuid(), Today, 300_000m, 100_000m, new Dictionary<Guid, decimal> { [Alice.Id] = 10_000m }, null);

    private static CompanyStatement Owing(Guid partner, decimal amount) => Sound() with { Owed = new Dictionary<Guid, decimal> { [partner] = amount } };

    [Fact]
    public void A_sound_company_passes()
    {
        Assert.Null(CompanyRules.Partners([Alice, Paul]));
        Assert.Null(CompanyRules.Statement(Sound(), [Alice, Paul], Today));
        Assert.Null(CompanyRules.Statement(Sound() with { LoanBalance = 0m, Owed = new Dictionary<Guid, decimal>() }, [Alice, Paul], Today));
    }

    [Fact]
    public void Each_partner_refusal_names_its_field()
    {
        var cases = new (string Why, CompanyPartner[] Partners, string Field)[]
        {
            ("nobody", [], "partners"),
            ("nobody of the household", [Paul], "partners"),
            ("the same person twice", [Alice, Alice with { Id = Guid.NewGuid() }], "partners"),
            ("the same id twice", [Alice, Paul with { Id = Alice.Id }], "partners"),
            ("no share", [Alice, Paul with { Shares = 0 }], "partners[1].shares"),
            ("a blank name", [Alice, Paul, Paul with { Id = Guid.NewGuid(), Name = " " }], "partners[2].name"),
            ("a person and a name", [Alice with { Name = "Alice" }], "partners[0].name"),
        };
        foreach (var (why, partners, field) in cases)
            Refused(why, CompanyRules.Partners(partners), field);
    }

    [Fact]
    public void Each_statement_refusal_names_its_field()
    {
        var cases = new (string Why, CompanyStatement Statement, string Field)[]
        {
            ("tomorrow", Sound() with { AsOf = Today.PlusDays(1) }, "asOf"),
            ("a house worth nothing", Sound() with { HouseValue = 0m }, "houseValue"),
            ("a third decimal", Sound() with { HouseValue = 1.005m }, "houseValue"),
            ("a negative loan", Sound() with { LoanBalance = -1m }, "loanBalance"),
            ("a negative sum owed", Owing(Alice.Id, -1m), "owed"),
            ("a sum owed to a stranger", Owing(Guid.NewGuid(), 1m), "owed"),
        };
        foreach (var (why, statement, field) in cases)
            Refused(why, CompanyRules.Statement(statement, [Alice, Paul], Today), field);
    }

    private static void Refused(string why, UnambitiousFx.Functional.Failures.Failure? failure, string field)
    {
        Assert.True(failure is not null, why);
        Assert.Equal(CompanyCodes.InvalidField, failure!.Code);
        Assert.Equal(field, failure.Metadata!["field"]);
    }
}
