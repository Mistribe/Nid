using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Nid.Core.Contracts;
using Nid.Platform.Contracts;
using Nid.TestSupport;
using static Nid.TestSupport.CompanyApi;

namespace Nid.Core.IntegrationTests.Dashboard;

/// <summary>Succession spec, « Other assets »: a person's own part of each item the reader sees, in euros.</summary>
public class PersonHoldingsTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static async Task<IReadOnlyList<PersonHolding>> OfAsync(NidApp app, PersonId reader, PersonId person)
    {
        await using var scope = app.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IActorAccessor>().Current = Actor.Browser(reader);
        var read = await scope.ServiceProvider.GetRequiredService<IPersonHoldings>()
            .ForAsync(reader, person, NidApp.GoldenCaseToday, TestContext.Current.CancellationToken);
        Assert.True(read.TryGetValue(out var holdings));
        return holdings!;
    }

    private static async Task ValuedAsync(NidApp app, ItemId envelope, PersonId actor, string amount, string currency = "EUR")
        => (await app.RawAsync(actor, HttpMethod.Post, $"/api/v1/investments/envelopes/{envelope.Value}/valuations",
            new { asOf = "2025-10-01", amount = new { amount, currency } })).EnsureSuccessStatusCode();

    private static decimal?[] Amounts(IReadOnlyList<PersonHolding> holdings) => holdings.Select(h => h.Amount).Order().ToArray();

    [Fact]
    public async Task Each_item_counts_for_the_persons_own_part()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var savings = await app.NewEnvelopeAsync("Livret", Visibility.Shared, (app.AdultA, 2_500), (app.AdultB, 7_500));
        await ValuedAsync(app, savings, app.AdultA, "1000.00");
        await app.NewLoanAsync("Prêt", Visibility.Shared, (app.AdultA, 5_000), (app.AdultB, 5_000));
        var company = await NewCompanyAsync(app, Tilleuls(app));

        var alice = await OfAsync(app, app.AdultB, app.AdultA);

        Assert.Equal(250m, alice.Single(h => h.Item == savings).Amount);
        Assert.Equal(86_000m, alice.Single(h => h.Item.Value == company).Amount); // her own total, not her basis points of 162 000
        Assert.True(alice.Single(h => h.Module == "loans").Amount < 0m);
        Assert.Empty(await OfAsync(app, app.AdultA, app.Dependent));
    }

    [Fact]
    public async Task Life_insurance_and_retirement_savings_say_so_and_a_missing_value_is_not_zero()
    {
        await using var app = await NidApp.StartAsync(fixture);
        await app.NewEnvelopeAsync("Assurance vie", app.AdultA, Visibility.Shared, kind: "life_insurance");
        await app.NewEnvelopeAsync("PER", app.AdultA, Visibility.Shared, kind: "per");
        var dollars = await app.NewEnvelopeAsync("Dollars", app.AdultA, Visibility.Shared, "USD");
        await ValuedAsync(app, dollars, app.AdultA, "1000.00", "USD"); // no rate in the test database

        var holdings = (await OfAsync(app, app.AdultA, app.AdultA)).ToDictionary(h => h.Name);

        Assert.Equal((null, true, false), (holdings["Assurance vie"].Amount, holdings["Assurance vie"].LifeInsurance, holdings["Assurance vie"].Retirement));
        Assert.Equal((null, false, true), (holdings["PER"].Amount, holdings["PER"].LifeInsurance, holdings["PER"].Retirement));
        Assert.Null(holdings["Dollars"].Amount);
    }

    [Fact]
    public async Task Another_adults_private_item_is_only_in_their_own_reading()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var hidden = await app.NewEnvelopeAsync("Livret de Bob", app.AdultB, Visibility.Private);
        await ValuedAsync(app, hidden, app.AdultB, "500.00");

        Assert.Equal([500m], Amounts(await OfAsync(app, app.AdultB, app.AdultB)));
        Assert.Empty(await OfAsync(app, app.AdultA, app.AdultB));
    }
}
