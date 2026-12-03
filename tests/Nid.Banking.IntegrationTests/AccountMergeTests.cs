using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nid.Banking.Application.Sync;
using Nid.Banking.Contracts;
using Nid.Banking.Infrastructure.Persistence;
using Nid.Core.Contracts;
using Nid.Platform.Contracts;
using Nid.TestSupport;
using NodaTime;
using UnambitiousFx.Synapse.Abstractions;
using static Nid.TestSupport.DocumentApi;

namespace Nid.Banking.IntegrationTests;

/// <summary>#873: a « Relevé » account fed by statement files alone, merged into the synced account its files belong to.</summary>
public class AccountMergeTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string Iban = "FR7630006000011234567890189";
    private const string OtherIban = "FR7610107001011234567890129";
    private const string Kind = "banking.transaction";

    private static readonly Instant Now = new LocalDate(2026, 10, 29).At(new LocalTime(10, 0)).InUtc().ToInstant();

    private sealed class FixedClock : IClock
    {
        public Instant GetCurrentInstant() => Now;
    }

    private static LocalDate D(int month, int day) => new(2026, month, day);

    private static BankingDbContext Db(NidApp app) => new(new DbContextOptionsBuilder<BankingDbContext>().Configure(app.ConnectionString).Options);

    /// <summary>
    /// A's « Courant A » synced (api-1, api-2), a dollar account and a card; B's own account; and A's « Relevé ·5678 » from a file without an IBAN:
    /// F1 is api-1 exactly, F2 api-2 under another label (D23), F3 the file's own.
    /// </summary>
    private sealed record Setup(NidApp App, Guid Synced, Guid Releve, Guid Dollars, Guid Card, Guid OfB, byte[] File) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => App.DisposeAsync();
    }

    private static async Task<Setup> StartAsync(PostgresFixture fixture)
    {
        var app = await BankingApi.StartAsync(fixture, overrides: s => s.AddSingleton<IClock>(new FixedClock()));
        await BankingApi.ConnectAsync(app, app.AdultA, "code-a", BankingApi.Account("uid-1", "hash-1", Iban, "Courant A"),
            BankingApi.Account("uid-2", "hash-2", OtherIban, "Courant dollars", currency: "USD"), BankingApi.Account("uid-3", "hash-3", null, "Carte A", type: "CARD"));
        await BankingApi.ConnectAsync(app, app.AdultB, "code-b", BankingApi.Account("uid-b", "hash-b", "FR7630004000031234567890143", "Compte de B"));
        foreach (var uid in new[] { "uid-1", "uid-2", "uid-3" })
            app.Banks.Balances[("session-code-a", uid)] = [new ProviderBalance("CLBD", 100m, uid == "uid-2" ? "USD" : "EUR", D(10, 28))];
        app.Banks.Transactions[("session-code-a", "uid-1")] =
        [
            new("api-1", D(10, 12), null, -13.49m, "EUR", "CARTE X1234 11/10 AMAZON EU SARL", null, null),
            new("api-2", D(10, 15), null, -84.20m, "EUR", "PRLV SEPA EDF CLIENTS PARTICULIERS ECHEANCE OCTOBRE", null, null),
        ];
        await using (var scope = app.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<IActorAccessor>().Current = Actor.System;
            await scope.ServiceProvider.GetRequiredService<IInvoker>().InvokeAsync(new SyncAllCommand(), TestContext.Current.CancellationToken);
        }
        var file = Ofx("00012345678");
        var imported = await app.RawContentAsync(app.AdultA, HttpMethod.Post, BankingApi.Root + "/statements",
            DocumentApi.Multipart(file, "fileName=releve.ofx&confirm=true&keepProbablyKnown=false"));
        Assert.True(imported.StatusCode == HttpStatusCode.OK, await imported.Content.ReadAsStringAsync());
        await using var db = Db(app);
        var ids = await db.Accounts.ToDictionaryAsync(a => a.Name, a => a.Id, TestContext.Current.CancellationToken);
        return new Setup(app, ids["Courant A"], ids["Relevé ·5678"], ids["Courant dollars"], ids["Carte A"], ids["Compte de B"], file);
    }

    private static byte[] Ofx(string account)
    {
        (string FitId, LocalDate On, decimal Amount, string Name)[] lines =
        [
            ("F1", D(10, 12), -13.49m, "CARTE X1234 11/10 AMAZON EU SARL"),
            ("F2", D(10, 15), -84.20m, "PRLV SEPA EDF CLIENTS PARTICULIE"),
            ("F3", D(10, 27), 2450m, "VIR SEPA SOCIETE EXEMPLE SAS"),
        ];
        static string Day(LocalDate d) => d.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var entries = string.Concat(lines.Select(l =>
            $"<STMTTRN><TRNTYPE>OTHER</TRNTYPE><DTPOSTED>{Day(l.On)}</DTPOSTED><TRNAMT>{l.Amount.ToString(CultureInfo.InvariantCulture)}</TRNAMT>"
            + $"<FITID>{l.FitId}</FITID><NAME>{l.Name}</NAME></STMTTRN>"));
        return Encoding.UTF8.GetBytes($"""
            <?xml version="1.0" encoding="UTF-8"?>
            <?OFX OFXHEADER="200" VERSION="211" SECURITY="NONE" OLDFILEUID="NONE" NEWFILEUID="NONE"?>
            <OFX><BANKMSGSRSV1><STMTTRNRS><STMTRS>
            <CURDEF>EUR</CURDEF>
            <BANKACCTFROM><ACCTID>{account}</ACCTID><ACCTTYPE>CHECKING</ACCTTYPE></BANKACCTFROM>
            <BANKTRANLIST><DTSTART>20261012</DTSTART><DTEND>20261027</DTEND>{entries}</BANKTRANLIST>
            <LEDGERBAL><BALAMT>1234.56</BALAMT><DTASOF>20261028</DTASOF></LEDGERBAL>
            </STMTRS></STMTTRNRS></BANKMSGSRSV1></OFX>
            """);
    }

    private static Task<HttpResponseMessage> MergeAsync(NidApp app, PersonId person, Guid account, Guid? into, bool confirm, bool keep = false)
        => app.RawAsync(person, HttpMethod.Post, $"{BankingApi.Root}/accounts/{account}/merge", new { intoAccountId = into, confirm, keepProbablyKnown = keep });

    private static async Task<JsonElement> MergedAsync(NidApp app, Guid account, Guid? into, bool confirm, bool keep = false)
    {
        var response = await MergeAsync(app, app.AdultA, account, into, confirm, keep);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await BankingApi.JsonAsync(response);
    }

    private static (int Moved, int Known, int Probably, bool Written) Counts(JsonElement view)
        => (view.GetProperty("movedCount").GetInt32(), view.GetProperty("knownCount").GetInt32(), view.GetProperty("probablyKnownCount").GetInt32(),
            view.GetProperty("written").GetBoolean());

    private static async Task<Dictionary<string, Guid>> LinesAsync(NidApp app)
    {
        await using var db = Db(app);
        return await db.Transactions.ToDictionaryAsync(t => t.ProviderRef, t => t.Id, TestContext.Current.CancellationToken);
    }

    private static async Task SendAsync(NidApp app, HttpMethod method, string path, object body)
    {
        var response = await app.RawAsync(app.AdultA, method, BankingApi.Root + path, body);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<Guid[]> ReceiptTargetsAsync(NidApp app, Guid document)
        => [.. (await JsonAsync(await GetAsync(app, app.AdultA, document))).GetProperty("document").GetProperty("links").EnumerateArray()
            .Select(l => l.GetProperty("targetId").GetGuid())];

    [Fact]
    public async Task Without_a_target_the_accounts_offered_are_those_of_its_kind_and_currency_the_person_writes_and_a_preview_writes_nothing()
    {
        await using var s = await StartAsync(fixture);
        var accounts = (await BankingApi.AccountsAsync(s.App, s.App.AdultA)).EnumerateArray().ToDictionary(a => a.GetProperty("id").GetGuid());
        Assert.Equal((true, false), (accounts[s.Releve].GetProperty("statementOnly").GetBoolean(), accounts[s.Synced].GetProperty("statementOnly").GetBoolean()));

        var offered = await MergedAsync(s.App, s.Releve, null, confirm: false);
        Assert.Equal([s.Synced], offered.GetProperty("accounts").EnumerateArray().Select(a => a.GetProperty("id").GetGuid()));
        Assert.Equal((0, 0, 0, false), Counts(offered));

        // F1 is api-1 exactly, D23 holds F2 back for api-2, F3 moves.
        var preview = await MergedAsync(s.App, s.Releve, s.Synced, confirm: false);
        Assert.Equal((1, 1, 1, false), Counts(preview));
        Assert.Equal(s.Synced, preview.GetProperty("into").GetGuid());
        await using var db = Db(s.App);
        Assert.Equal(3, await db.Transactions.CountAsync(t => t.AccountId == s.Releve, TestContext.Current.CancellationToken));
        Assert.True(await db.Accounts.AnyAsync(a => a.Id == s.Releve, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Merging_moves_the_lines_with_what_the_household_put_on_them_drops_the_duplicates_and_deletes_the_account()
    {
        await using var s = await StartAsync(fixture);
        var app = s.App;
        var lines = await LinesAsync(app);
        Guid category, item = Guid.NewGuid();
        await using (var db = Db(app))
            category = (await db.Categories.SingleAsync(c => c.Key == "food.groceries", TestContext.Current.CancellationToken)).Id;
        // F3 moves with its note, split, receipt and link; F2 (dropped) hands api-2 its note and category; F1 (dropped) leaves api-1 its own note.
        await SendAsync(app, HttpMethod.Put, $"/transactions/{lines["F3"]}/note", new { note = "Prime" });
        await SendAsync(app, HttpMethod.Put, $"/transactions/{lines["F3"]}/split",
            new { parts = new[] { new { amount = "1000", note = "Salaire" }, new { amount = "1450", note = "Prime" } } });
        await SendAsync(app, HttpMethod.Put, $"/transactions/{lines["F2"]}/note", new { note = "Facture" });
        await SendAsync(app, HttpMethod.Put, $"/transactions/{lines["F2"]}/category", new { categoryId = category });
        await SendAsync(app, HttpMethod.Put, $"/transactions/{lines["F1"]}/note", new { note = "Celle du relevé" });
        await SendAsync(app, HttpMethod.Put, $"/transactions/{lines["api-1"]}/note", new { note = "Celle de la banque" });
        var kept = await UploadedAsync(app, app.AdultA, Pdf, $"fileName=fiche.pdf&targetKind={Kind}&targetId={lines["F3"]}&role=receipt");
        var handed = await UploadedAsync(app, app.AdultA, [.. Pdf, .. "%autre\n"u8.ToArray()], $"fileName=ticket.pdf&targetKind={Kind}&targetId={lines["F1"]}&role=receipt");
        await using (var db = Db(app))
        {
            var f3 = await db.Transactions.SingleAsync(t => t.Id == lines["F3"], TestContext.Current.CancellationToken);
            f3.LinkState = "linked";
            db.Links.Add(new LinkRow { TransactionId = f3.Id, TargetModule = "subscriptions", TargetItemId = item, Outcome = "as_expected", DecidedBy = "person:x", DecidedAt = Now });
            db.Rules.Add(new RuleRow { Id = Guid.NewGuid(), AccountId = s.Releve, LabelStem = "VIR SEPA SOCIETE", TargetModule = "subscriptions", TargetItemId = item, CreatedByPersonId = app.AdultA.Value, CreatedAt = Now });
            db.CategoryRules.Add(new CategoryRuleRow { Id = Guid.NewGuid(), Pattern = "SOCIETE EXEMPLE", AccountId = s.Releve, CategoryId = category, CreatedByPersonId = app.AdultA.Value, CreatedAt = Now });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        Assert.Equal((1, 1, 1, true), Counts(await MergedAsync(app, s.Releve, s.Synced, confirm: true)));

        await using (var db = Db(app))
        {
            var ct = TestContext.Current.CancellationToken;
            Assert.False(await db.Accounts.AnyAsync(a => a.Id == s.Releve, ct));
            Assert.False(await db.Balances.AnyAsync(b => b.AccountId == s.Releve, ct));
            var stored = await db.Transactions.Where(t => t.AccountId == s.Synced).ToDictionaryAsync(t => t.ProviderRef, ct);
            Assert.Equal(["F3", "api-1", "api-2"], stored.Keys.Order(StringComparer.Ordinal));
            Assert.Equal((lines["F3"], "Prime", "split", "linked"), (stored["F3"].Id, stored["F3"].Note, stored["F3"].CategorySource, stored["F3"].LinkState));
            Assert.Equal(2, await db.TransactionParts.CountAsync(p => p.TransactionId == lines["F3"], ct));
            Assert.Equal(item, (await db.Links.SingleAsync(l => l.TransactionId == lines["F3"], ct)).TargetItemId);
            Assert.Equal(("Facture", category, "hand"), (stored["api-2"].Note, stored["api-2"].CategoryId, stored["api-2"].CategorySource));
            Assert.Equal("Celle de la banque", stored["api-1"].Note);
            Assert.Equal([s.Synced], await db.Rules.Select(r => r.AccountId).ToListAsync(ct));
            Assert.Equal([(Guid?)s.Synced], await db.CategoryRules.Select(r => r.AccountId).ToListAsync(ct));
        }
        Assert.Equal([lines["F3"]], await ReceiptTargetsAsync(app, kept));
        Assert.Equal([lines["api-1"]], await ReceiptTargetsAsync(app, handed));

        // The file's key went with the lines: its next import goes into the synced account without asking.
        var again = await BankingApi.JsonAsync(await app.RawContentAsync(app.AdultA, HttpMethod.Post, BankingApi.Root + "/statements",
            DocumentApi.Multipart(s.File, "fileName=releve.ofx&confirm=false&keepProbablyKnown=false")));
        Assert.Equal((false, s.Synced, 0), (again.GetProperty("newAccount").GetBoolean(), again.GetProperty("accountId").GetGuid(), again.GetProperty("accounts").GetArrayLength()));
        Assert.Equal(0, again.GetProperty("newCount").GetInt32());

        // Audited with counts only.
        await using var platform = PostgresFixture.NewPlatformContext(app.ConnectionString);
        var entry = await platform.AuditLog.SingleAsync(r => r.Action == SecurityEventNames.BankAccountMerged, TestContext.Current.CancellationToken);
        Assert.Equal(new Dictionary<string, string>
        {
            ["account"] = s.Releve.ToString(), ["into"] = s.Synced.ToString(), ["moved"] = "1", ["known"] = "1", ["probably_known"] = "1", ["kept"] = "false",
        }, JsonSerializer.Deserialize<Dictionary<string, string>>(entry.Data));
        foreach (var secret in new[] { "AMAZON", "EDF", "2450", "Prime", "0189" })
            Assert.DoesNotContain(secret, entry.Data, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_dropped_line_hands_an_unlinked_twin_its_link_and_its_declined_rule()
    {
        await using var s = await StartAsync(fixture);
        var lines = await LinesAsync(s.App);
        var item = Guid.NewGuid();
        await using (var db = Db(s.App))
        {
            // F2 (api-2's probable twin) linked by a person; F1 (api-1's exact twin) unlinked by one, so no rule links it again (#837).
            (await db.Transactions.SingleAsync(t => t.Id == lines["F2"], TestContext.Current.CancellationToken)).LinkState = "linked";
            db.Links.Add(new LinkRow { TransactionId = lines["F2"], TargetModule = "subscriptions", TargetItemId = item, Outcome = "as_expected", DecidedBy = "person:x", DecidedAt = Now });
            (await db.Transactions.SingleAsync(t => t.Id == lines["F1"], TestContext.Current.CancellationToken)).RuleDeclined = true;
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        Assert.Equal((1, 1, 1, true), Counts(await MergedAsync(s.App, s.Releve, s.Synced, confirm: true)));

        await using var after = Db(s.App);
        var stored = await after.Transactions.Where(t => t.AccountId == s.Synced).ToDictionaryAsync(t => t.ProviderRef, TestContext.Current.CancellationToken);
        Assert.Equal(("linked", item), (stored["api-2"].LinkState, (await after.Links.SingleAsync(l => l.TransactionId == lines["api-2"], TestContext.Current.CancellationToken)).TargetItemId));
        Assert.Equal(("unlinked", true), (stored["api-1"].LinkState, stored["api-1"].RuleDeclined));
    }

    [Fact]
    public async Task A_dropped_ignored_line_leaves_its_twin_ignored()
    {
        await using var s = await StartAsync(fixture);
        var lines = await LinesAsync(s.App);
        await SendAsync(s.App, HttpMethod.Post, $"/transactions/{lines["F1"]}/ignore", new { });

        Assert.Equal((1, 1, 1, true), Counts(await MergedAsync(s.App, s.Releve, s.Synced, confirm: true)));

        await using var db = Db(s.App);
        Assert.Equal("ignored", (await db.Transactions.SingleAsync(t => t.Id == lines["api-1"], TestContext.Current.CancellationToken)).LinkState);
    }

    [Fact]
    public async Task Kept_probable_duplicates_move_with_the_others()
    {
        await using var s = await StartAsync(fixture);
        var lines = await LinesAsync(s.App);

        Assert.Equal((2, 1, 1, true), Counts(await MergedAsync(s.App, s.Releve, s.Synced, confirm: true, keep: true)));

        await using var db = Db(s.App);
        Assert.Equal([lines["F2"], lines["F3"]], await db.Transactions.Where(t => t.AccountId == s.Synced && t.FetchedVia == "file").OrderBy(t => t.ProviderRef)
            .Select(t => t.Id).ToListAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_source_on_an_envelope_or_fed_by_a_bank_and_a_target_of_another_kind_or_currency_or_unwritable_are_refused()
    {
        await using var s = await StartAsync(fixture);
        var app = s.App;

        foreach (var confirm in new[] { false, true })
        {
            await BankingApi.AssertRefusedAsync(await MergeAsync(app, app.AdultA, s.Releve, s.Dollars, confirm), HttpStatusCode.UnprocessableEntity, BankingCodes.CurrencyMismatch);
            await BankingApi.AssertRefusedAsync(await MergeAsync(app, app.AdultA, s.Releve, s.Card, confirm), HttpStatusCode.UnprocessableEntity, BankingCodes.MergeTarget);
            await BankingApi.AssertRefusedAsync(await MergeAsync(app, app.AdultA, s.Releve, s.Releve, confirm), HttpStatusCode.UnprocessableEntity, BankingCodes.MergeTarget);
            await BankingApi.AssertRefusedAsync(await MergeAsync(app, app.AdultA, s.Releve, s.OfB, confirm), HttpStatusCode.NotFound, BankingCodes.AccountNotFound);
            await BankingApi.AssertRefusedAsync(await MergeAsync(app, app.AdultA, s.Synced, s.Releve, confirm), HttpStatusCode.UnprocessableEntity, BankingCodes.MergeSource);
            await BankingApi.AssertRefusedAsync(await MergeAsync(app, app.AdultB, s.Releve, s.OfB, confirm), HttpStatusCode.NotFound, BankingCodes.AccountNotFound);
        }
        var envelope = await app.NewEnvelopeAsync("Courant", app.AdultA, Visibility.Private);
        var associated = await app.RawAsync(app.AdultA, HttpMethod.Patch, $"{BankingApi.Root}/accounts/{s.Releve}", new { envelopeId = envelope.Value });
        Assert.True(associated.StatusCode == HttpStatusCode.OK, await associated.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        await BankingApi.AssertRefusedAsync(await MergeAsync(app, app.AdultA, s.Releve, s.Synced, true), HttpStatusCode.UnprocessableEntity, BankingCodes.MergeEnvelope);

        await using var db = Db(app);
        Assert.Equal(3, await db.Transactions.CountAsync(t => t.AccountId == s.Releve, TestContext.Current.CancellationToken));
    }
}
