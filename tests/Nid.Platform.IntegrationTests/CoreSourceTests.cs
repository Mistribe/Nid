using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Nid.Core.Contracts;
using Nid.Platform.Contracts;
using Nid.TestSupport;
using NodaTime;
using UnambitiousFx.Functional;
using UnambitiousFx.Functional.Failures;

namespace Nid.Platform.IntegrationTests;

/// <summary>Notifications design §2.3: the core source says what the dashboard already says about a missing rate and the month's routine (today: 2025-10-15).</summary>
public class CoreSourceTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static async Task ValueAsync(NidApp app, PersonId writer, ItemId envelope, string asOf, string amount, string currency = "EUR")
        => Assert.Equal(HttpStatusCode.Created, (await app.RawAsync(writer, HttpMethod.Post,
            $"/api/v1/investments/envelopes/{envelope.Value}/valuations",
            new { asOf, amount = new { amount, currency }, note = (string?)null })).StatusCode);

    private static async Task<IReadOnlyList<Signal>> SignalsAsync(NidApp app, PersonId reader, int days = 90)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var source = scope.ServiceProvider.GetServices<INotificationSource>().Single(s => s.Name == "core");
        scope.ServiceProvider.GetRequiredService<IActorAccessor>().Current = Actor.Notifier(reader); // as the evaluation does
        var today = NidApp.GoldenCaseToday;
        var result = await source.SignalsAsync(reader, today, today.PlusDays(days), CancellationToken.None);
        Assert.True(result.TryGetValue(out var signals), result.TryGetFailure(out var f) ? f!.Message : "");
        return signals!;
    }

    [Fact]
    public async Task A_stale_value_makes_the_routine_due_for_the_month()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var stale = await app.NewEnvelopeAsync("Livret ancien", app.AdultA, Visibility.Shared);
        await ValueAsync(app, app.AdultA, stale, "2025-07-01", "10.00"); // monthly cadence: stale today
        var dashboard = JsonDocument.Parse(await app.GetRawAsync(app.AdultA, "/api/v1/dashboard?scope=me")).RootElement;
        Assert.Contains(dashboard.GetProperty("todo").EnumerateArray(), t => t.GetProperty("kind").GetString() == "stale_value");

        var signal = Assert.Single(await SignalsAsync(app, app.AdultA));

        Assert.Equal("core.routine_due", signal.Kind);
        Assert.Equal("core.routine_due:2025-10", signal.Key);
        Assert.Empty(signal.ItemIds);
        Assert.Null(signal.DueOn);
        Assert.Empty(signal.Params);
    }

    [Fact]
    public async Task A_stale_SCI_is_not_the_routine_s()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var created = await app.RawAsync(app.AdultA, HttpMethod.Post, "/api/v1/realestate/companies", new
        {
            name = "SCI Les Tilleuls", houseLabel = "Maison", visibility = "shared",
            partners = new object[] { new { id = Guid.NewGuid(), personId = app.AdultA.Value, shares = 100 } },
            statement = new { asOf = "2024-01-01", houseValue = "300000", loanBalance = "0", owed = Array.Empty<object>() },
        });
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var dashboard = JsonDocument.Parse(await app.GetRawAsync(app.AdultA, "/api/v1/dashboard?scope=me")).RootElement;
        Assert.Contains(dashboard.GetProperty("todo").EnumerateArray(), t => t.GetProperty("module").GetString() == "companies");

        Assert.Empty(await SignalsAsync(app, app.AdultA));
    }

    [Fact]
    public async Task A_stale_other_asset_is_not_the_routine_s()
    {
        await using var app = await NidApp.StartAsync(fixture);
        // An old purchase price alone is a value to update (#778).
        var created = await app.RawAsync(app.AdultA, HttpMethod.Post, "/api/v1/assets", new
        {
            name = "Tableau", kind = "art", purchasePrice = "8000", purchasedOn = "2020-03-01", visibility = "shared",
            owners = new[] { new { personId = app.AdultA.Value, shareBp = 10_000 } },
        });
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var dashboard = JsonDocument.Parse(await app.GetRawAsync(app.AdultA, "/api/v1/dashboard?scope=me")).RootElement;
        Assert.Contains(dashboard.GetProperty("todo").EnumerateArray(),
            t => (t.GetProperty("kind").GetString(), t.GetProperty("module").GetString()) == ("stale_value", "assets"));

        Assert.Empty(await SignalsAsync(app, app.AdultA));
    }

    [Fact]
    public async Task An_envelope_without_value_counts_too()
    {
        await using var app = await NidApp.StartAsync(fixture);
        await app.NewEnvelopeAsync("Livret vide", app.AdultA, Visibility.Shared);

        Assert.Equal("core.routine_due:2025-10", Assert.Single(await SignalsAsync(app, app.AdultA)).Key);
    }

    [Fact]
    public async Task Nothing_to_update_gives_no_signal()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var fresh = await app.NewEnvelopeAsync("Livret à jour", app.AdultA, Visibility.Shared);
        await ValueAsync(app, app.AdultA, fresh, "2025-10-01", "10.00");

        Assert.Empty(await SignalsAsync(app, app.AdultA));
    }

    [Fact]
    public async Task A_value_that_moved_since_last_month_is_the_months_change_without_amount()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var livret = await app.NewEnvelopeAsync("Livret", app.AdultA, Visibility.Shared);
        await ValueAsync(app, app.AdultA, livret, "2025-09-01", "100.00");
        await ValueAsync(app, app.AdultA, livret, "2025-10-01", "90.00");

        var signal = Assert.Single(await SignalsAsync(app, app.AdultA));

        Assert.Equal(("core.month_changes", "core.month_changes:2025-10"), (signal.Kind, signal.Key));
        Assert.Empty(signal.ItemIds);
        Assert.Equal(new KeyValuePair<string, string>("net_worth", "down|investments.value-"), Assert.Single(signal.Params));
    }

    [Fact]
    public async Task A_holding_in_a_currency_without_rate_is_a_missing_rate()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var dollars = await app.NewEnvelopeAsync("Dollars", app.AdultA, Visibility.Shared, "USD");
        await ValueAsync(app, app.AdultA, dollars, "2025-10-01", "100.00", "USD"); // the test database holds no rate

        var signal = Assert.Single(await SignalsAsync(app, app.AdultA));

        Assert.Equal("core.fx_rate_missing", signal.Kind);
        Assert.Equal("core.fx_rate_missing:USD", signal.Key);
        Assert.Empty(signal.ItemIds);
        Assert.Equal(new KeyValuePair<string, string>("currency", "USD"), Assert.Single(signal.Params));
    }

    [Fact]
    public async Task Another_adults_private_stale_envelope_gives_nothing()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var secret = await app.NewEnvelopeAsync("Secret", app.AdultB, Visibility.Private);
        await ValueAsync(app, app.AdultB, secret, "2025-07-01", "10.00");

        Assert.Empty(await SignalsAsync(app, app.AdultA));
        Assert.Equal("core.routine_due:2025-10", Assert.Single(await SignalsAsync(app, app.AdultB)).Key);
    }

    /// <summary>
    /// A net worth part whose history is <paramref name="history"/>, counting its reads; nothing on the dashboard. <paramref name="saved"/>:
    /// the euros contributed from a date to today, none when not given.
    /// </summary>
    private sealed class FakeHistory(
        Func<IReadOnlyList<LocalDate>, Result<IReadOnlyList<NetWorthPoint>>> history, Action read, Func<LocalDate, decimal>? saved = null) : INetWorthContribution
    {
        public Task<Result<NetWorthPart>> NetWorthAsync(PersonId reader, VisibilityScope scope, LocalDate today, CancellationToken ct)
            => Task.FromResult(Result.Success(new NetWorthPart(0, 0, 0, null, new Dictionary<Currency, decimal>(), new Dictionary<Currency, decimal>(),
                new Dictionary<Currency, decimal>(), new Dictionary<Currency, decimal>(), [], 0)));
        public Task<Result<IReadOnlyList<NetWorthPoint>>> NetWorthHistoryAsync(PersonId reader, VisibilityScope scope, IReadOnlyList<LocalDate> dates, CancellationToken ct)
        {
            read();
            return Task.FromResult(history(dates));
        }
        public Task<Result<IReadOnlyDictionary<Currency, decimal>>> NetContributionsAsync(PersonId reader, VisibilityScope scope, LocalDate from, LocalDate to, CancellationToken ct)
            => Task.FromResult(Result.Success<IReadOnlyDictionary<Currency, decimal>>(saved is null
                ? new Dictionary<Currency, decimal>()
                : new Dictionary<Currency, decimal> { [Currency.Eur] = saved(from) }));
    }

    [Fact]
    public async Task A_failing_months_change_drops_only_that_signal()
    {
        await using var app = await NidApp.StartAsync(fixture, s => s.AddScoped<INetWorthContribution>(_ => new FakeHistory(
            _ => Result.Failure<IReadOnlyList<NetWorthPoint>>(new Failure("test.broken", "History unreadable.", null)), () => { })));
        await app.NewEnvelopeAsync("Livret vide", app.AdultA, Visibility.Shared);

        Assert.Equal("core.routine_due:2025-10", Assert.Single(await SignalsAsync(app, app.AdultA)).Key);
    }

    [Fact]
    public async Task The_months_change_is_compared_once_a_month()
    {
        var reads = 0;
        await using var app = await NidApp.StartAsync(fixture, s => s.AddScoped<INetWorthContribution>(_ => new FakeHistory(
            dates => Result.Success<IReadOnlyList<NetWorthPoint>>(dates.Select((d, i) => new NetWorthPoint(
                d, new Dictionary<Currency, decimal> { [Currency.Eur] = 100m - i }, new Dictionary<Currency, decimal>(), 1)).ToList()),
            () => reads++)));

        var first = Assert.Single(await SignalsAsync(app, app.AdultA));
        var second = Assert.Single(await SignalsAsync(app, app.AdultA));

        Assert.Equal(("core.month_changes:2025-10", "core.month_changes:2025-10"), (first.Key, second.Key));
        Assert.Equal(first.Params, second.Params);
        Assert.Equal(1, reads);
    }

    private static async Task<Guid> TokenAsync(NidApp app, PersonId owner, int days)
    {
        var response = await app.RawAsync(owner, HttpMethod.Post, "/api/v1/core/me/tokens", new { name = "ci", preset = "read", expiresInDays = days });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("token").GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task A_token_expiring_soon_is_the_holders_action_signal()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var soon = await TokenAsync(app, app.AdultB, 5);
        await TokenAsync(app, app.AdultB, 30); // beyond the lead

        var signal = Assert.Single(await SignalsAsync(app, app.AdultB, days: 7)); // the lead the evaluation applies

        Assert.Equal("core.token_expiring", signal.Kind);
        Assert.Equal($"core.token_expiring:{soon}:2025-10-20", signal.Key);
        Assert.Equal(new LocalDate(2025, 10, 20), signal.DueOn);
        Assert.Empty(signal.ItemIds);
        Assert.Empty(await SignalsAsync(app, app.AdultA)); // Alice sees nothing of Bob's tokens
    }

    private sealed class FixedClock(Instant now) : IClock
    {
        public Instant GetCurrentInstant() => now;
    }

    [Fact]
    public async Task A_token_expiry_is_dated_on_the_households_clock()
    {
        // 23:30 UTC is 01:30 the next day in Paris (UTC+2 until 2025-10-26), the household's zone.
        await using var app = await NidApp.StartAsync(fixture, s => s.AddSingleton<IClock>(new FixedClock(Instant.FromUtc(2025, 10, 14, 23, 30))));
        var token = await TokenAsync(app, app.AdultB, 5); // expires 2025-10-19 23:30 UTC

        var signal = Assert.Single(await SignalsAsync(app, app.AdultB, days: 7));

        Assert.Equal($"core.token_expiring:{token}:2025-10-20", signal.Key);
        Assert.Equal(new LocalDate(2025, 10, 20), signal.DueOn);
    }

    [Fact]
    public async Task A_revoked_token_is_no_signal()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var token = await TokenAsync(app, app.AdultB, 5);
        Assert.True((await app.RawAsync(app.AdultB, HttpMethod.Delete, $"/api/v1/core/me/tokens/{token}")).IsSuccessStatusCode);

        Assert.Empty(await SignalsAsync(app, app.AdultB));
    }

    [Fact]
    public async Task The_kinds_are_declared()
    {
        await using var app = await NidApp.StartAsync(fixture);
        await using var scope = app.Services.CreateAsyncScope();
        var source = scope.ServiceProvider.GetServices<INotificationSource>().Single(s => s.Name == "core");

        Assert.Equal(
        [
            new NotificationKind("core.fx_rate_missing", "finding", NotificationLevel.Info, "core", null),
            new NotificationKind("core.routine_due", "finding", NotificationLevel.Action, "core", null),
            new NotificationKind("core.token_expiring", "security", NotificationLevel.Action, "core", 7),
            new NotificationKind("core.month_changes", "finding", NotificationLevel.Info, "core", null),
            new NotificationKind("tax.filing_deadline", "due_date", NotificationLevel.Action, "tax", 14),
            new NotificationKind("tax.new_rate", "due_date", NotificationLevel.Info, "tax", 7),
            new NotificationKind("tax.balance_due", "due_date", NotificationLevel.Info, "tax", 7),
            new NotificationKind("core.net_worth_milestone", "finding", NotificationLevel.Info, "core", null, new SignalThreshold(50_000m, 1_000m, 10_000_000m, "eur")),
            new NotificationKind("core.savings_pace", "finding", NotificationLevel.Info, "core", null, new SignalThreshold(30m, 5m, 95m, "pct")),
        ], source.Kinds.Select(k => k with { Template = null, Personal = false })); // the copy: NotificationCopyTests
    }

    [Fact]
    public async Task A_step_crossed_since_the_month_end_is_a_milestone_once_turned_on()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var livret = await app.NewEnvelopeAsync("Livret", app.AdultA, Visibility.Shared);
        await ValueAsync(app, app.AdultA, livret, "2025-09-01", "40000.00");
        await ValueAsync(app, app.AdultA, livret, "2025-10-01", "62000.00");
        Assert.DoesNotContain(await SignalsAsync(app, app.AdultA), s => s.Kind == "core.net_worth_milestone"); // off by default

        var (_, failure) = await app.InvokeAsync(app.AdultA, new Nid.Platform.Notifications.SaveNotificationPreferencesCommand(
            false, Nid.Platform.Notifications.ActionMode.Immediate, Nid.Platform.Notifications.InfoMode.Digest, Nid.Platform.Notifications.DigestFrequency.Weekly, 1,
            new Dictionary<string, int>(), new Dictionary<string, decimal> { ["core.net_worth_milestone"] = 50_000m }, 0), TestContext.Current.CancellationToken);
        Assert.Null(failure);

        var signal = Assert.Single(await SignalsAsync(app, app.AdultA), s => s.Kind == "core.net_worth_milestone");
        Assert.Equal("core.net_worth_milestone:50000", signal.Key);
        Assert.Empty(signal.ItemIds);
        Assert.Equal(("62000.00", "50000"), (signal.Params["net_worth_amount"], signal.Params["step_amount"]));
    }

    [Fact]
    public async Task A_slower_savings_pace_is_raised_once_a_month_once_turned_on()
    {
        // 12 000 over the year, 1 500 over the last 3 months: 500 a month against 1 000.
        await using var app = await NidApp.StartAsync(fixture, s => s.AddScoped<INetWorthContribution>(_ => new FakeHistory(
            dates => Result.Success<IReadOnlyList<NetWorthPoint>>(dates.Select(d => new NetWorthPoint(
                d, new Dictionary<Currency, decimal>(), new Dictionary<Currency, decimal>(), 0)).ToList()), () => { }, from => from < new LocalDate(2025, 6, 1) ? 12_000m : 1_500m)));
        Assert.DoesNotContain(await SignalsAsync(app, app.AdultA), s => s.Kind == "core.savings_pace"); // off by default

        var (_, failure) = await app.InvokeAsync(app.AdultA, new Nid.Platform.Notifications.SaveNotificationPreferencesCommand(
            false, Nid.Platform.Notifications.ActionMode.Immediate, Nid.Platform.Notifications.InfoMode.Digest, Nid.Platform.Notifications.DigestFrequency.Weekly, 1,
            new Dictionary<string, int>(), new Dictionary<string, decimal> { ["core.savings_pace"] = 30m }, 0), TestContext.Current.CancellationToken);
        Assert.Null(failure);

        var signal = Assert.Single(await SignalsAsync(app, app.AdultA), s => s.Kind == "core.savings_pace");
        Assert.Equal("core.savings_pace:2025-10", signal.Key);
        Assert.Equal(("500", "1000", "EUR"), (signal.Params["recent_amount"], signal.Params["average_amount"], signal.Params["currency"]));
    }
}
