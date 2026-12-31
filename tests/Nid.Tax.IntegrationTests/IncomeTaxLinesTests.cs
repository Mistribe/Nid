using System.Text.Json;
using Nid.Core.Contracts;
using Nid.Tax.Contracts;
using Nid.Platform.Contracts;
using Nid.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Nid.Income.Application;

namespace Nid.Tax.IntegrationTests;

/// <summary>Tax-per spec §3.3: the lines the Income module gives the estimate for the payslip's figures.</summary>
public class IncomeTaxLinesTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static object Money(string amount) => new { amount, currency = "EUR" };

    private static async Task PhaseAsync(NidApp app, PersonId owner, ItemId source, string label, string startsOn, string net, string? gross, string? taxable)
        => (await app.RawAsync(owner, HttpMethod.Post, $"/api/v1/income/sources/{source.Value}/phases", new
        {
            label, startsOn, netAmount = Money(net), every = new { count = 1, unit = "month" }, maxCycles = 1,
            grossAmount = gross is null ? null : Money(gross), taxableAmount = taxable is null ? null : Money(taxable),
        })).EnsureSuccessStatusCode();

    private static async Task OneOffAsync(NidApp app, PersonId owner, ItemId source, string on, string amount, string? taxable, string note)
        => await Ok(await app.RawAsync(owner, HttpMethod.Post, $"/api/v1/income/sources/{source.Value}/one-offs", new
        {
            occurredOn = on, amount = Money(amount), note, taxableAmount = taxable is null ? null : Money(taxable),
        }));

    private static async Task Ok(HttpResponseMessage response)
        => Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());

    private static async Task<IReadOnlyList<TaxLine>> LinesAsync(NidApp app, PersonId reader, VisibilityScope scope)
    {
        await using var s = app.Services.CreateAsyncScope();
        s.ServiceProvider.GetRequiredService<IActorAccessor>().Current = Actor.Browser(reader, false);
        var lines = await s.ServiceProvider.GetServices<ITaxContribution>().OfType<IncomeSourcesTax>().Single()
            .TaxLinesAsync(reader, scope, 2025, new NodaTime.LocalDate(2025, 12, 31), default);
        Assert.True(lines.TryGetValue(out var value));
        return value!;
    }

    private static decimal Sum(IEnumerable<TaxLine> lines, string code) => lines.Where(l => l.Code == code).Sum(l => l.Amount);

    [Fact]
    public async Task Each_payment_goes_to_the_line_of_what_it_holds()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var source = await app.NewIncomeSourceAsync("Salaire A", app.AdultA);
        await PhaseAsync(app, app.AdultA, source, "Complet", "2025-01-31", "3200", "5000", "4000");
        await PhaseAsync(app, app.AdultA, source, "Brut", "2025-02-28", "3900", "5000", null);
        await PhaseAsync(app, app.AdultA, source, "Net", "2025-03-31", "3000", null, null);
        await OneOffAsync(app, app.AdultA, source, "2025-04-15", "1500", "1200", "Prime");

        var lines = await LinesAsync(app, app.AdultA, VisibilityScope.Me);

        Assert.Equal(5200m, Sum(lines, TaxLineCodes.SalaryTaxable));
        Assert.Equal(5000m, Sum(lines, TaxLineCodes.SalaryGross));
        Assert.Equal(3000m, Sum(lines, TaxLineCodes.SalaryNet));
        Assert.Equal(0m, Sum(lines, TaxLineCodes.SalaryOneOff));
        Assert.Equal(5000m, Sum(lines, TaxLineCodes.SalaryRateGross));
        Assert.Equal(4000m, Sum(lines, TaxLineCodes.SalaryRateTaxable));
        var details = lines.Where(l => l.Code == TaxLineCodes.SalaryDetail).OrderBy(l => l.On).ToList();
        Assert.Equal(
            [("2025-01-31", "entered", 4000m), ("2025-02-28", "gross", 5000m), ("2025-03-31", "net", 3000m), ("2025-04-15", "entered", 1200m)],
            details.Select(d => (d.On!.Value.ToString("yyyy-MM-dd", null), d.Category!, d.Amount)).ToArray());
        Assert.Equal("Prime", details[3].Note);
        Assert.Equal("Complet", details[0].Note);
        Assert.All(details, d => Assert.Equal(app.AdultA, d.Person));
    }

    [Fact]
    public async Task A_pension_and_alimony_received_go_to_a_line_each()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var pension = await app.NewIncomeSourceAsync("Retraite A", app.AdultA, kind: "pension");
        await PhaseAsync(app, app.AdultA, pension, "Avec imposable", "2025-01-31", "1900", null, "2000");
        await PhaseAsync(app, app.AdultA, pension, "Net seul", "2025-02-28", "1900", null, null);
        var alimony = await app.NewIncomeSourceAsync("Pension alimentaire", app.AdultA, kind: "alimony");
        await PhaseAsync(app, app.AdultA, alimony, "Mensuelle", "2025-01-31", "300", null, null);

        var lines = await LinesAsync(app, app.AdultA, VisibilityScope.Me);

        // The net taxable where entered, else the net paid.
        Assert.Equal(2000m + 1900m, Sum(lines, TaxLineCodes.Pension));
        Assert.Equal(300m, Sum(lines, TaxLineCodes.AlimonyReceived));
        Assert.All(lines.Where(l => l.Code is TaxLineCodes.Pension or TaxLineCodes.AlimonyReceived), l => Assert.Equal(app.AdultA, l.Person));
        Assert.DoesNotContain(lines, l => l.Code == TaxLineCodes.Unsupported);
    }

    [Theory]
    [InlineData("12000", "3000.00", true)] // no tax in 2025: the 2025 allowance still applies
    [InlineData("60000", "1000.00", false)]
    public async Task The_2026_retirement_allowance_reads_the_2025_tax(string pension2025, string allowance, bool waived)
    {
        await using var app = await NidApp.StartAsync(fixture);
        var pension = await app.NewIncomeSourceAsync("Retraite A", app.AdultA, kind: "pension");
        await PhaseAsync(app, app.AdultA, pension, "Avant", "2025-01-31", pension2025, null, pension2025);
        await PhaseAsync(app, app.AdultA, pension, "Après", "2026-01-31", "30000", null, "30000");

        var response = await app.RawAsync(app.AdultA, HttpMethod.Get, "/api/v1/tax?year=2026&scope=household");
        await Ok(response);
        var estimate = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement;

        Assert.Equal(waived, estimate.GetProperty("inputs").GetProperty("retirementCapWaived").GetBoolean());
        Assert.Contains(estimate.GetProperty("result").GetProperty("declarants").EnumerateArray(),
            d => d.GetProperty("pensions").GetString() == "30000.00" && d.GetProperty("pensionAllowance").GetString() == allowance);
    }

    [Fact]
    public async Task Salary_detail_of_the_other_adults_private_source_stays_out()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var theirs = await app.NewIncomeSourceAsync("Salaire B", app.AdultB, visibility: "private");
        await PhaseAsync(app, app.AdultB, theirs, "Complet", "2025-01-31", "3200", "5000", "4000");

        foreach (var scope in new[] { VisibilityScope.Me, VisibilityScope.Household })
        {
            var lines = await LinesAsync(app, app.AdultA, scope);
            Assert.DoesNotContain(lines, l => l.Code is TaxLineCodes.SalaryDetail or TaxLineCodes.SalaryTaxable or TaxLineCodes.SalaryRateGross);
        }
        Assert.Contains(await LinesAsync(app, app.AdultB, VisibilityScope.Me), l => l.Code == TaxLineCodes.SalaryTaxable);
    }
}
