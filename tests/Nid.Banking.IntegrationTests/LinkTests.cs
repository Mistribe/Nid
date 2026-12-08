using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Nid.Banking.Application;
using Nid.Banking.Contracts;
using Nid.Core.Contracts;
using Nid.Platform.Contracts;
using Nid.TestSupport;
using NodaTime;
using static Nid.TestSupport.ProposalKindHelpers;

namespace Nid.Banking.IntegrationTests;

/// <summary>5C spec §6.2, D20: a line linked to the charge it pays, through `banking.link_transaction`, with its rule and its follow-up.</summary>
public class LinkTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly LocalDate Today = new(2026, 10, 29);

    private sealed class FixedClock : IClock
    {
        public Instant GetCurrentInstant() => Today.At(new LocalTime(10, 0)).InUtc().ToInstant();
    }

    private static LocalDate D(int month, int day) => new(2026, month, day);

    /// <summary>A host on <see cref="Today"/>, and A's « Courant A » account.</summary>
    private static async Task<(NidApp App, Guid Account)> StartAsync(PostgresFixture fixture)
    {
        var app = await BankingApi.StartAsync(fixture, overrides: s => s.AddSingleton<IClock>(new FixedClock()));
        await BankingApi.ConnectAsync(app, app.AdultA, "code-a", BankingApi.Account("uid-1", "hash-1", null, "Courant A"));
        return (app, Assert.Single((await BankingApi.AccountsAsync(app, app.AdultA)).EnumerateArray()).GetProperty("id").GetGuid());
    }

    private static async Task<Guid> AddAsync(NidApp app, Guid account, string reference, LocalDate on, decimal amount, string label = "PRLV SEPA NETFLIX 123")
    {
        await using var scope = app.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IActorAccessor>().Current = Actor.System;
        var store = scope.ServiceProvider.GetRequiredService<ITransactionStore>();
        await store.AddAsync(account, [new NewBankTransaction(reference, on, null, amount, Currency.Eur, label, null, null, "api")], default);
        return (await store.ListAsync([account], null, null, 0, 100, default)).Single(t => t.ProviderRef == reference).Id;
    }

    private static async Task<ItemId> MonthlyAsync(NidApp app, Visibility visibility = Visibility.Shared)
    {
        var id = await app.NewSubscriptionAsync("Netflix", app.AdultA, visibility);
        (await app.RawAsync(app.AdultA, HttpMethod.Post, $"/api/v1/subscriptions/{id.Value}/phases", new
        {
            startsOn = "2026-01-05",
            price = new { amount = "12.99", currency = "EUR" },
            every = new { count = 1, unit = "month" },
            payer = new { type = "household" },
        })).EnsureSuccessStatusCode();
        return id;
    }

    /// <summary>A's property rented 750 + 50 of charges a month since 2025-01-01, private: its only reader reads « Courant A ».</summary>
    private static async Task<Guid> RentedAsync(NidApp app)
    {
        var id = await PropertyApi.NewPropertyAsync(app, PropertyApi.Home(app, visibility: "private"));
        await LoanApi.CreatedAsync(await app.RawAsync(app.AdultA, HttpMethod.Post, $"{PropertyApi.Properties}/{id}/tenancies",
            new { label = "Bail", startsOn = "2025-01-01", rentMonthly = "750", chargesMonthly = "50" }));
        return id;
    }

    private static Task<HttpResponseMessage> ProposeAsync(NidApp app, PersonId person, Guid line, string module, Guid item)
        => app.RawAsync(person, HttpMethod.Post, Proposals, new
        {
            kind = "banking.link_transaction", targetItemId = item, payload = new { transactionId = line, module, itemId = item },
        });

    /// <summary>A proposes the link and approves it.</summary>
    private static async Task LinkAsync(NidApp app, Guid line, string module, Guid item)
    {
        var proposed = await ProposeAsync(app, app.AdultA, line, module, item);
        Assert.True(proposed.StatusCode == HttpStatusCode.Created, await proposed.Content.ReadAsStringAsync());
        var approved = await ApproveAsync(app, await JsonOf(proposed));
        Assert.True(approved.StatusCode == HttpStatusCode.OK, await approved.Content.ReadAsStringAsync());
    }

    private static async Task<BankLink?> LinkOfAsync(NidApp app, Guid line)
    {
        await using var scope = app.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IActorAccessor>().Current = Actor.System;
        return (await scope.ServiceProvider.GetRequiredService<ILinkStore>().ForTransactionsAsync([line], default)).GetValueOrDefault(line);
    }

    private static async Task<JsonElement[]> PendingAsync(NidApp app)
        => [.. (await JsonOf(await app.RawAsync(app.AdultA, HttpMethod.Get, $"{Proposals}?status=pending"))).GetProperty("items").EnumerateArray()];

    [Fact]
    public async Task An_approved_link_creates_the_rule_and_links_the_older_lines()
    {
        var (app, account) = await StartAsync(fixture);
        await using var _ = app;
        var older = await AddAsync(app, account, "a", D(3, 5), -12.99m);
        var line = await AddAsync(app, account, "b", D(4, 5), -12.99m);
        var netflix = await MonthlyAsync(app);

        await LinkAsync(app, line, "subscriptions", netflix.Value);

        await using var scope = app.Services.CreateAsyncScope();
        var rule = Assert.Single(await scope.ServiceProvider.GetRequiredService<IRuleStore>().ByAsync(app.AdultA, TestContext.Current.CancellationToken));
        Assert.Equal(("NETFLIX", account, netflix, ""), (rule.LabelStem, rule.Account, rule.TargetItem, rule.TargetCharge));
        var linked = (await LinkOfAsync(app, line))!;
        Assert.Equal((LinkOutcome.AsExpected, "2026-04-05", $"person:{app.AdultA.Value:D}"), (linked.Outcome, linked.TargetKey, linked.DecidedBy));
        var byRule = (await LinkOfAsync(app, older))!;
        Assert.Equal((LinkOutcome.AsExpected, "2026-03-05", $"rule:{rule.Id:D}", netflix), (byRule.Outcome, byRule.TargetKey, byRule.DecidedBy, byRule.TargetItem));
    }

    private static async Task<JsonElement> LinkedPreviewAsync(NidApp app, JsonElement proposal)
        => (await JsonOf(await app.RawAsync(app.AdultA, HttpMethod.Get, $"{Proposals}/{proposal.GetProperty("id").GetGuid()}"))).GetProperty("preview");

    [Fact]
    public async Task A_proposal_whose_line_a_rule_linked_meanwhile_is_approved_and_changes_nothing()
    {
        // #835: two lines of one label, proposed together; approving the first links the second by its rule.
        var (app, account) = await StartAsync(fixture);
        await using var _ = app;
        var older = await AddAsync(app, account, "a", D(3, 5), -12.99m);
        var line = await AddAsync(app, account, "b", D(4, 5), -12.99m);
        var netflix = await MonthlyAsync(app);
        var waiting = await JsonOf(await ProposeAsync(app, app.AdultA, older, "subscriptions", netflix.Value));
        await LinkAsync(app, line, "subscriptions", netflix.Value);
        var byRule = (await LinkOfAsync(app, older))!;

        var preview = await LinkedPreviewAsync(app, waiting);
        Assert.Equal("-12.99", preview.GetProperty("transaction").GetProperty("amount").GetString());
        Assert.Equal((true, "Netflix"), (preview.GetProperty("linked").GetProperty("same").GetBoolean(), preview.GetProperty("linked").GetProperty("itemName").GetString()));

        var approved = await ApproveAsync(app, waiting);
        Assert.True(approved.StatusCode == HttpStatusCode.OK, await approved.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(byRule, await LinkOfAsync(app, older));
        Assert.Empty(await PendingAsync(app));

        // Submitted, a linked line is still refused.
        await BankingApi.AssertRefusedAsync(await ProposeAsync(app, app.AdultA, older, "subscriptions", netflix.Value), HttpStatusCode.Conflict, BankingCodes.TransactionLinked);
    }

    [Fact]
    public async Task A_proposal_whose_line_was_linked_to_another_charge_is_refused_and_says_so_once()
    {
        var (app, account) = await StartAsync(fixture);
        await using var _ = app;
        var line = await AddAsync(app, account, "a", D(4, 5), -12.99m);
        var netflix = await MonthlyAsync(app);
        var waiting = await JsonOf(await app.RawAsync(app.AdultA, HttpMethod.Post, Proposals, new
        {
            kind = "banking.link_transaction", targetItemId = netflix.Value,
            payload = new { transactionId = line, module = "subscriptions", itemId = netflix.Value, key = "2026-03-05" },
        }));
        (await app.RawAsync(app.AdultA, HttpMethod.Post, $"{BankingApi.Root}/transactions/{line}/link",
            new { module = "subscriptions", itemId = netflix.Value, key = "2026-04-05" })).EnsureSuccessStatusCode();

        Assert.False((await LinkedPreviewAsync(app, waiting)).GetProperty("linked").GetProperty("same").GetBoolean());
        await BankingApi.AssertRefusedAsync(await ApproveAsync(app, waiting), HttpStatusCode.Conflict, BankingCodes.TransactionLinked);
        var still = Assert.Single(await PendingAsync(app));
        await BankingApi.AssertRefusedAsync(await ApproveAsync(app, still), HttpStatusCode.Conflict, BankingCodes.TransactionLinked);

        Assert.Equal(1, Assert.Single(await PendingAsync(app)).GetProperty("warnings").GetArrayLength());
        Assert.Equal("2026-04-05", (await LinkOfAsync(app, line))!.TargetKey);
    }

    [Fact]
    public async Task The_rule_keeps_the_contract_number_and_leaves_another_contract_unlinked()
    {
        // #826: one creditor, two contracts, the same wording; only the contract number tells them apart.
        var (app, account) = await StartAsync(fixture);
        await using var _ = app;
        var older = await AddAsync(app, account, "a", D(3, 5), -12.99m, "PRLV SEPA ACME 111111A DU 05/03/26");
        var line = await AddAsync(app, account, "b", D(4, 5), -12.99m, "PRLV SEPA ACME 111111A DU 05/04/26");
        var otherOlder = await AddAsync(app, account, "c", D(3, 5), -40.00m, "PRLV SEPA ACME 222222B DU 05/03/26");
        var other = await AddAsync(app, account, "d", D(4, 5), -40.00m, "PRLV SEPA ACME 222222B DU 05/04/26");
        var netflix = await MonthlyAsync(app);

        await LinkAsync(app, line, "subscriptions", netflix.Value);

        await using var scope = app.Services.CreateAsyncScope();
        var rule = Assert.Single(await scope.ServiceProvider.GetRequiredService<IRuleStore>().ByAsync(app.AdultA, TestContext.Current.CancellationToken));
        Assert.Equal("ACME 111111A DU", rule.LabelStem);
        Assert.Equal($"rule:{rule.Id:D}", (await LinkOfAsync(app, older))!.DecidedBy);
        Assert.Null(await LinkOfAsync(app, other));
        Assert.Null(await LinkOfAsync(app, otherOlder));
    }

    [Fact]
    public async Task A_rule_of_a_payment_intermediary_links_only_the_subscription_s_amount()
    {
        // #863: the intermediary's label names no merchant.
        var (app, account) = await StartAsync(fixture);
        await using var _ = app;
        var older = await AddAsync(app, account, "a", D(3, 5), -12.99m, "PRLV SEPA ACME PAY");
        var purchase = await AddAsync(app, account, "b", D(3, 7), -80m, "PRLV SEPA ACME PAY");
        var line = await AddAsync(app, account, "c", D(4, 5), -12.99m, "PRLV SEPA ACME PAY");
        var other = await AddAsync(app, account, "d", D(4, 6), -45m, "PRLV SEPA ACME PAY");
        var alone = await AddAsync(app, account, "e", D(5, 6), -30m, "PRLV SEPA ACME PAY");
        var netflix = await MonthlyAsync(app);

        await LinkAsync(app, line, "subscriptions", netflix.Value);

        Assert.Equal("2026-03-05", (await LinkOfAsync(app, older))!.TargetKey);
        Assert.Null(await LinkOfAsync(app, purchase));
        Assert.Null(await LinkOfAsync(app, other));
        Assert.Null(await LinkOfAsync(app, alone)); // no other line near that charge: the label's past tells
    }

    [Fact]
    public async Task A_rule_links_both_lines_of_an_instalment_debited_in_two()
    {
        var (app, account) = await StartAsync(fixture);
        await using var _ = app;
        var loan = await LoanApi.NewAsync(app, LoanApi.Short(app)); // 1 000 a month from 2025-01-15
        var first = await AddAsync(app, account, "a", new(2025, 3, 15), -600m, "PRLV SEPA CREDIT IMMO");
        var second = await AddAsync(app, account, "b", new(2025, 3, 16), -400m, "PRLV SEPA CREDIT IMMO");
        var line = await AddAsync(app, account, "c", new(2025, 4, 15), -600m, "PRLV SEPA CREDIT IMMO");

        await LinkAsync(app, line, "realestate", loan);

        Assert.Equal("2025-03-15", (await LinkOfAsync(app, first))!.TargetKey);
        Assert.Equal("2025-03-15", (await LinkOfAsync(app, second))!.TargetKey);
    }

    /// <summary>A links the line to the charge of <paramref name="key"/> and approves it.</summary>
    private static async Task LinkToChargeAsync(NidApp app, Guid line, Guid item, string key)
    {
        var proposed = await app.RawAsync(app.AdultA, HttpMethod.Post, Proposals, new
        {
            kind = "banking.link_transaction", targetItemId = item, payload = new { transactionId = line, module = "realestate", itemId = item, key },
        });
        Assert.True(proposed.StatusCode == HttpStatusCode.Created, await proposed.Content.ReadAsStringAsync());
        var approved = await ApproveAsync(app, await JsonOf(proposed));
        Assert.True(approved.StatusCode == HttpStatusCode.OK, await approved.Content.ReadAsStringAsync());
    }

    private static async Task<Guid> CostAsync(NidApp app, Guid property, string category, string amount, string startsOn)
        => await LoanApi.CreatedAsync(await app.RawAsync(app.AdultA, HttpMethod.Post, $"{PropertyApi.Properties}/{property}/recurring-costs",
            new { category, amount, every = new { count = 1, unit = "month" }, startsOn }));

    [Fact]
    public async Task A_rule_made_from_an_insurance_paid_apart_never_links_the_instalment()
    {
        // #851: the instalment (1 000) and the insurance (30) fall due the same day on the same loan.
        var (app, account) = await StartAsync(fixture);
        await using var _ = app;
        var body = LoanApi.Short(app);
        body["insurances"] = new[] { new { mode = "fixed_monthly", monthlyAmount = "30", startsOn = "2025-01-15", paidApart = true } };
        var loan = await LoanApi.NewAsync(app, body);
        var older = await AddAsync(app, account, "a", new(2025, 3, 15), -14m, "PRLV SEPA ASSUREUR");
        var line = await AddAsync(app, account, "b", new(2025, 4, 15), -16m, "PRLV SEPA ASSUREUR");

        await LinkToChargeAsync(app, line, loan, "insurance:2025-04-15");

        Assert.Equal("insurance:2025-04-15", (await LinkOfAsync(app, line))!.TargetKey);
        Assert.Equal("insurance:2025-03-15", (await LinkOfAsync(app, older))!.TargetKey);
    }

    [Fact]
    public async Task A_rule_links_the_cost_it_was_made_from_not_the_nearest_one()
    {
        // #851: the lines are debited on the energy's day, the insurance is due four days before.
        var (app, account) = await StartAsync(fixture);
        await using var _ = app;
        var home = await PropertyApi.NewPropertyAsync(app, PropertyApi.Home(app));
        var insurance = await CostAsync(app, home, "insurance", "30", "2026-01-01");
        await CostAsync(app, home, "energy", "200", "2026-01-05");
        var older = await AddAsync(app, account, "a", D(3, 5), -30m, "PRLV SEPA ASSUREUR");
        var line = await AddAsync(app, account, "b", D(4, 5), -30m, "PRLV SEPA ASSUREUR");

        await LinkToChargeAsync(app, line, home, $"cost:{insurance:N}:2026-04-01");

        Assert.Equal($"cost:{insurance:N}:2026-03-01", (await LinkOfAsync(app, older))!.TargetKey);
    }

    [Fact]
    public async Task A_rule_leaves_another_property_tax_of_the_month_unlinked()
    {
        // #836: the tax office debits both properties' taxes under one label, within days of each other.
        var (app, account) = await StartAsync(fixture);
        await using var _ = app;
        var home = await PropertyApi.NewPropertyAsync(app, PropertyApi.Home(app));
        var tax = await LoanApi.CreatedAsync(await app.RawAsync(app.AdultA, HttpMethod.Post, $"{PropertyApi.Properties}/{home}/recurring-costs",
            new { category = "property_tax", amount = "600", every = new { count = 1, unit = "year" }, startsOn = "2025-10-15" }));
        var line = await AddAsync(app, account, "a", D(10, 15), -600m, "PRLV SEPA DGFIP IMPOT FONCIER");
        var other = await AddAsync(app, account, "b", D(10, 17), -900m, "PRLV SEPA DGFIP IMPOT FONCIER");

        await LinkToChargeAsync(app, line, home, $"cost:{tax:N}:2026-10-15");

        Assert.Null(await LinkOfAsync(app, other));
    }

    [Fact]
    public async Task A_rule_links_a_cost_paid_in_two_lines()
    {
        var (app, account) = await StartAsync(fixture);
        await using var _ = app;
        var home = await PropertyApi.NewPropertyAsync(app, PropertyApi.Home(app));
        var works = await CostAsync(app, home, "maintenance", "1000", "2026-01-05");
        var first = await AddAsync(app, account, "a", D(3, 5), -400m, "PRLV SEPA ARTISAN");
        var second = await AddAsync(app, account, "b", D(3, 8), -600m, "PRLV SEPA ARTISAN");
        var line = await AddAsync(app, account, "c", D(4, 5), -400m, "PRLV SEPA ARTISAN");
        var rest = await AddAsync(app, account, "d", D(4, 8), -600m, "PRLV SEPA ARTISAN");

        await LinkToChargeAsync(app, line, home, $"cost:{works:N}:2026-04-05");

        Assert.Equal($"cost:{works:N}:2026-03-05", (await LinkOfAsync(app, first))!.TargetKey);
        Assert.Equal($"cost:{works:N}:2026-03-05", (await LinkOfAsync(app, second))!.TargetKey);
        Assert.Equal($"cost:{works:N}:2026-04-05", (await LinkOfAsync(app, rest))!.TargetKey); // its other part is the person's link
    }

    [Fact]
    public async Task A_rule_links_a_bill_whose_amount_varies_each_month()
    {
        var (app, account) = await StartAsync(fixture);
        await using var _ = app;
        var home = await PropertyApi.NewPropertyAsync(app, PropertyApi.Home(app));
        var energy = await CostAsync(app, home, "energy", "100", "2026-01-05");
        var older = await AddAsync(app, account, "a", D(3, 5), -120m, "PRLV SEPA ENERGIE");
        var line = await AddAsync(app, account, "b", D(4, 5), -95m, "PRLV SEPA ENERGIE");

        await LinkToChargeAsync(app, line, home, $"cost:{energy:N}:2026-04-05");

        var link = (await LinkOfAsync(app, older))!;
        Assert.Equal(($"cost:{energy:N}:2026-03-05", LinkOutcome.PriceDiffers), (link.TargetKey, link.Outcome));
    }

    [Fact]
    public async Task A_different_price_proposes_a_change_price()
    {
        var (app, account) = await StartAsync(fixture);
        await using var _ = app;
        var line = await AddAsync(app, account, "a", D(10, 5), -13.99m);
        var netflix = await MonthlyAsync(app, Visibility.Private); // its only reader reads the account

        await LinkAsync(app, line, "subscriptions", netflix.Value);

        Assert.Equal(LinkOutcome.PriceDiffers, (await LinkOfAsync(app, line))!.Outcome);
        var change = Assert.Single(await PendingAsync(app)).GetProperty("payload");
        Assert.Equal(("2026-10-05", "13.99", "EUR"), (change.GetProperty("chargedOn").GetString(),
            change.GetProperty("amount").GetProperty("amount").GetString(), change.GetProperty("amount").GetProperty("currency").GetString()));
    }

    [Fact]
    public async Task A_different_price_on_a_shared_item_from_a_private_account_proposes_nothing()
    {
        var (app, account) = await StartAsync(fixture);
        await using var _ = app;
        var line = await AddAsync(app, account, "a", D(10, 5), -13.99m);
        var netflix = await MonthlyAsync(app); // shared: B reads it, not « Courant A »

        await LinkAsync(app, line, "subscriptions", netflix.Value);

        Assert.Equal(LinkOutcome.PriceDiffers, (await LinkOfAsync(app, line))!.Outcome);
        Assert.Empty(await PendingAsync(app));
    }

    [Fact]
    public async Task A_loan_difference_proposes_nothing()
    {
        var (app, account) = await StartAsync(fixture);
        await using var _ = app;
        var body = LoanApi.Short(app); // 9 840 over 12 payments of 820 from 2026-01-15, no interest
        body["principal"] = "9840";
        body["disbursedOn"] = "2026-01-01";
        body["firstPaymentDate"] = "2026-01-15";
        var loan = await LoanApi.NewAsync(app, body);
        var line = await AddAsync(app, account, "a", D(10, 15), -850m, "PRLV SEPA CREDIT IMMO");

        await LinkAsync(app, line, "realestate", loan);

        var link = (await LinkOfAsync(app, line))!;
        Assert.Equal((LinkOutcome.PriceDiffers, 820m, "EUR"), (link.Outcome, link.Expected!.Value.Amount, link.Expected.Value.Currency.Code));
        Assert.Empty(await PendingAsync(app));
    }

    [Fact]
    public async Task A_rent_already_recorded_is_only_linked()
    {
        var (app, account) = await StartAsync(fixture);
        await using var _ = app;
        var property = await RentedAsync(app);
        var flow = await LoanApi.CreatedAsync(await app.RawAsync(app.AdultA, HttpMethod.Post, $"{PropertyApi.Properties}/{property}/flows",
            new { occurredOn = "2026-10-03", kind = "income", amount = "800", category = "rent" }));
        var line = await AddAsync(app, account, "a", D(10, 5), 800m, "VIR SEPA DUPONT LOYER");

        await LinkAsync(app, line, "realestate", property);

        var link = (await LinkOfAsync(app, line))!;
        Assert.Equal((LinkOutcome.Income, $"flow:{flow:N}"), (link.Outcome, link.TargetKey));
        Assert.Empty(await PendingAsync(app));
    }

    [Fact]
    public async Task A_rent_without_flow_proposes_a_cash_in()
    {
        var (app, account) = await StartAsync(fixture);
        await using var _ = app;
        var property = await RentedAsync(app);
        var line = await AddAsync(app, account, "a", D(10, 5), 800m, "VIR SEPA DUPONT LOYER");

        await LinkAsync(app, line, "realestate", property);

        Assert.Equal((LinkOutcome.Income, "rent:2026-10"), ((await LinkOfAsync(app, line))!.Outcome, (await LinkOfAsync(app, line))!.TargetKey));
        var cashIn = Assert.Single(await PendingAsync(app));
        Assert.Equal(("realestate.add_property_flow", property), (cashIn.GetProperty("kind").GetString(), cashIn.GetProperty("targetItemId").GetGuid()));
        var body = cashIn.GetProperty("payload").GetProperty("body");
        Assert.Equal(($"bank:{line:D}", "2026-10-05", "income", "800.00", "rent"), (body.GetProperty("externalRef").GetString(),
            body.GetProperty("occurredOn").GetString(), body.GetProperty("kind").GetString(), body.GetProperty("amount").GetString(),
            body.GetProperty("category").GetString()));
    }

    [Fact]
    public async Task A_cash_in_cannot_be_recorded_twice()
    {
        var (app, account) = await StartAsync(fixture);
        await using var _ = app;
        var property = await RentedAsync(app);
        var line = await AddAsync(app, account, "a", D(10, 5), 800m, "VIR SEPA DUPONT LOYER");
        await LinkAsync(app, line, "realestate", property);
        var cashIn = Assert.Single(await PendingAsync(app));

        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(app, cashIn)).StatusCode);
        var again = await app.RawAsync(app.AdultA, HttpMethod.Post, $"{PropertyApi.Properties}/{property}/flows",
            JsonNode.Parse(cashIn.GetProperty("payload").GetProperty("body").GetRawText()));

        await BankingApi.AssertRefusedAsync(again, HttpStatusCode.Conflict, CoreFactCodes.ExternalRefTaken);
    }

    [Fact]
    public async Task A_corrected_cash_in_keeps_its_bank_reference()
    {
        var (app, account) = await StartAsync(fixture);
        await using var _ = app;
        var property = await RentedAsync(app);
        var line = await AddAsync(app, account, "a", D(10, 5), 800m, "VIR SEPA DUPONT LOYER");
        await LinkAsync(app, line, "realestate", property);
        var body = Assert.Single(await PendingAsync(app)).GetProperty("payload").GetProperty("body").GetRawText();
        var flow = await LoanApi.CreatedAsync(await app.RawAsync(app.AdultA, HttpMethod.Post, $"{PropertyApi.Properties}/{property}/flows", JsonNode.Parse(body)));

        // The web's correction sends no reference.
        var corrected = await app.RawAsync(app.AdultA, HttpMethod.Put, $"{PropertyApi.Properties}/{property}/flows/{flow}",
            new { occurredOn = "2026-10-05", kind = "income", amount = "810", category = "rent" });
        Assert.Equal(HttpStatusCode.OK, corrected.StatusCode);

        await using (var scope = app.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<IActorAccessor>().Current = Actor.System;
            var current = Assert.Single(await scope.ServiceProvider.GetRequiredService<IFlows>().FindManyAsync([(await JsonOf(corrected)).GetProperty("id").GetGuid()], TestContext.Current.CancellationToken));
            Assert.Equal($"bank:{line:D}", current.ExternalRef);
        }
        var again = await app.RawAsync(app.AdultA, HttpMethod.Post, $"{PropertyApi.Properties}/{property}/flows", JsonNode.Parse(body));
        await BankingApi.AssertRefusedAsync(again, HttpStatusCode.Conflict, CoreFactCodes.ExternalRefTaken);
    }

    [Fact]
    public async Task A_cash_in_of_another_line_is_not_this_line_s_rent()
    {
        var (app, account) = await StartAsync(fixture);
        await using var _ = app;
        var property = await RentedAsync(app);
        var late = await AddAsync(app, account, "a", D(10, 1), 800m, "VIR SEPA DUPONT LOYER"); // September's, paid late
        await LinkAsync(app, late, "realestate", property);
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(app, Assert.Single(await PendingAsync(app)))).StatusCode);
        var line = await AddAsync(app, account, "b", D(10, 5), 800m, "VIR SEPA DUPONT LOYER");

        await LinkAsync(app, line, "realestate", property);

        Assert.Equal("rent:2026-10", (await LinkOfAsync(app, line))!.TargetKey);
        var cashIn = Assert.Single(await PendingAsync(app));
        Assert.Equal($"bank:{line:D}", cashIn.GetProperty("payload").GetProperty("body").GetProperty("externalRef").GetString());
    }

    [Fact]
    public async Task An_old_line_is_linked_without_follow_up()
    {
        var (app, account) = await StartAsync(fixture);
        await using var _ = app;
        var line = await AddAsync(app, account, "a", D(9, 5), -13.99m); // 54 days before today
        var netflix = await MonthlyAsync(app);

        await LinkAsync(app, line, "subscriptions", netflix.Value);

        Assert.Equal(LinkOutcome.PriceDiffers, (await LinkOfAsync(app, line))!.Outcome);
        Assert.Empty(await PendingAsync(app));
    }

    [Fact]
    public async Task Linking_needs_write_on_the_target()
    {
        var (app, account) = await StartAsync(fixture);
        await using var _ = app;
        var line = await AddAsync(app, account, "a", D(10, 5), -12.99m);
        var secret = await MonthlyAsync(app, Visibility.Private);

        var proposed = await ProposeAsync(app, app.AdultB, line, "subscriptions", secret.Value);

        Assert.Equal(HttpStatusCode.NotFound, proposed.StatusCode);
        Assert.Null(await LinkOfAsync(app, line));
    }

    [Fact]
    public async Task Linking_needs_write_on_the_account()
    {
        var (app, account) = await StartAsync(fixture);
        await using var _ = app;
        // « Courant A » on A's shared envelope: B reads it, only A writes it.
        var envelope = await app.NewEnvelopeAsync("Commun A", Visibility.Shared, (app.AdultA, 10_000));
        Assert.Equal(HttpStatusCode.OK, (await app.RawAsync(app.AdultA, HttpMethod.Patch, $"{BankingApi.Root}/accounts/{account}", new { envelopeId = envelope.Value })).StatusCode);
        var line = await AddAsync(app, account, "a", D(10, 5), -12.99m);
        var ofB = await app.NewSubscriptionAsync("Netflix B", app.AdultB, Visibility.Private);

        var proposed = await ProposeAsync(app, app.AdultB, line, "subscriptions", ofB.Value);

        Assert.Equal(HttpStatusCode.Forbidden, proposed.StatusCode);
        Assert.Null(await LinkOfAsync(app, line));
    }

    [Fact]
    public async Task An_edit_is_refused()
    {
        var (app, account) = await StartAsync(fixture);
        await using var _ = app;
        var line = await AddAsync(app, account, "a", D(10, 5), -12.99m);
        var netflix = await MonthlyAsync(app);
        var proposed = await ProposeAsync(app, app.AdultA, line, "subscriptions", netflix.Value);
        Assert.Equal(HttpStatusCode.Created, proposed.StatusCode);
        var proposal = await JsonOf(proposed);
        var preview = (await ReadAsync(app, proposal)).GetProperty("preview");
        Assert.Equal(("-12.99", "Netflix", "2026-10-05", "12.99", "0.00"), (preview.GetProperty("transaction").GetProperty("amount").GetString(),
            preview.GetProperty("charge").GetProperty("itemName").GetString(), preview.GetProperty("charge").GetProperty("dueOn").GetString(),
            preview.GetProperty("charge").GetProperty("amount").GetString(), preview.GetProperty("gap").GetString()));

        var approved = await ApproveAsync(app, proposal, JsonNode.Parse(proposal.GetProperty("payload").GetRawText()));

        await BankingApi.AssertRefusedAsync(approved, HttpStatusCode.UnprocessableEntity, BankingCodes.ProposalNotEditable);
        Assert.Null(await LinkOfAsync(app, line));
    }

    /// <summary>A's private salary, 2 000 a month on the 27th since 2026-01-27, paid by ACME.</summary>
    private static async Task<Guid> SalaryAsync(NidApp app)
        => (await JsonOf(await app.RawAsync(app.AdultA, HttpMethod.Post, "/api/v1/income/sources", new
        {
            displayName = "Salaire Alice", kind = "salary", currency = "EUR", visibility = "private", payerLabel = "ACME",
            owners = new[] { new { personId = app.AdultA.Value, shareBp = 10_000 } },
            phases = new[] { new { label = "CDI", startsOn = "2026-01-27", endsOn = (string?)null, netAmount = new { amount = "2000", currency = "EUR" }, every = new { count = 1, unit = "month" } } },
        }))).GetProperty("id").GetGuid();

    private static Task<HttpResponseMessage> OneOffAsync(NidApp app, Guid source, string on, string amount, string? externalRef = null)
        => app.RawAsync(app.AdultA, HttpMethod.Post, $"/api/v1/income/sources/{source}/one-offs",
            new { occurredOn = on, amount = new { amount, currency = "EUR" }, note = "Prime", externalRef });

    [Fact]
    public async Task A_pay_with_a_bonus_proposes_the_bonus_as_a_one_off_once()
    {
        var (app, account) = await StartAsync(fixture);
        await using var _ = app;
        var salary = await SalaryAsync(app);
        var line = await AddAsync(app, account, "a", D(10, 28), 3500m, "VIR SEPA ACME SALAIRE 102026");

        await LinkAsync(app, line, "income", salary);

        var link = (await LinkOfAsync(app, line))!;
        Assert.Equal((LinkOutcome.Income, "payment:2026-10-27", 2000m), (link.Outcome, link.TargetKey, link.Expected!.Value.Amount));
        var bonus = Assert.Single(await PendingAsync(app));
        Assert.Equal(("income.add_one_off_income", salary), (bonus.GetProperty("kind").GetString(), bonus.GetProperty("targetItemId").GetGuid()));
        var body = bonus.GetProperty("payload").GetProperty("body");
        Assert.Equal(($"bank:{line:D}", "2026-10-27", "1500.00"), (body.GetProperty("externalRef").GetString(),
            body.GetProperty("occurredOn").GetString(), body.GetProperty("amount").GetProperty("amount").GetString()));

        var approved = await ApproveAsync(app, bonus);
        Assert.True(approved.StatusCode == HttpStatusCode.OK, await approved.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        // Recorded on the pay's day, the bonus makes it the line's amount; its bank reference is never recorded twice.
        var candidates = (await JsonOf(await app.RawAsync(app.AdultA, HttpMethod.Get, $"{BankingApi.Root}/transactions/{line}/candidates"))).EnumerateArray();
        Assert.Contains(candidates, c => c.GetProperty("key").GetString() == "payment:2026-10-27" && c.GetProperty("amount").GetString() == "3500.00");
        await BankingApi.AssertRefusedAsync(await OneOffAsync(app, salary, "2026-10-27", "1500", $"bank:{line:D}"), HttpStatusCode.Conflict, CoreFactCodes.ExternalRefTaken);
    }

    [Fact]
    public async Task A_bonus_already_recorded_is_not_proposed_again()
    {
        var (app, account) = await StartAsync(fixture);
        await using var _ = app;
        var salary = await SalaryAsync(app);
        (await OneOffAsync(app, salary, "2026-10-20", "1500")).EnsureSuccessStatusCode();
        var line = await AddAsync(app, account, "a", D(10, 28), 3500m, "VIR SEPA ACME SALAIRE 102026");

        await LinkAsync(app, line, "income", salary);

        Assert.Equal((LinkOutcome.Income, "payment:2026-10-27"), ((await LinkOfAsync(app, line))!.Outcome, (await LinkOfAsync(app, line))!.TargetKey));
        Assert.Empty(await PendingAsync(app));
    }

    [Fact]
    public async Task A_bonus_paid_on_its_own_is_linked_by_the_rule_and_proposed_whole()
    {
        var (app, account) = await StartAsync(fixture);
        await using var _ = app;
        var salary = await SalaryAsync(app);
        var bonus = await AddAsync(app, account, "b", D(10, 15), 1500m, "VIR SEPA ACME");
        var pay = await AddAsync(app, account, "a", D(9, 28), 2000m, "VIR SEPA ACME");

        await LinkAsync(app, pay, "income", salary);

        var link = (await LinkOfAsync(app, bonus))!;
        Assert.Equal((LinkOutcome.Income, "payment:2026-10-15", (Money?)null), (link.Outcome, link.TargetKey, link.Expected));
        Assert.StartsWith("rule:", link.DecidedBy, StringComparison.Ordinal);
        var proposed = Assert.Single(await PendingAsync(app));
        var body = proposed.GetProperty("payload").GetProperty("body");
        Assert.Equal(("income.add_one_off_income", $"bank:{bonus:D}", "2026-10-15", "1500.00"), (proposed.GetProperty("kind").GetString(),
            body.GetProperty("externalRef").GetString(), body.GetProperty("occurredOn").GetString(), body.GetProperty("amount").GetProperty("amount").GetString()));
    }
}
