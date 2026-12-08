using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nid.Banking.Application;
using Nid.Banking.Application.Reconciliation;
using Nid.Banking.Application.Sync;
using Nid.Banking.Contracts;
using Nid.Banking.Domain;
using Nid.Banking.Infrastructure.Persistence;
using Nid.Core.Contracts;
using Nid.Platform.Contracts;
using Nid.TestSupport;
using NodaTime;
using UnambitiousFx.Synapse.Abstractions;
using static Nid.TestSupport.ProposalKindHelpers;

namespace Nid.Banking.IntegrationTests;

/// <summary>5C spec §6.3: the pass over the lines not reconciled yet, after every sync and statement import.</summary>
public class ReconciliationTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string Iban = "FR7630006000011234567890189";
    private static readonly LocalDate Today = new(2026, 10, 29);

    private sealed class FixedClock : IClock
    {
        public Instant GetCurrentInstant() => Today.At(new LocalTime(10, 0)).InUtc().ToInstant();
    }

    private static LocalDate D(int month, int day) => new(2026, month, day);

    private static BankingDbContext Db(NidApp app) => new(new DbContextOptionsBuilder<BankingDbContext>().Configure(app.ConnectionString).Options);

    private static Task<NidApp> StartAsync(PostgresFixture fixture)
        => BankingApi.StartAsync(fixture, overrides: s => s.AddSingleton<IClock>(new FixedClock()));

    private static async Task<Guid> AccountAsync(NidApp app, PersonId person, string name)
        => (await BankingApi.AccountsAsync(app, person)).EnumerateArray().Single(a => a.GetProperty("name").GetString() == name).GetProperty("id").GetGuid();

    /// <summary>A's « Courant A ».</summary>
    private static async Task<Guid> CourantAsync(NidApp app, params SessionAccount[] more)
    {
        await BankingApi.ConnectAsync(app, app.AdultA, "code-a", [BankingApi.Account("uid-1", "hash-1", null, "Courant A"), .. more]);
        return await AccountAsync(app, app.AdultA, "Courant A");
    }

    /// <summary>The joint account, seen by B's connection first (B is its owner), then by A's.</summary>
    private static async Task<Guid> JointAsync(NidApp app)
    {
        await BankingApi.ConnectAsync(app, app.AdultB, "code-b", BankingApi.Account("uid-b", "hash-b", Iban, "Joint"));
        await BankingApi.ConnectAsync(app, app.AdultA, "code-a", BankingApi.Account("uid-a", "hash-a", Iban, "Joint"));
        return await AccountAsync(app, app.AdultA, "Joint");
    }

    private static async Task<Guid> AddAsync(NidApp app, Guid account, string reference, LocalDate on, decimal amount, string label = "PRLV SEPA NETFLIX 123", string? bankCode = null)
    {
        await using var scope = app.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IActorAccessor>().Current = Actor.System;
        var store = scope.ServiceProvider.GetRequiredService<ITransactionStore>();
        await store.AddAsync(account, [new NewBankTransaction(reference, on, null, amount, Currency.Eur, label, null, null, "api", bankCode)], default);
        return (await store.ListAsync([account], null, null, 0, 1000, default)).Single(t => t.ProviderRef == reference).Id;
    }

    /// <summary>
    /// A monthly (<paramref name="unit"/>) subscription of <paramref name="price"/> (12.99) charged on the day of <paramref name="startsOn"/> (the 5th); private, so
    /// that its readers read « Courant A » (§0 n°1).
    /// </summary>
    private static async Task<ItemId> MonthlyAsync(
        NidApp app, string name = "Netflix", Visibility visibility = Visibility.Private, string startsOn = "2026-01-05", PersonId? owner = null,
        string price = "12.99", string unit = "month")
    {
        var by = owner ?? app.AdultA;
        var id = await app.NewSubscriptionAsync(name, by, visibility);
        (await app.RawAsync(by, HttpMethod.Post, $"/api/v1/subscriptions/{id.Value}/phases", new
        {
            startsOn,
            price = new { amount = price, currency = "EUR" },
            every = new { count = 1, unit },
            payer = new { type = "household" },
        })).EnsureSuccessStatusCode();
        return id;
    }

    private static async Task<BankRule> RuleAsync(NidApp app, Guid account, string stem, string module, ItemId target, PersonId by)
    {
        await using var scope = app.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IActorAccessor>().Current = Actor.System;
        return await scope.ServiceProvider.GetRequiredService<IRuleStore>().UpsertAsync(account, stem, module, target, by, default);
    }

    /// <summary>The pass as the nightly job runs it: the system, no HTTP request.</summary>
    private static async Task<ReconciliationCounts> PassAsync(NidApp app)
    {
        await using var scope = app.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IActorAccessor>().Current = Actor.System;
        return await scope.ServiceProvider.GetRequiredService<BankReconciliation>().RunAsync(null, Today, default);
    }

    private static async Task<BankLink?> LinkOfAsync(NidApp app, Guid line)
    {
        await using var scope = app.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IActorAccessor>().Current = Actor.System;
        return (await scope.ServiceProvider.GetRequiredService<ILinkStore>().ForTransactionsAsync([line], default)).GetValueOrDefault(line);
    }

    private static async Task<BankTransaction> LineAsync(NidApp app, Guid line)
    {
        await using var scope = app.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IActorAccessor>().Current = Actor.System;
        return (await scope.ServiceProvider.GetRequiredService<ITransactionStore>().FindAsync(line, default))!;
    }

    private static async Task<JsonElement[]> PendingAsync(NidApp app, PersonId person, string kind = "banking.link_transaction")
        => [.. (await JsonOf(await app.RawAsync(person, HttpMethod.Get, $"{Proposals}?status=pending"))).GetProperty("items").EnumerateArray()
            .Where(p => p.GetProperty("kind").GetString() == kind)];

    private static async Task<int> UnreconciledAsync(NidApp app)
    {
        await using var db = Db(app);
        return await db.Transactions.CountAsync(t => t.ReconciledAt == null);
    }

    [Fact]
    public async Task A_line_linked_in_the_pass_keeps_its_link_category_over_a_hint()
    {
        await using var app = await StartAsync(fixture);
        var courant = await CourantAsync(app, BankingApi.Account("uid-2", "hash-2", null, "Livret A", "SVGS"));
        var livret = await AccountAsync(app, app.AdultA, "Livret A");
        var debit = await AddAsync(app, courant, "a", D(10, 5), -500m, "VIR VERS LIVRET", "FEE");
        await AddAsync(app, livret, "b", D(10, 6), 500m, "VIR DE COURANT");

        await PassAsync(app);

        var line = await LineAsync(app, debit);
        Assert.Equal((CategorySeed.Find("internal.transfer")!.Id, CategorySource.Link), (line.Category, line.CategorySource));
    }

    [Fact]
    public async Task A_transfer_between_two_accounts_is_internal()
    {
        await using var app = await StartAsync(fixture);
        var courant = await CourantAsync(app, BankingApi.Account("uid-2", "hash-2", null, "Livret A", "SVGS"));
        var livret = await AccountAsync(app, app.AdultA, "Livret A");
        var debit = await AddAsync(app, courant, "a", D(10, 5), -500m, "VIR VERS LIVRET");
        var credit = await AddAsync(app, livret, "b", D(10, 6), 500m, "VIR DE COURANT");

        var counts = await PassAsync(app);

        Assert.Equal(2, counts.Internal);
        var (outgoing, incoming) = ((await LinkOfAsync(app, debit))!, (await LinkOfAsync(app, credit))!);
        Assert.Equal((LinkOutcome.InternalTransfer, livret, "job"), (outgoing.Outcome, outgoing.CounterpartAccount, outgoing.DecidedBy));
        Assert.Equal((LinkOutcome.InternalTransfer, courant), (incoming.Outcome, incoming.CounterpartAccount));
        Assert.Equal((TransactionLinkState.Internal, TransactionLinkState.Internal), ((await LineAsync(app, debit)).LinkState, (await LineAsync(app, credit)).LinkState));
        Assert.Equal(0, await UnreconciledAsync(app));
    }

    [Fact]
    public async Task A_card_settlement_is_internal()
    {
        await using var app = await StartAsync(fixture);
        var courant = await CourantAsync(app, BankingApi.Account("uid-2", "hash-2", null, "Carte A", "CARD"));
        var card = await AccountAsync(app, app.AdultA, "Carte A");
        Assert.Equal(HttpStatusCode.OK, (await app.RawAsync(app.AdultA, HttpMethod.Patch, $"{BankingApi.Root}/accounts/{card}", new { cardOfAccountId = courant })).StatusCode);
        var bread = await AddAsync(app, card, "c1", D(9, 10), -30m, "CB BOULANGERIE");
        await AddAsync(app, card, "c2", D(9, 20), -20.5m, "CB LIBRAIRIE");
        var settlement = await AddAsync(app, courant, "s", D(10, 1), -50.5m, "CB DIFFERE");

        await PassAsync(app);

        var link = (await LinkOfAsync(app, settlement))!;
        Assert.Equal((LinkOutcome.CardSettlement, card), (link.Outcome, link.CounterpartAccount));
        var settled = await LineAsync(app, settlement);
        Assert.Equal((TransactionLinkState.Internal, CategorySeed.Find("internal.card")!.Id, CategorySource.Link),
            (settled.LinkState, settled.Category, settled.CategorySource));
        Assert.Equal(TransactionLinkState.Unlinked, (await LineAsync(app, bread)).LinkState);
    }

    /// <summary>« Courant A » and « Carte A » attached to it, of the given debit.</summary>
    private static async Task<(Guid Courant, Guid Card)> CardOfCourantAsync(NidApp app, CardDebit? debit)
    {
        var courant = await CourantAsync(app, BankingApi.Account("uid-2", "hash-2", null, "Carte A", "CARD", debit: debit));
        var card = await AccountAsync(app, app.AdultA, "Carte A");
        Assert.Equal(HttpStatusCode.OK, (await app.RawAsync(app.AdultA, HttpMethod.Patch, $"{BankingApi.Root}/accounts/{card}", new { cardOfAccountId = courant })).StatusCode);
        return (courant, card);
    }

    [Fact]
    public async Task An_immediate_card_echo_is_internal()
    {
        await using var app = await StartAsync(fixture);
        var (courant, card) = await CardOfCourantAsync(app, CardDebit.Immediate);
        var purchase = await AddAsync(app, card, "c1", D(10, 12), -42m, "CARTE 12/10/26 SHOP");
        var echo = await AddAsync(app, courant, "e1", D(10, 13), -42m, "CARTE 12/10/26 SHOP CB*0000");

        var counts = await PassAsync(app);

        Assert.Equal(1, counts.Internal);
        var link = (await LinkOfAsync(app, echo))!;
        Assert.Equal((LinkOutcome.CardSettlement, card, $"line:{purchase:N}"), (link.Outcome, link.CounterpartAccount, link.TargetKey));
        var echoed = await LineAsync(app, echo);
        Assert.Equal((TransactionLinkState.Internal, CategorySeed.Find("internal.card")!.Id), (echoed.LinkState, echoed.Category));
        Assert.Equal(TransactionLinkState.Unlinked, (await LineAsync(app, purchase)).LinkState);
    }

    /// <summary>#831: a refund on the card and its credit on the account a few days later: the account's credit is internal, the refund counts once.</summary>
    [Fact]
    public async Task An_immediate_card_refund_echo_is_internal()
    {
        await using var app = await StartAsync(fixture);
        var (courant, card) = await CardOfCourantAsync(app, CardDebit.Immediate);
        var refund = await AddAsync(app, card, "c1", D(10, 12), 20m, "AVOIR 12/10/26 SHOP");
        var echo = await AddAsync(app, courant, "e1", D(10, 15), 20m, "AVOIR 12/10/26 SHOP CB*0000");

        Assert.Equal(1, (await PassAsync(app)).Internal);

        var link = (await LinkOfAsync(app, echo))!;
        Assert.Equal((LinkOutcome.CardSettlement, card, $"line:{refund:N}"), (link.Outcome, link.CounterpartAccount, link.TargetKey));
        var echoed = await LineAsync(app, echo);
        Assert.Equal((TransactionLinkState.Internal, CategorySeed.Find("internal.card")!.Id), (echoed.LinkState, echoed.Category));
        Assert.Equal(TransactionLinkState.Unlinked, (await LineAsync(app, refund)).LinkState);
    }

    [Fact]
    public async Task Two_identical_purchases_the_same_day_each_take_one_echo()
    {
        await using var app = await StartAsync(fixture);
        var (courant, card) = await CardOfCourantAsync(app, CardDebit.Immediate);
        var purchases = new[] { await AddAsync(app, card, "c1", D(10, 12), -42m, "CARTE SHOP"), await AddAsync(app, card, "c2", D(10, 12), -42m, "CARTE SHOP") };
        var first = await AddAsync(app, courant, "e1", D(10, 13), -42m, "CARTE SHOP CB*0000");
        var second = await AddAsync(app, courant, "e2", D(10, 13), -42m, "CARTE SHOP CB*0000");

        Assert.Equal(2, (await PassAsync(app)).Internal);
        Assert.Equal((TransactionLinkState.Internal, TransactionLinkState.Internal), ((await LineAsync(app, first)).LinkState, (await LineAsync(app, second)).LinkState));
        Assert.Equal(purchases.Select(p => $"line:{p:N}").Order(), new[] { (await LinkOfAsync(app, first))!.TargetKey, (await LinkOfAsync(app, second))!.TargetKey }.Order());
    }

    [Fact]
    public async Task Two_identical_purchases_the_same_day_and_one_echo_link_none()
    {
        await using var app = await StartAsync(fixture);
        var (courant, card) = await CardOfCourantAsync(app, CardDebit.Immediate);
        await AddAsync(app, card, "c1", D(10, 12), -42m, "CARTE SHOP");
        await AddAsync(app, card, "c2", D(10, 12), -42m, "CARTE SHOP");
        var echo = await AddAsync(app, courant, "e1", D(10, 13), -42m, "CARTE SHOP CB*0000");

        Assert.Equal(0, (await PassAsync(app)).Internal);
        Assert.Equal(TransactionLinkState.Unlinked, (await LineAsync(app, echo)).LinkState);
    }

    [Fact]
    public async Task A_card_line_read_later_takes_its_echo_and_its_hand_category()
    {
        await using var app = await StartAsync(fixture);
        var (courant, card) = await CardOfCourantAsync(app, null);
        var echo = await AddAsync(app, courant, "e1", D(10, 13), -42m, "CARTE 12/10/26 SHOP CB*0000");
        await PassAsync(app);
        var groceries = CategorySeed.Find("food.groceries")!.Id;
        Assert.Equal(HttpStatusCode.OK, (await app.RawAsync(app.AdultA, HttpMethod.Put, $"{BankingApi.Root}/transactions/{echo}/category", new { categoryId = groceries })).StatusCode);
        var purchase = await AddAsync(app, card, "c1", D(10, 12), -42m, "CARTE 12/10/26 SHOP");

        Assert.Equal(1, (await PassAsync(app)).Internal);

        var (echoed, bought) = (await LineAsync(app, echo), await LineAsync(app, purchase));
        Assert.Equal((TransactionLinkState.Internal, CategorySeed.Find("internal.card")!.Id, CategorySource.Link), (echoed.LinkState, echoed.Category, echoed.CategorySource));
        Assert.Equal((TransactionLinkState.Unlinked, groceries, CategorySource.Hand), (bought.LinkState, bought.Category, bought.CategorySource));
    }

    /// <summary>A card attached once its lines are stored: the next pass pairs them with their echoes, one row per purchase.</summary>
    [Fact]
    public async Task A_card_attached_later_takes_the_echoes_of_its_stored_lines()
    {
        await using var app = await StartAsync(fixture);
        // Two checking accounts: the card waits for its owner's choice.
        var courant = await CourantAsync(app, BankingApi.Account("uid-2", "hash-2", null, "Carte A", "CARD", debit: CardDebit.Immediate),
            BankingApi.Account("uid-3", "hash-3", null, "Courant B"));
        var card = await AccountAsync(app, app.AdultA, "Carte A");
        var purchase = await AddAsync(app, card, "c1", D(10, 12), -42m, "CARTE 12/10/26 SHOP");
        var echo = await AddAsync(app, courant, "e1", D(10, 13), -42m, "CARTE 12/10/26 SHOP CB*0000");
        Assert.Equal(0, (await PassAsync(app)).Internal);

        Assert.Equal(HttpStatusCode.OK, (await app.RawAsync(app.AdultA, HttpMethod.Patch, $"{BankingApi.Root}/accounts/{card}", new { cardOfAccountId = courant })).StatusCode);

        Assert.Equal(1, (await PassAsync(app)).Internal);
        var link = (await LinkOfAsync(app, echo))!;
        Assert.Equal((LinkOutcome.CardSettlement, card, $"line:{purchase:N}"), (link.Outcome, link.CounterpartAccount, link.TargetKey));
        Assert.Equal(TransactionLinkState.Unlinked, (await LineAsync(app, purchase)).LinkState);
    }

    [Fact]
    public async Task A_deferred_card_settles_and_never_echoes()
    {
        await using var app = await StartAsync(fixture);
        var (courant, card) = await CardOfCourantAsync(app, CardDebit.Deferred);
        await AddAsync(app, card, "c1", D(9, 10), -30m, "CB BOULANGERIE");
        await AddAsync(app, card, "c2", D(9, 20), -20.5m, "CB LIBRAIRIE");
        var lookalike = await AddAsync(app, courant, "x", D(9, 9), -30m, "CB AUTRE");
        var settlement = await AddAsync(app, courant, "s", D(10, 1), -50.5m, "CB DIFFERE");

        Assert.Equal(1, (await PassAsync(app)).Internal);

        var link = (await LinkOfAsync(app, settlement))!;
        Assert.Equal((LinkOutcome.CardSettlement, card, null), (link.Outcome, link.CounterpartAccount, link.TargetKey));
        Assert.Equal(TransactionLinkState.Unlinked, (await LineAsync(app, lookalike)).LinkState);
    }

    [Fact]
    public async Task A_rule_links_the_next_month_without_proposal()
    {
        await using var app = await StartAsync(fixture);
        var courant = await CourantAsync(app);
        var netflix = await MonthlyAsync(app);
        var rule = await RuleAsync(app, courant, "NETFLIX", "subscriptions", netflix, app.AdultA);
        var line = await AddAsync(app, courant, "a", D(10, 5), -12.99m);

        var counts = await PassAsync(app);

        var link = (await LinkOfAsync(app, line))!;
        Assert.Equal((LinkOutcome.AsExpected, "2026-10-05", $"rule:{rule.Id:D}"), (link.Outcome, link.TargetKey, link.DecidedBy));
        Assert.Equal((1, 0), (counts.Linked, counts.Proposed));
        Assert.Empty(await PendingAsync(app, app.AdultA));
    }

    [Fact]
    public async Task A_rule_links_a_changed_price_and_proposes_it()
    {
        await using var app = await StartAsync(fixture);
        var courant = await CourantAsync(app);
        var netflix = await MonthlyAsync(app);
        await RuleAsync(app, courant, "NETFLIX", "subscriptions", netflix, app.AdultA);
        await AddAsync(app, courant, "a", D(9, 5), -12.99m);
        var line = await AddAsync(app, courant, "b", D(10, 5), -13.99m);

        Assert.Equal(2, (await PassAsync(app)).Linked);

        Assert.Equal(LinkOutcome.PriceDiffers, (await LinkOfAsync(app, line))!.Outcome);
        Assert.Single(await PendingAsync(app, app.AdultA, "subscriptions.change_price"));
    }

    [Fact]
    public async Task A_rule_follows_the_day_the_bank_usually_takes_the_charge()
    {
        await using var app = await StartAsync(fixture);
        var courant = await CourantAsync(app);
        var netflix = await MonthlyAsync(app); // due the 5th, taken the 18th
        var first = await AddAsync(app, courant, "a", D(7, 18), -12.99m);
        var second = await AddAsync(app, courant, "b", D(8, 20), -12.99m);
        var far = await AddAsync(app, courant, "c", D(9, 28), -12.99m);

        // A person's link that names no charge takes the nearest of its amount; its rule then follows its delay.
        Assert.Equal(HttpStatusCode.OK, (await app.RawAsync(app.AdultA, HttpMethod.Post, $"{BankingApi.Root}/transactions/{first}/link",
            new { module = "subscriptions", itemId = netflix.Value })).StatusCode);

        Assert.Equal("2026-07-05", (await LinkOfAsync(app, first))!.TargetKey);
        Assert.Equal(("2026-08-05", LinkOutcome.AsExpected), ((await LinkOfAsync(app, second))!.TargetKey, (await LinkOfAsync(app, second))!.Outcome));
        Assert.Null(await LinkOfAsync(app, far));
    }

    [Fact]
    public async Task A_link_naming_no_charge_takes_none_far_from_its_date_of_another_amount_or_already_paid()
    {
        await using var app = await StartAsync(fixture);
        var courant = await CourantAsync(app);
        var netflix = await MonthlyAsync(app);
        async Task<string?> KeyAsync(string reference, LocalDate on, decimal amount, string label)
        {
            var line = await AddAsync(app, courant, reference, on, amount, label);
            Assert.Equal(HttpStatusCode.OK, (await app.RawAsync(app.AdultA, HttpMethod.Post, $"{BankingApi.Root}/transactions/{line}/link",
                new { module = "subscriptions", itemId = netflix.Value })).StatusCode);
            return (await LinkOfAsync(app, line))!.TargetKey;
        }

        Assert.Null(await KeyAsync("a", D(7, 15), -20m, "PRLV SEPA ACME ONE"));
        Assert.Equal("2026-07-05", await KeyAsync("b", D(7, 5), -12.99m, "PRLV SEPA ACME TWO"));
        Assert.Null(await KeyAsync("c", D(7, 15), -12.99m, "PRLV SEPA ACME THREE"));
    }

    [Fact]
    public async Task A_rule_skips_a_charge_another_line_already_pays()
    {
        await using var app = await StartAsync(fixture);
        var courant = await CourantAsync(app);
        var weekly = await MonthlyAsync(app, startsOn: "2026-10-05", unit: "week"); // due the 5th and the 12th
        await RuleAsync(app, courant, "NETFLIX", "subscriptions", weekly, app.AdultA);
        var first = await AddAsync(app, courant, "a", D(10, 5), -12.99m);
        Assert.Equal(1, (await PassAsync(app)).Linked);
        var second = await AddAsync(app, courant, "b", D(10, 8), -12.99m); // nearer the 5th
        Assert.Equal(1, (await PassAsync(app)).Linked);

        Assert.Equal("2026-10-05", (await LinkOfAsync(app, first))!.TargetKey);
        Assert.Equal("2026-10-12", (await LinkOfAsync(app, second))!.TargetKey);
    }

    [Fact]
    public async Task A_link_naming_no_charge_takes_the_near_one_of_its_amount()
    {
        await using var app = await StartAsync(fixture);
        var courant = await CourantAsync(app);
        var home = await PropertyApi.NewPropertyAsync(app, PropertyApi.Home(app));
        foreach (var (category, amount, startsOn) in new[] { ("insurance", "30", "2026-01-01"), ("energy", "200", "2026-01-05") })
            await LoanApi.CreatedAsync(await app.RawAsync(app.AdultA, HttpMethod.Post, $"{PropertyApi.Properties}/{home}/recurring-costs",
                new { category, amount, every = new { count = 1, unit = "month" }, startsOn }));
        var line = await AddAsync(app, courant, "a", D(10, 2), -200m, "PRLV SEPA ACME");

        Assert.Equal(HttpStatusCode.OK, (await app.RawAsync(app.AdultA, HttpMethod.Post, $"{BankingApi.Root}/transactions/{line}/link",
            new { module = "realestate", itemId = home })).StatusCode);

        Assert.EndsWith(":2026-10-05", (await LinkOfAsync(app, line))!.TargetKey);
    }

    [Fact]
    public async Task A_rule_leaves_an_intermediary_s_purchase_unlinked()
    {
        // #863: the label has carried two amounts within the tolerance of one charge.
        await using var app = await StartAsync(fixture);
        var courant = await CourantAsync(app);
        var netflix = await MonthlyAsync(app);
        await RuleAsync(app, courant, "ACME PAY", "subscriptions", netflix, app.AdultA);
        var purchase = await AddAsync(app, courant, "a", D(10, 3), -45m, "PRLV SEPA ACME PAY");
        var line = await AddAsync(app, courant, "b", D(10, 5), -12.99m, "PRLV SEPA ACME PAY");

        Assert.Equal(1, (await PassAsync(app)).Linked);

        Assert.Null(await LinkOfAsync(app, purchase));
        Assert.Equal(LinkOutcome.AsExpected, (await LinkOfAsync(app, line))!.Outcome);
        Assert.Empty(await PendingAsync(app, app.AdultA, "subscriptions.change_price"));
    }

    [Fact]
    public async Task A_rule_takes_a_charge_already_paid_only_for_its_amount()
    {
        await using var app = await StartAsync(fixture);
        var courant = await CourantAsync(app, BankingApi.Account("uid-2", "hash-2", null, "Courant B"));
        var netflix = await MonthlyAsync(app);
        var paid = await AddAsync(app, await AccountAsync(app, app.AdultA, "Courant B"), "a", D(10, 5), -12.99m);
        Assert.Equal(HttpStatusCode.OK, (await app.RawAsync(app.AdultA, HttpMethod.Post, $"{BankingApi.Root}/transactions/{paid}/link",
            new { module = "subscriptions", itemId = netflix.Value })).StatusCode);
        await RuleAsync(app, courant, "NETFLIX", "subscriptions", netflix, app.AdultA);

        var purchase = await AddAsync(app, courant, "b", D(10, 6), -40m);
        Assert.Equal(0, (await PassAsync(app)).Linked);
        Assert.Null(await LinkOfAsync(app, purchase));
        Assert.Empty(await PendingAsync(app, app.AdultA, "subscriptions.change_price"));

        var same = await AddAsync(app, courant, "c", D(10, 7), -12.99m);
        Assert.Equal(1, (await PassAsync(app)).Linked);
        Assert.Equal("2026-10-05", (await LinkOfAsync(app, same))!.TargetKey);
    }

    [Fact]
    public async Task An_intermediary_s_rule_takes_its_own_amount_and_another_charge_is_proposed()
    {
        await using var app = await StartAsync(fixture);
        var courant = await CourantAsync(app);
        var netflix = await MonthlyAsync(app);
        var gym = await MonthlyAsync(app, "Gym", price: "45");
        await RuleAsync(app, courant, "PAYPAL EUROPE", "subscriptions", netflix, app.AdultA);

        // No other line yet tells the label pays several things.
        var other = await AddAsync(app, courant, "a", D(10, 5), -45m, "PRLV SEPA PAYPAL EUROPE 123");
        var counts = await PassAsync(app);
        Assert.Equal((0, 1), (counts.Linked, counts.Proposed));
        Assert.Null(await LinkOfAsync(app, other));
        Assert.Equal(gym.Value, Assert.Single(await PendingAsync(app, app.AdultA)).GetProperty("payload").GetProperty("itemId").GetGuid());
        Assert.Empty(await PendingAsync(app, app.AdultA, "subscriptions.change_price"));

        var line = await AddAsync(app, courant, "b", D(10, 6), -12.99m, "PRLV SEPA PAYPAL EUROPE 124");
        Assert.Equal(1, (await PassAsync(app)).Linked);
        Assert.Equal(LinkOutcome.AsExpected, (await LinkOfAsync(app, line))!.Outcome);
    }

    [Fact]
    public async Task A_rule_leaves_a_same_label_line_of_another_amount_unlinked()
    {
        // #836: whatever the module, two amounts within one charge's tolerance tell a label paid for several things.
        await using var app = await StartAsync(fixture);
        var courant = await CourantAsync(app);
        var home = await PropertyApi.NewPropertyAsync(app, PropertyApi.Home(app));
        await LoanApi.CreatedAsync(await app.RawAsync(app.AdultA, HttpMethod.Post, $"{PropertyApi.Properties}/{home}/recurring-costs",
            new { category = "property_tax", amount = "600", every = new { count = 1, unit = "year" }, startsOn = "2025-10-15" }));
        await RuleAsync(app, courant, "DGFIP IMPOT FONCIER", "realestate", new ItemId(home), app.AdultA);
        var line = await AddAsync(app, courant, "a", D(10, 15), -600m, "PRLV SEPA DGFIP IMPOT FONCIER");
        var other = await AddAsync(app, courant, "b", D(10, 17), -900m, "PRLV SEPA DGFIP IMPOT FONCIER");

        Assert.Equal(1, (await PassAsync(app)).Linked);

        Assert.Equal(LinkOutcome.AsExpected, (await LinkOfAsync(app, line))!.Outcome);
        Assert.Null(await LinkOfAsync(app, other));
    }

    [Fact]
    public async Task A_line_a_person_unlinked_stays_unlinked_until_a_person_links_it()
    {
        // #837: the rule stays; it skips the line.
        await using var app = await StartAsync(fixture);
        var courant = await CourantAsync(app);
        var netflix = await MonthlyAsync(app);
        await RuleAsync(app, courant, "NETFLIX", "subscriptions", netflix, app.AdultA);
        var line = await AddAsync(app, courant, "a", D(9, 5), -12.99m);
        Assert.Equal(1, (await PassAsync(app)).Linked);

        Assert.Equal(HttpStatusCode.OK, (await app.RawAsync(app.AdultA, HttpMethod.Post, $"{BankingApi.Root}/transactions/{line}/unlink")).StatusCode);
        Assert.True((await LineAsync(app, line)).RuleDeclined);
        await using (var scope = app.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<ITransactionStore>().RequeueAsync(courant, TestContext.Current.CancellationToken);
        Assert.Equal(0, (await PassAsync(app)).Linked);
        Assert.Null(await LinkOfAsync(app, line));

        // A person's link of another line of the label applies the rule to the label's unlinked lines: not to this one.
        var next = await AddAsync(app, courant, "b", D(10, 5), -12.99m);
        Assert.Equal(HttpStatusCode.OK, (await app.RawAsync(app.AdultA, HttpMethod.Post, $"{BankingApi.Root}/transactions/{next}/link",
            new { module = "subscriptions", itemId = netflix.Value })).StatusCode);
        Assert.Null(await LinkOfAsync(app, line));

        // A person's own link still takes it, and lifts the mark.
        Assert.Equal(HttpStatusCode.OK, (await app.RawAsync(app.AdultA, HttpMethod.Post, $"{BankingApi.Root}/transactions/{line}/link",
            new { module = "subscriptions", itemId = netflix.Value })).StatusCode);
        Assert.Equal($"person:{app.AdultA.Value:D}", (await LinkOfAsync(app, line))!.DecidedBy);
        Assert.False((await LineAsync(app, line)).RuleDeclined);
    }

    /// <summary>A's private income source paying 2000.00 on the 27th of each month.</summary>
    private static object Phase(string label, string startsOn, string amount, string unit = "month")
        => new { label, startsOn, endsOn = (string?)null, netAmount = new { amount, currency = "EUR" }, every = new { count = 1, unit } };

    private static async Task<ItemId> SalaryAsync(NidApp app, string name = "Salaire Alice", params object[] more)
    {
        var created = await app.RawAsync(app.AdultA, HttpMethod.Post, "/api/v1/income/sources", new
        {
            displayName = name, kind = "salary", currency = "EUR", visibility = "private",
            owners = new[] { new { personId = app.AdultA.Value, shareBp = 10_000 } },
            phases = (object[])[Phase("CDI", "2026-01-27", "2000"), .. more],
        });
        created.EnsureSuccessStatusCode();
        return new ItemId((await JsonOf(created)).GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task A_pay_near_its_income_payment_is_proposed()
    {
        await using var app = await StartAsync(fixture);
        var courant = await CourantAsync(app);
        var salary = await SalaryAsync(app);
        var line = await AddAsync(app, courant, "a", D(10, 28), 2085.40m, "VIR SEPA ACME SALAIRE 102026");

        Assert.Equal(1, (await PassAsync(app)).Proposed);
        var payload = Assert.Single(await PendingAsync(app, app.AdultA)).GetProperty("payload");
        Assert.Equal((line, "income", salary.Value), (payload.GetProperty("transactionId").GetGuid(), payload.GetProperty("module").GetString(), payload.GetProperty("itemId").GetGuid()));
        Assert.Equal("payment:2026-10-27", payload.GetProperty("key").GetString());
    }

    [Fact]
    public async Task A_pay_with_its_13th_month_is_proposed_as_one_payment()
    {
        await using var app = await StartAsync(fixture);
        var courant = await CourantAsync(app);
        var salary = await SalaryAsync(app, "Salaire Alice", Phase("13e mois", "2026-10-27", "2000", "year"));
        var line = await AddAsync(app, courant, "a", D(10, 28), 4000.00m, "VIR SEPA ACME SALAIRE 102026");

        Assert.Equal(1, (await PassAsync(app)).Proposed);
        var payload = Assert.Single(await PendingAsync(app, app.AdultA)).GetProperty("payload");
        Assert.Equal((line, salary.Value, "payment:2026-10-27"),
            (payload.GetProperty("transactionId").GetGuid(), payload.GetProperty("itemId").GetGuid(), payload.GetProperty("key").GetString()));
    }

    [Fact]
    public async Task A_recorded_bonus_is_proposed_on_its_own_day()
    {
        await using var app = await StartAsync(fixture);
        var courant = await CourantAsync(app);
        var salary = await SalaryAsync(app);
        (await app.RawAsync(app.AdultA, HttpMethod.Post, $"/api/v1/income/sources/{salary.Value}/one-offs",
            new { occurredOn = "2026-10-15", amount = new { amount = "1500", currency = "EUR" }, note = "Prime" })).EnsureSuccessStatusCode();
        var line = await AddAsync(app, courant, "a", D(10, 16), 1500.00m, "VIR SEPA ACME PRIME 102026");

        Assert.Equal(1, (await PassAsync(app)).Proposed);
        var payload = Assert.Single(await PendingAsync(app, app.AdultA)).GetProperty("payload");
        Assert.Equal((line, salary.Value, "payment:2026-10-15"),
            (payload.GetProperty("transactionId").GetGuid(), payload.GetProperty("itemId").GetGuid(), payload.GetProperty("key").GetString()));
    }

    [Fact]
    public async Task A_pay_with_a_bonus_is_proposed_when_its_label_names_the_payer()
    {
        await using var app = await StartAsync(fixture);
        var courant = await CourantAsync(app);
        var created = await app.RawAsync(app.AdultA, HttpMethod.Post, "/api/v1/income/sources", new
        {
            displayName = "Salaire Alice", kind = "salary", currency = "EUR", visibility = "private", payerLabel = "ACME",
            owners = new[] { new { personId = app.AdultA.Value, shareBp = 10_000 } }, phases = new[] { Phase("CDI", "2026-01-27", "2000") },
        });
        created.EnsureSuccessStatusCode();
        var line = await AddAsync(app, courant, "a", D(10, 28), 3500.00m, "VIR SEPA ACME SALAIRE 102026");

        Assert.Equal(1, (await PassAsync(app)).Proposed);
        var payload = Assert.Single(await PendingAsync(app, app.AdultA)).GetProperty("payload");
        Assert.Equal((line, "payment:2026-10-27"), (payload.GetProperty("transactionId").GetGuid(), payload.GetProperty("key").GetString()));
    }

    [Fact]
    public async Task A_credit_far_from_the_pay_or_between_two_pays_is_not_proposed()
    {
        await using var app = await StartAsync(fixture);
        var courant = await CourantAsync(app);
        await SalaryAsync(app);
        await AddAsync(app, courant, "a", D(10, 28), 2500.00m, "VIR SEPA ACME PRIME 102026");
        Assert.Equal(0, (await PassAsync(app)).Proposed);

        await SalaryAsync(app, "Second emploi");
        await AddAsync(app, courant, "b", D(9, 28), 2000.00m, "VIR SEPA ACME SALAIRE 092026");
        Assert.Equal(0, (await PassAsync(app)).Proposed);
    }

    [Fact]
    public async Task A_single_candidate_is_proposed_once()
    {
        await using var app = await StartAsync(fixture);
        var courant = await CourantAsync(app);
        var netflix = await MonthlyAsync(app);
        var line = await AddAsync(app, courant, "a", D(10, 5), -12.99m);

        Assert.Equal(1, (await PassAsync(app)).Proposed);
        Assert.Equal(0, (await PassAsync(app)).Proposed);

        var proposal = Assert.Single(await PendingAsync(app, app.AdultA));
        var payload = proposal.GetProperty("payload");
        Assert.Equal((line, "subscriptions", netflix.Value, "2026-10-05"), (payload.GetProperty("transactionId").GetGuid(),
            payload.GetProperty("module").GetString(), payload.GetProperty("itemId").GetGuid(), payload.GetProperty("key").GetString()));
        Assert.Equal("Banque", proposal.GetProperty("sourceLabel").GetString());
        Assert.Null(await LinkOfAsync(app, line));
    }

    [Fact]
    public async Task A_long_history_asks_once_per_item()
    {
        await using var app = await StartAsync(fixture);
        var courant = await CourantAsync(app);
        await MonthlyAsync(app, startsOn: "2024-11-05");
        var lines = new List<Guid>();
        for (var month = new LocalDate(2024, 11, 5); month <= D(10, 5); month = month.PlusMonths(1))
            lines.Add(await AddAsync(app, courant, $"n-{month:yyyy-MM}", month, -12.99m));
        Assert.Equal(24, lines.Count);

        await PassAsync(app);

        var proposal = Assert.Single(await PendingAsync(app, app.AdultA));
        Assert.Equal(lines[^1], proposal.GetProperty("payload").GetProperty("transactionId").GetGuid());
        Assert.Equal(0, await UnreconciledAsync(app));
    }

    [Fact]
    public async Task Only_an_item_s_latest_recent_line_is_asked()
    {
        await using var app = await StartAsync(fixture);
        var courant = await CourantAsync(app);
        await MonthlyAsync(app, startsOn: "2026-01-20");
        await MonthlyAsync(app, "Spotify", startsOn: "2026-01-01", price: "9.99");
        await AddAsync(app, courant, "n-09", D(9, 20), -12.99m); // 39 days before today: within the horizon
        var latest = await AddAsync(app, courant, "n-10", D(10, 20), -12.99m);
        await AddAsync(app, courant, "s-09", D(9, 1), -9.99m, "PRLV SEPA SPOTIFY 123"); // 58 days before today

        await PassAsync(app);

        Assert.Equal(latest, Assert.Single(await PendingAsync(app, app.AdultA)).GetProperty("payload").GetProperty("transactionId").GetGuid());
        Assert.Equal(0, await UnreconciledAsync(app));
    }

    [Fact]
    public async Task A_failing_step_leaves_its_line_for_the_next_pass_and_the_others_go_on()
    {
        var failing = new FailingCards();
        await using var app = await BankingApi.StartAsync(fixture, overrides: s =>
        {
            s.AddSingleton<IClock>(new FixedClock());
            s.AddSingleton(failing);
            s.AddScoped<ITransactionStore>(sp => new FailingCardLines(ActivatorUtilities.CreateInstance<TransactionStore>(sp), failing));
        });
        var courant = await CourantAsync(app,
            BankingApi.Account("uid-2", "hash-2", null, "Carte A", "CARD"), BankingApi.Account("uid-3", "hash-3", null, "Livret A", "SVGS"));
        var (card, livret) = (await AccountAsync(app, app.AdultA, "Carte A"), await AccountAsync(app, app.AdultA, "Livret A"));
        Assert.Equal(HttpStatusCode.OK, (await app.RawAsync(app.AdultA, HttpMethod.Patch, $"{BankingApi.Root}/accounts/{card}", new { cardOfAccountId = courant })).StatusCode);
        await MonthlyAsync(app);
        await AddAsync(app, card, "c1", D(9, 20), -30m, "CB BOULANGERIE");
        var settlement = await AddAsync(app, courant, "s", D(10, 1), -30m, "CB DIFFERE");
        var debit = await AddAsync(app, courant, "t", D(10, 5), -500m, "VIR VERS LIVRET");
        await AddAsync(app, livret, "u", D(10, 6), 500m, "VIR DE COURANT");
        await AddAsync(app, livret, "n", D(10, 5), -12.99m); // no card on a savings account: step 2 never reads it
        failing.Accounts.Add(card);

        var counts = await PassAsync(app);

        Assert.Equal((2, 1), (counts.Internal, counts.Proposed));
        Assert.Equal(TransactionLinkState.Internal, (await LineAsync(app, debit)).LinkState);
        Assert.Equal(TransactionLinkState.Unlinked, (await LineAsync(app, settlement)).LinkState);
        await using var db = Db(app);
        Assert.Equal([settlement], await db.Transactions.Where(t => t.ReconciledAt == null).Select(t => t.Id).ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_failed_settlement_load_skips_step_2_only()
    {
        await using var app = await BankingApi.StartAsync(fixture, overrides: s =>
        {
            s.AddSingleton<IClock>(new FixedClock());
            s.AddScoped<ILinkStore>(sp => new FailingSettlements(ActivatorUtilities.CreateInstance<LinkStore>(sp)));
        });
        var courant = await CourantAsync(app,
            BankingApi.Account("uid-2", "hash-2", null, "Carte A", "CARD"), BankingApi.Account("uid-3", "hash-3", null, "Livret A", "SVGS"));
        var (card, livret) = (await AccountAsync(app, app.AdultA, "Carte A"), await AccountAsync(app, app.AdultA, "Livret A"));
        Assert.Equal(HttpStatusCode.OK, (await app.RawAsync(app.AdultA, HttpMethod.Patch, $"{BankingApi.Root}/accounts/{card}", new { cardOfAccountId = courant })).StatusCode);
        await MonthlyAsync(app);
        await AddAsync(app, card, "c1", D(9, 20), -30m, "CB BOULANGERIE");
        var settlement = await AddAsync(app, courant, "s", D(10, 1), -30m, "CB DIFFERE");
        var netflix = await AddAsync(app, livret, "n", D(10, 5), -12.99m);

        var counts = await PassAsync(app);

        Assert.Equal(1, counts.Proposed);
        Assert.Equal(netflix, Assert.Single(await PendingAsync(app, app.AdultA)).GetProperty("payload").GetProperty("transactionId").GetGuid());
        await using var db = Db(app);
        Assert.Equal([settlement], await db.Transactions.Where(t => t.ReconciledAt == null).Select(t => t.Id).ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_rule_its_creator_cannot_write_links_nothing()
    {
        await using var app = await StartAsync(fixture);
        var joint = await JointAsync(app);
        // A's own subscription, private: B's rule to it is stale.
        var secret = await MonthlyAsync(app, visibility: Visibility.Private);
        await RuleAsync(app, joint, "NETFLIX", "subscriptions", secret, app.AdultB);
        var line = await AddAsync(app, joint, "a", D(10, 5), -12.99m);

        var counts = await PassAsync(app);

        Assert.Equal(0, counts.Linked);
        Assert.Null(await LinkOfAsync(app, line));
        // A stale rule does not stand in the way: A, who writes the subscription, is asked.
        Assert.Equal(line, Assert.Single(await PendingAsync(app, app.AdultA)).GetProperty("payload").GetProperty("transactionId").GetGuid());
        await using var scope = app.Services.CreateAsyncScope();
        Assert.Null(Assert.Single(await scope.ServiceProvider.GetRequiredService<IRuleStore>().ByAsync(app.AdultB, TestContext.Current.CancellationToken)).LastUsedAt);
    }

    [Fact]
    public async Task Two_rules_to_different_items_link_nothing()
    {
        await using var app = await StartAsync(fixture);
        var joint = await JointAsync(app);
        var netflix = await MonthlyAsync(app);
        var other = await MonthlyAsync(app, "Netflix B", owner: app.AdultB);
        await RuleAsync(app, joint, "NETFLIX", "subscriptions", netflix, app.AdultA);
        await RuleAsync(app, joint, "NETFLIX", "subscriptions", other, app.AdultB);
        var line = await AddAsync(app, joint, "a", D(10, 5), -12.99m);

        var counts = await PassAsync(app);

        Assert.Equal((0, 0), (counts.Linked, counts.Proposed));
        Assert.Null(await LinkOfAsync(app, line));
        Assert.Equal(0, await UnreconciledAsync(app));
    }

    [Fact]
    public async Task A_rule_naming_the_contract_wins_over_a_plain_one()
    {
        // #826: a plain rule made before rules kept numbers, then one for the other contract of the same wording.
        await using var app = await StartAsync(fixture);
        var courant = await CourantAsync(app);
        var first = await MonthlyAsync(app);
        var second = await MonthlyAsync(app, "Netflix 2", price: "20.00");
        var plain = await RuleAsync(app, courant, "NETFLIX", "subscriptions", first, app.AdultA);
        var named = await RuleAsync(app, courant, "NETFLIX 222222B", "subscriptions", second, app.AdultA);
        var ofFirst = await AddAsync(app, courant, "a", D(10, 5), -12.99m, "PRLV SEPA NETFLIX 111111A");
        var ofSecond = await AddAsync(app, courant, "b", D(10, 5), -20.00m, "PRLV SEPA NETFLIX 222222B");

        Assert.Equal(2, (await PassAsync(app)).Linked);

        var a = (await LinkOfAsync(app, ofFirst))!;
        var b = (await LinkOfAsync(app, ofSecond))!;
        Assert.Equal(((ItemId?)first, $"rule:{plain.Id:D}"), (a.TargetItem, a.DecidedBy));
        Assert.Equal(((ItemId?)second, $"rule:{named.Id:D}"), (b.TargetItem, b.DecidedBy));
    }

    [Fact]
    public async Task A_rule_without_its_charge_does_not_guess_between_two_costs()
    {
        // #851: a rule made before rules kept their charge.
        await using var app = await StartAsync(fixture);
        var courant = await CourantAsync(app);
        var home = await PropertyApi.NewPropertyAsync(app, PropertyApi.Home(app));
        foreach (var (category, amount, startsOn) in new[] { ("insurance", "30", "2026-01-01"), ("energy", "200", "2026-01-05") })
            await LoanApi.CreatedAsync(await app.RawAsync(app.AdultA, HttpMethod.Post, $"{PropertyApi.Properties}/{home}/recurring-costs",
                new { category, amount, every = new { count = 1, unit = "month" }, startsOn }));
        await RuleAsync(app, courant, "ASSUREUR", "realestate", new ItemId(home), app.AdultA);
        var line = await AddAsync(app, courant, "a", D(10, 5), -30m, "PRLV SEPA ASSUREUR");

        Assert.Equal(0, (await PassAsync(app)).Linked);
        Assert.Null(await LinkOfAsync(app, line));

        // Nor once one of them is paid: what is left is no less a guess.
        Assert.Equal(HttpStatusCode.OK, (await app.RawAsync(app.AdultA, HttpMethod.Post,
            $"{BankingApi.Root}/transactions/{await AddAsync(app, courant, "b", D(10, 5), -200m, "PRLV SEPA ACME ENERGIE")}/link",
            new { module = "realestate", itemId = home })).StatusCode);
        await using (var scope = app.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<ITransactionStore>().RequeueAsync(courant, TestContext.Current.CancellationToken);
        Assert.Equal(0, (await PassAsync(app)).Linked);
    }

    [Fact]
    public async Task A_rule_without_its_charge_links_a_loan_s_instalment()
    {
        await using var app = await StartAsync(fixture);
        var courant = await CourantAsync(app);
        var body = LoanApi.Short(app);
        (body["principal"], body["totalPayments"]) = ("24000", 24);
        body["insurances"] = new[] { new { mode = "fixed_monthly", monthlyAmount = "30", startsOn = "2025-01-15", paidApart = true } };
        var loan = await LoanApi.NewAsync(app, body);
        await RuleAsync(app, courant, "ECH PRET", "realestate", new ItemId(loan), app.AdultA);
        var line = await AddAsync(app, courant, "a", D(10, 15), -1000m, "ECH PRET 111111A");

        Assert.Equal(1, (await PassAsync(app)).Linked);
        var link = (await LinkOfAsync(app, line))!;
        Assert.Equal(("2026-10-15", LinkOutcome.AsExpected), (link.TargetKey, link.Outcome));
    }

    [Fact]
    public async Task The_depositor_writes_the_target()
    {
        await using var app = await StartAsync(fixture);
        var joint = await JointAsync(app);
        var secret = await MonthlyAsync(app, visibility: Visibility.Private);
        var line = await AddAsync(app, joint, "a", D(10, 5), -12.99m);

        await PassAsync(app);

        var proposal = Assert.Single(await PendingAsync(app, app.AdultA));
        Assert.Equal((app.AdultA.Value, secret.Value), (proposal.GetProperty("createdByPersonId").GetGuid(), proposal.GetProperty("targetItemId").GetGuid()));
        Assert.Equal(line, proposal.GetProperty("payload").GetProperty("transactionId").GetGuid());
        Assert.Empty(await PendingAsync(app, app.AdultB));
    }

    [Fact]
    public async Task A_rule_linked_rent_in_the_night_proposes_its_cash_in()
    {
        await using var app = await StartAsync(fixture);
        var courant = await CourantAsync(app);
        var property = await PropertyApi.NewPropertyAsync(app, PropertyApi.Home(app, visibility: "private"));
        await LoanApi.CreatedAsync(await app.RawAsync(app.AdultA, HttpMethod.Post, $"{PropertyApi.Properties}/{property}/tenancies",
            new { label = "Bail", startsOn = "2025-01-01", rentMonthly = "750", chargesMonthly = "50" }));
        await RuleAsync(app, courant, "DUPONT LOYER", "realestate", new ItemId(property), app.AdultA);
        app.Banks.Balances[("session-code-a", "uid-1")] = [new ProviderBalance("CLBD", 1000m, "EUR", Today)];
        app.Banks.Transactions[("session-code-a", "uid-1")] = [new ProviderTransaction("r1", D(10, 5), null, 800m, "EUR", "VIR SEPA DUPONT LOYER", null, null)];

        await using (var scope = app.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<IActorAccessor>().Current = Actor.System;
            Assert.True((await scope.ServiceProvider.GetRequiredService<IInvoker>().InvokeAsync(new SyncAllCommand(), TestContext.Current.CancellationToken)).IsSuccess);
        }

        await using var db = Db(app);
        var line = (await db.Transactions.SingleAsync(cancellationToken: TestContext.Current.CancellationToken)).Id;
        Assert.Equal((LinkOutcome.Income, "rent:2026-10"), ((await LinkOfAsync(app, line))!.Outcome, (await LinkOfAsync(app, line))!.TargetKey));
        var cashIn = Assert.Single(await PendingAsync(app, app.AdultA, "realestate.add_property_flow"));
        Assert.Equal(app.AdultA.Value, cashIn.GetProperty("createdByPersonId").GetGuid());
    }

    [Fact]
    public async Task A_manual_sync_reconciles_its_accounts()
    {
        await using var app = await StartAsync(fixture);
        await CourantAsync(app);
        await MonthlyAsync(app);
        app.Banks.Balances[("session-code-a", "uid-1")] = [new ProviderBalance("CLBD", 1000m, "EUR", Today)];
        app.Banks.Transactions[("session-code-a", "uid-1")] = [new ProviderTransaction("r1", D(10, 5), null, -12.99m, "EUR", "PRLV SEPA NETFLIX 123", null, null)];

        Assert.Equal(HttpStatusCode.Accepted, (await app.RawAsync(app.AdultA, HttpMethod.Post, $"{BankingApi.Root}/sync", new { })).StatusCode);

        Assert.Single(await PendingAsync(app, app.AdultA));
        Assert.Equal(0, await UnreconciledAsync(app));
    }

    [Fact]
    public async Task A_statement_import_reconciles_its_account()
    {
        await using var app = await StartAsync(fixture);
        await MonthlyAsync(app);
        var ofx = Encoding.UTF8.GetBytes($"""
            <?xml version="1.0" encoding="UTF-8"?>
            <?OFX OFXHEADER="200" VERSION="211" SECURITY="NONE" OLDFILEUID="NONE" NEWFILEUID="NONE"?>
            <OFX><BANKMSGSRSV1><STMTTRNRS><STMTRS>
            <CURDEF>EUR</CURDEF>
            <BANKACCTFROM><ACCTID>{Iban}</ACCTID><ACCTTYPE>CHECKING</ACCTTYPE></BANKACCTFROM>
            <BANKTRANLIST><DTSTART>20261005</DTSTART><DTEND>20261005</DTEND>
            <STMTTRN><TRNTYPE>OTHER</TRNTYPE><DTPOSTED>20261005</DTPOSTED><TRNAMT>-12.99</TRNAMT><FITID>F1</FITID><NAME>PRLV SEPA NETFLIX 123</NAME></STMTTRN>
            </BANKTRANLIST>
            </STMTRS></STMTTRNRS></BANKMSGSRSV1></OFX>
            """);

        var imported = await app.RawContentAsync(app.AdultA, HttpMethod.Post, BankingApi.Root + "/statements",
            DocumentApi.Multipart(ofx, "fileName=releve.ofx&confirm=true&keepProbablyKnown=false"));

        Assert.True(imported.IsSuccessStatusCode, await imported.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Single(await PendingAsync(app, app.AdultA));
        Assert.Equal(0, await UnreconciledAsync(app));
    }

    [Fact]
    public async Task A_nid_data_import_proposes_nothing()
    {
        await using var app = await StartAsync(fixture);
        await MonthlyAsync(app);
        var file = new Dictionary<string, string>
        {
            ["persons"] = """[{"ref":"adult-1","kind":"adult","display_name":"A"}]""",
            ["bank_accounts"] = """[{"ref":"courant","name":"Courant","kind":"checking","currency":"EUR","owner_ref":"adult-1"}]""",
            ["bank_transactions"] = """[{"account_ref":"courant","provider_ref":"r-1","fingerprint":"x","booked_on":"2026-10-05","amount":"-12.99","currency":"EUR","label":"PRLV SEPA NETFLIX 123","fetched_via":"api"}]""",
        };

        var (report, _) = await BankImportTests.ImportAsync(app, app.AdultA, file);
        var counts = await PassAsync(app);

        Assert.Equal("committed", report.GetProperty("state").GetString());
        Assert.Equal(0, counts.Proposed);
        Assert.Empty(await PendingAsync(app, app.AdultA));
        Assert.Equal(0, await UnreconciledAsync(app));
    }

    /// <summary>A's « Courant A » on A's shared envelope: B reads it, only A writes it.</summary>
    private static async Task<Guid> ReadByBAsync(NidApp app)
    {
        var courant = await CourantAsync(app);
        var envelope = await app.NewEnvelopeAsync("Commun A", Visibility.Shared, (app.AdultA, 10_000));
        Assert.Equal(HttpStatusCode.OK, (await app.RawAsync(app.AdultA, HttpMethod.Patch, $"{BankingApi.Root}/accounts/{courant}", new { envelopeId = envelope.Value })).StatusCode);
        return courant;
    }

    [Fact]
    public async Task A_shared_item_paid_from_a_private_account_is_not_proposed()
    {
        await using var app = await StartAsync(fixture);
        var courant = await CourantAsync(app);
        await MonthlyAsync(app, visibility: Visibility.Shared); // B reads it, not « Courant A »
        var line = await AddAsync(app, courant, "a", D(10, 5), -12.99m);

        var counts = await PassAsync(app);

        Assert.Equal(0, counts.Proposed);
        Assert.Empty(await PendingAsync(app, app.AdultA));
        Assert.Empty(await PendingAsync(app, app.AdultB));
        Assert.Null(await LinkOfAsync(app, line));
    }

    [Fact]
    public async Task A_rule_on_a_private_account_links_a_shared_item_without_telling_B()
    {
        await using var app = await StartAsync(fixture);
        var courant = await CourantAsync(app);
        var netflix = await MonthlyAsync(app, visibility: Visibility.Shared);
        await RuleAsync(app, courant, "NETFLIX", "subscriptions", netflix, app.AdultA);
        var line = await AddAsync(app, courant, "a", D(10, 5), -13.99m);

        await PassAsync(app);

        Assert.Equal(LinkOutcome.PriceDiffers, (await LinkOfAsync(app, line))!.Outcome);
        Assert.Empty(await PendingAsync(app, app.AdultA, "subscriptions.change_price"));
        Assert.Empty(await PendingAsync(app, app.AdultB, "subscriptions.change_price"));
        // The rule and the link are A's account's: the subscription's history, which B reads, shows neither.
        var history = await JsonOf(await app.RawAsync(app.AdultB, HttpMethod.Get, $"/api/v1/platform/audit/items/{netflix.Value}"));
        Assert.DoesNotContain(history.GetProperty("entries").EnumerateArray(), e => e.GetProperty("entity").GetString()!.StartsWith("banking.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Two_adults_private_accounts_never_pair()
    {
        await using var app = await StartAsync(fixture);
        var courant = await CourantAsync(app);
        await BankingApi.ConnectAsync(app, app.AdultB, "code-b", BankingApi.Account("uid-b", "hash-b", null, "Courant B"));
        var ofB = await AccountAsync(app, app.AdultB, "Courant B");
        var debit = await AddAsync(app, courant, "a", D(10, 5), -13.49m);
        var credit = await AddAsync(app, ofB, "b", D(10, 6), 13.49m, "VIR VENTE VELO");

        var counts = await PassAsync(app);

        Assert.Equal(0, counts.Internal);
        Assert.Equal((TransactionLinkState.Unlinked, TransactionLinkState.Unlinked), ((await LineAsync(app, debit)).LinkState, (await LineAsync(app, credit)).LinkState));
    }

    [Fact]
    public async Task A_card_line_never_pairs()
    {
        await using var app = await StartAsync(fixture);
        var courant = await CourantAsync(app, BankingApi.Account("uid-2", "hash-2", null, "Carte A", "CARD"), BankingApi.Account("uid-3", "hash-3", null, "Livret A", "SVGS"));
        var card = await AccountAsync(app, app.AdultA, "Carte A");
        var livret = await AccountAsync(app, app.AdultA, "Livret A");
        Assert.Equal(HttpStatusCode.OK, (await app.RawAsync(app.AdultA, HttpMethod.Patch, $"{BankingApi.Root}/accounts/{card}", new { cardOfAccountId = courant })).StatusCode);
        var debit = await AddAsync(app, livret, "l", D(10, 5), -50m, "VIR VERS COURANT");
        var refund = await AddAsync(app, card, "c", D(10, 6), 50m, "AVOIR BOUTIQUE");

        var counts = await PassAsync(app);

        Assert.Equal(0, counts.Internal);
        Assert.Equal((TransactionLinkState.Unlinked, TransactionLinkState.Unlinked), ((await LineAsync(app, debit)).LinkState, (await LineAsync(app, refund)).LinkState));
    }

    [Fact]
    public async Task A_rule_whose_creator_only_reads_the_account_links_nothing()
    {
        await using var app = await StartAsync(fixture);
        var courant = await ReadByBAsync(app);
        var ofB = await MonthlyAsync(app, "Netflix B", Visibility.Private, owner: app.AdultB);
        await RuleAsync(app, courant, "NETFLIX", "subscriptions", ofB, app.AdultB);
        var line = await AddAsync(app, courant, "a", D(10, 5), -12.99m);

        var counts = await PassAsync(app);

        Assert.Equal(0, counts.Linked);
        Assert.Null(await LinkOfAsync(app, line));
    }

    [Fact]
    public async Task A_reader_who_does_not_write_the_account_is_not_asked()
    {
        await using var app = await StartAsync(fixture);
        var courant = await ReadByBAsync(app);
        await MonthlyAsync(app, "Netflix B", Visibility.Private, owner: app.AdultB);
        await AddAsync(app, courant, "a", D(10, 5), -12.99m);

        var counts = await PassAsync(app);

        Assert.Equal(0, counts.Proposed);
        Assert.Empty(await PendingAsync(app, app.AdultB));
    }

    [Fact]
    public async Task A_manual_sync_proposes_the_cash_in_of_B_rule_as_B()
    {
        await using var app = await StartAsync(fixture);
        var joint = await JointAsync(app);
        // B's rental, shared: A reads it but does not write it.
        var property = await PropertyApi.NewPropertyAsync(app, PropertyApi.Home(app, "Studio", "shared", app.AdultB), app.AdultB);
        await LoanApi.CreatedAsync(await app.RawAsync(app.AdultB, HttpMethod.Post, $"{PropertyApi.Properties}/{property}/tenancies",
            new { label = "Bail", startsOn = "2025-01-01", rentMonthly = "750", chargesMonthly = "50" }));
        await RuleAsync(app, joint, "DUPONT LOYER", "realestate", new ItemId(property), app.AdultB);
        app.Banks.Balances[("session-code-a", "uid-a")] = [new ProviderBalance("CLBD", 1000m, "EUR", Today)];
        app.Banks.Transactions[("session-code-a", "uid-a")] = [new ProviderTransaction("r1", D(10, 5), null, 800m, "EUR", "VIR SEPA DUPONT LOYER", null, null)];

        Assert.Equal(HttpStatusCode.Accepted, (await app.RawAsync(app.AdultA, HttpMethod.Post, $"{BankingApi.Root}/sync", new { })).StatusCode);

        var cashIn = Assert.Single(await PendingAsync(app, app.AdultB, "realestate.add_property_flow"));
        Assert.Equal((app.AdultB.Value, property), (cashIn.GetProperty("createdByPersonId").GetGuid(), cashIn.GetProperty("targetItemId").GetGuid()));
    }

    /// <summary>The link store, but the card settlements cannot be read.</summary>
    private sealed class FailingSettlements(ILinkStore inner) : ILinkStore
    {
        public Task<IReadOnlyList<(BankLink Link, BankTransaction Line)>> OutcomeSinceAsync(LinkOutcome outcome, LocalDate since, CancellationToken ct)
            => outcome == LinkOutcome.CardSettlement
                ? throw new InvalidOperationException("The settlements cannot be read.")
                : inner.OutcomeSinceAsync(outcome, since, ct);

        public Task<IReadOnlyDictionary<Guid, BankLink>> ForTransactionsAsync(IReadOnlyCollection<Guid> transactions, CancellationToken ct)
            => inner.ForTransactionsAsync(transactions, ct);

        public Task<IReadOnlyList<(BankLink Link, BankTransaction Line)>> ForItemsAsync(IReadOnlyCollection<ItemId> items, CancellationToken ct)
            => inner.ForItemsAsync(items, ct);

        public Task<IReadOnlyDictionary<Guid, Guid>> EchoAccountsAsync(IReadOnlyCollection<Guid> cardLines, CancellationToken ct)
            => inner.EchoAccountsAsync(cardLines, ct);

        public Task SetAsync(BankLink link, TransactionLinkState state, CancellationToken ct, string? categoryKey = null)
            => inner.SetAsync(link, state, ct, categoryKey);

        public Task SetManyAsync(IReadOnlyList<LinkWrite> writes, CancellationToken ct) => inner.SetManyAsync(writes, ct);

        public Task ClearAsync(Guid transaction, TransactionLinkState state, CancellationToken ct) => inner.ClearAsync(transaction, state, ct);

        public Task<bool> FlowTakenAsync(Guid flowId, CancellationToken ct) => inner.FlowTakenAsync(flowId, ct);
    }

    /// <summary>The card accounts whose lines cannot be read.</summary>
    private sealed class FailingCards
    {
        public HashSet<Guid> Accounts { get; } = [];
    }

    /// <summary>The store, but reading the lines of a <see cref="FailingCards"/> account throws.</summary>
    private sealed class FailingCardLines(ITransactionStore inner, FailingCards failing) : ITransactionStore
    {
        public Task<IReadOnlyList<BankTransaction>> ListAsync(
            IReadOnlyList<Guid> accounts, LocalDate? from, LocalDate? to, int skip, int take, CancellationToken ct, string? state = null,
            IReadOnlyList<Guid>? readable = null, bool uncategorised = false, string? normalizedLabel = null)
            => accounts.Any(failing.Accounts.Contains)
                ? throw new InvalidOperationException("The card's lines cannot be read.")
                : inner.ListAsync(accounts, from, to, skip, take, ct, state, readable, uncategorised, normalizedLabel);

        public Task<TransactionWrite> AddAsync(Guid account, IReadOnlyList<NewBankTransaction> lines, CancellationToken ct, bool reconciled = false)
            => inner.AddAsync(account, lines, ct, reconciled);

        public Task<LocalDate?> LatestBookedOnAsync(Guid account, string? fetchedVia, CancellationToken ct) => inner.LatestBookedOnAsync(account, fetchedVia, ct);

        public Task<bool> HasFetchedViaAsync(Guid account, string fetchedVia, CancellationToken ct) => inner.HasFetchedViaAsync(account, fetchedVia, ct);

        public Task<IReadOnlyList<BankTransaction>> NearAsync(Guid account, IReadOnlyList<(LocalDate BookedOn, decimal Amount)> lines, CancellationToken ct)
            => inner.NearAsync(account, lines, ct);

        public Task<IReadOnlyList<BankTransaction>> UnreconciledAsync(IReadOnlyCollection<Guid>? accounts, CancellationToken ct) => inner.UnreconciledAsync(accounts, ct);

        public Task<IReadOnlyList<BankTransaction>> UnlinkedBetweenAsync(LocalDate from, LocalDate to, CancellationToken ct) => inner.UnlinkedBetweenAsync(from, to, ct);

        public Task<BankTransaction?> FindAsync(Guid id, CancellationToken ct) => inner.FindAsync(id, ct);

        public Task MarkReconciledAsync(IReadOnlyCollection<Guid> ids, Instant at, CancellationToken ct) => inner.MarkReconciledAsync(ids, at, ct);

        public Task RequeueAsync(Guid account, CancellationToken ct) => inner.RequeueAsync(account, ct);

        public Task<IReadOnlyList<BankTransaction>> UncategorisedLinkedAsync(Guid? after, int take, CancellationToken ct) => inner.UncategorisedLinkedAsync(after, take, ct);
        public Task<int> PurgeBookedBeforeAsync(LocalDate before, IReadOnlyCollection<Guid> keep, CancellationToken ct) => inner.PurgeBookedBeforeAsync(before, keep, ct);

        public Task<IReadOnlyList<Guid>> PurgeableBeforeAsync(LocalDate before, CancellationToken ct) => inner.PurgeableBeforeAsync(before, ct);

        public Task<IReadOnlyList<BankTransaction>> FindManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) => inner.FindManyAsync(ids, ct);

        public Task<IReadOnlyList<Guid>> IdsOfAsync(IReadOnlyCollection<Guid> accounts, CancellationToken ct) => inner.IdsOfAsync(accounts, ct);

        public Task<IReadOnlyList<SpendingSum>> SpendingAsync(IReadOnlyList<Guid> accounts, LocalDate from, LocalDate to, CancellationToken ct, bool withLinked = true)
            => inner.SpendingAsync(accounts, from, to, ct, withLinked);

        public Task<(IReadOnlyList<(BankTransaction Line, IReadOnlyList<Guid> PartIds, decimal Amount)> Items, int Count)> SpendingLinesAsync(
            IReadOnlyList<Guid> accounts, IReadOnlyList<Guid> categories, bool uncategorised, LocalDate from, LocalDate to, int skip, int take, CancellationToken ct)
            => inner.SpendingLinesAsync(accounts, categories, uncategorised, from, to, skip, take, ct);

        public Task<LocalDate?> EarliestBookedOnAsync(IReadOnlyList<Guid> accounts, CancellationToken ct) => inner.EarliestBookedOnAsync(accounts, ct);

        public Task<(IReadOnlyList<BankTransaction> Items, int Total, IReadOnlyList<SpendingSum> Sums)> OperationsAsync(
            IReadOnlyList<Guid> readable, Nid.Banking.Application.Operations.OperationFilter filter, IReadOnlyList<Guid> categories, int skip, int take, CancellationToken ct)
            => inner.OperationsAsync(readable, filter, categories, skip, take, ct);

        public Task<IReadOnlyList<Guid>> OperationCategoriesAsync(IReadOnlyList<Guid> accounts, CancellationToken ct) => inner.OperationCategoriesAsync(accounts, ct);

        public Task<IReadOnlyList<CategoryUse>> CategoryUseAsync(IReadOnlyList<Guid> accounts, LocalDate from, CancellationToken ct) => inner.CategoryUseAsync(accounts, from, ct);
    }
}
