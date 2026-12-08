using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Nid.Banking.Application;
using Nid.Banking.Contracts;
using Nid.Core.Contracts;
using Nid.Platform.Contracts;
using Nid.TestSupport;
using NodaTime;
using Npgsql;

namespace Nid.Banking.IntegrationTests;

/// <summary>An income link keyed by its phase (<c>payment:{phase}:{day}</c>) keeps its day only, its rule the family <c>payment</c>.</summary>
public class IncomePaymentKeysMigrationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string Before = "20261130141444_RuleDeclined";

    [Fact]
    public async Task An_income_link_and_its_rule_lose_their_phase()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var app = await BankingApi.StartAsync(fixture);
        await BankingApi.ConnectAsync(app, app.AdultA, "code-a", BankingApi.Account("uid-1", "hash-1", null, "Courant"));
        var account = (await BankingApi.AccountsAsync(app, app.AdultA)).EnumerateArray().Single().GetProperty("id").GetGuid();
        var created = await app.RawAsync(app.AdultA, HttpMethod.Post, "/api/v1/income/sources", new
        {
            displayName = "Salaire Alice", kind = "salary", currency = "EUR", visibility = "private",
            owners = new[] { new { personId = app.AdultA.Value, shareBp = 10_000 } },
            phases = new[] { new { label = "CDI", startsOn = "2026-01-27", endsOn = (string?)null, netAmount = new { amount = "2000", currency = "EUR" }, every = new { count = 1, unit = "month" } } },
        });
        created.EnsureSuccessStatusCode();
        var source = (await BankingApi.JsonAsync(created)).GetProperty("id").GetGuid();
        Guid line;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<IActorAccessor>().Current = Actor.System;
            var store = scope.ServiceProvider.GetRequiredService<ITransactionStore>();
            await store.AddAsync(account, [new NewBankTransaction("a", new LocalDate(2026, 9, 28), null, 2000m, Currency.Eur, "VIR SEPA ACME SALAIRE", null, null, "api")], ct);
            line = (await store.ListAsync([account], null, null, 0, 10, ct)).Single().Id;
        }
        (await app.RawAsync(app.AdultA, HttpMethod.Post, $"{BankingApi.Root}/transactions/{line}/link",
            new { module = "income", itemId = source, key = "payment:2026-09-27" })).EnsureSuccessStatusCode();
        var phase = Guid.NewGuid();
        // As the previous image stored them; a subscription's key is left alone.
        await ExecuteAsync(app.ConnectionString, $"""
            update banking.link set target_key = 'payment:{phase}:2026-09-27' where transaction_id = '{line}';
            update banking.rule set target_charge = 'payment:{phase}' where target_module = 'income';
            """, ct);

        await using (var banking = PostgresFixture.NewBankingContext(app.ConnectionString))
        {
            await banking.GetService<IMigrator>().MigrateAsync(Before, ct);
            await banking.GetService<IMigrator>().MigrateAsync(null, ct);
        }

        Assert.Equal("payment:2026-09-27", await ScalarAsync(app.ConnectionString, $"select target_key from banking.link where transaction_id = '{line}'", ct));
        Assert.Equal("payment", await ScalarAsync(app.ConnectionString, "select target_charge from banking.rule where target_module = 'income'", ct));
    }

    private static async Task ExecuteAsync(string connectionString, string sql, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task<string?> ScalarAsync(string connectionString, string sql, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (string?)await command.ExecuteScalarAsync(ct);
    }
}
