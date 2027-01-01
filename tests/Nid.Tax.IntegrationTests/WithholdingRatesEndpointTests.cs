using System.Globalization;
using System.Net;
using System.Text.Json;
using Nid.Core.Contracts;
using Nid.Tax.Application;
using Nid.TestSupport;

namespace Nid.Tax.IntegrationTests;

/// <summary>The withholding rates really applied in a year, recorded through the real API.</summary>
public class WithholdingRatesEndpointTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
        => JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement;

    private static async Task<JsonElement> EstimateAsync(NidApp app, int year)
        => JsonDocument.Parse(await app.GetRawAsync(app.AdultA, $"/api/v1/tax?year={year}&scope=household")).RootElement;

    private static Task<HttpResponseMessage> SaveAsync(NidApp app, PersonId actor, int year, object body)
        => app.RawAsync(actor, HttpMethod.Put, $"/api/v1/tax/withholding/{year}?scope=household", body);

    private static decimal Figure(JsonElement withholding, string name) => decimal.Parse(withholding.GetProperty(name).GetString()!, CultureInfo.InvariantCulture);

    private static async Task SalaryAsync(NidApp app)
    {
        var source = await app.NewIncomeSourceAsync("Salaire", app.AdultA);
        (await app.RawAsync(app.AdultA, HttpMethod.Post, $"/api/v1/income/sources/{source.Value}/phases", new
        {
            label = "Salaire", startsOn = "2025-01-01", netAmount = new { amount = "39000", currency = "EUR" },
            every = new { count = 1, unit = "year" }, grossAmount = new { amount = "50000", currency = "EUR" },
        })).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Recorded_rates_move_the_withholding_and_the_balance_of_their_year_only()
    {
        await using var app = await NidApp.StartAsync(fixture);
        await SalaryAsync(app);
        var before = await EstimateAsync(app, 2025);
        Assert.Equal((0, JsonValueKind.Null), (before.GetProperty("appliedRates").GetProperty("changes").GetArrayLength(), before.GetProperty("appliedRates").GetProperty("version").ValueKind));

        var saved = await SaveAsync(app, app.AdultA, 2025, new
        {
            changes = new object[]
            {
                new { fromMonth = 7, origin = "modulation", rates = new Dictionary<Guid, string> { [app.AdultA.Value] = "0" } },
                new { fromMonth = 1, origin = "administration", rates = new Dictionary<Guid, string> { [app.AdultA.Value] = "10.5" } },
            },
        });

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var after = await EstimateAsync(app, 2025);
        Assert.Equal([1, 7], after.GetProperty("appliedRates").GetProperty("changes").EnumerateArray().Select(c => c.GetProperty("fromMonth").GetInt32()));
        Assert.Equal("10.5", after.GetProperty("appliedRates").GetProperty("changes")[0].GetProperty("rates").GetProperty(app.AdultA.Value.ToString()).GetString());
        var (was, now) = (before.GetProperty("result").GetProperty("withholding"), after.GetProperty("result").GetProperty("withholding"));
        Assert.Equal(Math.Round(Figure(was, "income") * 0.105m / 2m, 2, MidpointRounding.AwayFromZero), Figure(now, "annual"));
        Assert.Equal(before.GetProperty("result").GetProperty("incomeTax").GetString(), after.GetProperty("result").GetProperty("incomeTax").GetString());
        Assert.Equal(Figure(was, "balance") + Figure(was, "annual"), Figure(now, "balance") + Figure(now, "annual"));
        // A modulation stops on 31 December: nothing stands in for the next year.
        Assert.Equal(0, (await EstimateAsync(app, 2026)).GetProperty("appliedRates").GetProperty("changes").GetArrayLength());
    }

    [Fact]
    public async Task A_simulation_of_the_same_inputs_keeps_the_balance()
    {
        await using var app = await NidApp.StartAsync(fixture);
        await SalaryAsync(app);
        (await SaveAsync(app, app.AdultA, 2025, new { changes = new[] { new { fromMonth = 3, origin = "modulation", rates = new Dictionary<Guid, string> { [app.AdultA.Value] = "3" } } } })).EnsureSuccessStatusCode();
        var inputs = (await EstimateAsync(app, 2025)).GetProperty("inputs");

        var simulated = await JsonAsync(await app.RawAsync(app.AdultA, HttpMethod.Post, "/api/v1/tax/simulate?scope=household", inputs));

        Assert.Equal("0.00", simulated.GetProperty("differences").GetProperty("balance").GetString());
    }

    [Fact]
    public async Task Rates_saved_from_a_stale_read_conflict()
    {
        await using var app = await NidApp.StartAsync(fixture);
        object Body(string rate, uint? version) => new { changes = new[] { new { fromMonth = 5, origin = "modulation", rates = new Dictionary<Guid, string> { [app.AdultA.Value] = rate } } }, version };
        var first = await SaveAsync(app, app.AdultB, 2025, Body("4", null));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var version = (await JsonAsync(first)).GetProperty("appliedRates").GetProperty("version").GetUInt32();
        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(app, app.AdultB, 2025, Body("5", version))).StatusCode);

        foreach (var stale in new[] { Body("6", null), Body("6", version) })
        {
            var refused = await SaveAsync(app, app.AdultA, 2025, stale);
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.Equal(TaxCodes.WithholdingConflict, (await JsonAsync(refused)).GetProperty("code").GetString());
        }
    }

    [Theory]
    [InlineData(13, "modulation", "5")]
    [InlineData(5, "other", "5")]
    [InlineData(5, "modulation", "61")]
    [InlineData(5, "modulation", "-1")]
    [InlineData(5, "modulation", "abc")]
    public async Task A_change_out_of_bounds_is_refused(int fromMonth, string origin, string rate)
    {
        await using var app = await NidApp.StartAsync(fixture);

        var refused = await SaveAsync(app, app.AdultA, 2025, new { changes = new[] { new { fromMonth, origin, rates = new Dictionary<Guid, string> { [app.AdultA.Value] = rate } } } });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Equal(0, (await EstimateAsync(app, 2025)).GetProperty("appliedRates").GetProperty("changes").GetArrayLength());
    }
}
