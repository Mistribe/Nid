using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Nid.Core.Contracts;
using Nid.Platform.Contracts;
using Nid.RealEstate.Application;
using Nid.RealEstate.Application.Dvf;
using Nid.RealEstate.Contracts;
using Nid.TestSupport;
using NodaTime;
using static Nid.TestSupport.LoanApi;
using static Nid.TestSupport.PropertyApi;

namespace Nid.RealEstate.IntegrationTests;

/// <summary>#11: a valuation suggested from nearby public sales, recomputed by the server, proposed on the property and approved there.</summary>
public class DvfSuggestionTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string Kind = "realestate.suggest_valuation";
    private const string Proposals = ProposalKindHelpers.Proposals;
    private const string Lyon = "10 rue de l'Exemple, 69002 Lyon";
    private const decimal Lat = 45.75m;
    private const decimal Lon = 4.83m;
    private const double MetresPerDegree = 6_371_008.8 * Math.PI / 180;
    private static readonly Instant Now = Instant.FromUtc(2026, 12, 1, 4, 0);
    private static readonly LocalDate May2026 = new(2026, 5, 15);
    private static readonly GeocodeMatch InLyon = new(Lat, Lon, "10 Rue de l'Exemple 69002 Lyon", 0.9m, "69382");

    private sealed class FixedClock(Instant now) : IClock
    {
        public Instant GetCurrentInstant() => now;
    }

    private async Task<NidApp> StartAsync()
    {
        var app = await NidApp.StartAsync(fixture, services => services.AddSingleton<IClock>(new FixedClock(Now)));
        await SwitchAsync(app, true);
        return app;
    }

    private static async Task SwitchAsync(NidApp app, bool on)
        => (await app.RawAsync(app.AdultA, HttpMethod.Patch, "/api/v1/admin/household", new { dvfEnabled = on })).EnsureSuccessStatusCode();

    /// <summary>The demo flat of 50 m², opted in and located at <paramref name="at"/> (null: the geocoder is down).</summary>
    private static async Task<Guid> FlatAsync(NidApp app, GeocodeMatch? at = null, string currency = "EUR", string? surface = "50")
    {
        app.Geocoder.Unavailable = false;
        app.Geocoder.Answer = at ?? InLyon;
        var body = Home(app, "Appartement");
        body["currency"] = currency;
        body["postalAddress"] = Lyon;
        if (surface is not null)
            body["surfaceM2"] = surface;
        var id = await NewPropertyAsync(app, body);
        (await app.RawAsync(app.AdultA, HttpMethod.Put, $"{Properties}/{id}/dvf", new { dwelling = "flat" })).EnsureSuccessStatusCode();
        return id;
    }

    private static async Task PatchAsync(NidApp app, Guid id, object change)
    {
        var body = JsonSerializer.SerializeToElement(change).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
        body["version"] = await VersionAsync(app, id);
        Assert.Equal(HttpStatusCode.OK, (await app.RawAsync(app.AdultA, HttpMethod.Patch, $"{Properties}/{id}", body)).StatusCode);
    }

    private static decimal North(int metres) => Lat + (decimal)(metres / MetresPerDegree);

    private static DvfSale Sale(int metresNorth, decimal perM2, LocalDate? soldOn = null, string? id = null)
        => new(id ?? $"M{metresNorth}-{perM2}", soldOn ?? May2026, "69382", Dwelling.Flat, 50m, 2, perM2 * 50m, North(metresNorth), Lon);

    // Ten flats of 50 m², €/m² 3000 … 3900, from 30 m to 300 m: Task 1's vector.
    private static List<DvfSale> TenSales(decimal from = 3000m)
        => [.. Enumerable.Range(0, 10).Select(i => Sale(30 * (i + 1), from + 100m * i))];

    private static async Task StoreAsync(NidApp app, IReadOnlyList<DvfSale> sales, int year = 2026)
    {
        await using var scope = app.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IActorAccessor>().Current = Actor.System;
        await scope.ServiceProvider.GetRequiredService<IDvfSaleStore>().ReplaceAsync("69", year, sales, Now, TestContext.Current.CancellationToken);
    }

    private static Task<HttpResponseMessage> SubmitAsync(NidApp app, Guid id, object? payload = null, PersonId? actor = null)
        => app.RawAsync(actor ?? app.AdultA, HttpMethod.Post, Proposals,
            new { kind = Kind, targetItemId = id, payload = payload ?? new { }, sourceLabel = DvfSuggestions.SourceLabel });

    private static async Task<JsonElement> SubmittedAsync(NidApp app, Guid id, object? payload = null)
    {
        var response = await SubmitAsync(app, id, payload);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return await JsonAsync(response);
    }

    private static async Task<List<JsonElement>> ProposalsAsync(NidApp app, Guid id, string status = "pending")
        => [.. (await JsonAsync(await app.RawAsync(app.AdultA, HttpMethod.Get, $"{Proposals}?status={status}&targetItemId={id}")))
            .GetProperty("items").EnumerateArray()];

    private static async Task<List<JsonElement>> ValuationsAsync(NidApp app, Guid id)
        => [.. (await PropertyAsync(app, id)).GetProperty("valuations").EnumerateArray()];

    private static async Task<bool> ProposeAsync(NidApp app, Guid id)
    {
        await using var scope = app.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IActorAccessor>().Current = Actor.Browser(app.AdultA);
        return (await scope.ServiceProvider.GetRequiredService<DvfSuggestions>().ProposeAsync(new ItemId(id), TestContext.Current.CancellationToken)).Ok();
    }

    /// <summary>The payload Task 1's ten-sale vector gives on 2026-12-01.</summary>
    private static void AssertTheTenSaleVector(JsonElement payload)
    {
        Assert.Equal("2026-12-01", S(payload, "asOf"));
        Assert.Equal(("173000.00", "EUR"), (S(payload.GetProperty("amount"), "amount"), S(payload.GetProperty("amount"), "currency")));
        var dvf = payload.GetProperty("dvf");
        Assert.Equal(("173000.00", "161000.00", "184000.00", "3450.00", "50.00"),
            (S(dvf, "value"), S(dvf, "low"), S(dvf, "high"), S(dvf, "medianPerM2"), S(dvf, "surfaceM2")));
        Assert.Equal("medium", S(dvf, "confidence"));
        var reason = Assert.Single(dvf.GetProperty("reasons").EnumerateArray());
        Assert.Equal(("few_sales", 10), (S(reason, "code"), reason.GetProperty("count").GetInt32()));
        Assert.Equal((10, 0, "2026-05-15"), (dvf.GetProperty("count").GetInt32(), dvf.GetProperty("discarded").GetInt32(), S(dvf, "newestSale")));
        Assert.Equal((500, "2023-12-01"), (dvf.GetProperty("radiusM").GetInt32(), S(dvf, "since")));
        var comparables = dvf.GetProperty("comparables").EnumerateArray().ToList();
        Assert.Equal(10, comparables.Count);
        Assert.Equal(("2026-05-15", "50.00", 2, "150000.00", "3000.00"),
            (S(comparables[0], "soldOn"), S(comparables[0], "surfaceM2"), comparables[0].GetProperty("rooms").GetInt32(), S(comparables[0], "price"), S(comparables[0], "pricePerM2")));
        Assert.InRange(comparables[0].GetProperty("distanceM").GetInt32(), 29, 31);
    }

    [Fact]
    public async Task Submits_the_server_computation()
    {
        await using var app = await StartAsync();
        var id = await FlatAsync(app);
        await StoreAsync(app, TenSales());

        var proposal = await SubmittedAsync(app, id);

        Assert.Equal(("pending", Kind, DvfSuggestions.SourceLabel, id.ToString()),
            (S(proposal, "status"), S(proposal, "kind"), S(proposal, "sourceLabel"), S(proposal, "subjectKey")));
        Assert.Equal(id, proposal.GetProperty("targetItemId").GetGuid());
        AssertTheTenSaleVector(proposal.GetProperty("payload"));
        Assert.Single(await ProposalsAsync(app, id));
    }

    [Fact]
    public async Task An_invented_payload_is_replaced_by_the_server()
    {
        await using var app = await StartAsync();
        var id = await FlatAsync(app);
        await StoreAsync(app, TenSales());

        var proposal = await SubmittedAsync(app, id, new
        {
            asOf = "2020-01-01", amount = new { amount = "999999.00", currency = "EUR" }, dvf = new { value = "999999.00", comparables = Array.Empty<object>() },
        });

        AssertTheTenSaleVector(proposal.GetProperty("payload"));
    }

    [Fact]
    public async Task A_new_suggestion_supersedes_the_pending_one()
    {
        await using var app = await StartAsync();
        var id = await FlatAsync(app);
        await StoreAsync(app, TenSales());
        var first = await SubmittedAsync(app, id);

        await StoreAsync(app, [.. TenSales(), .. Enumerable.Range(0, 5).Select(i => Sale(310 + 10 * i, 3500m))]);
        var second = await SubmittedAsync(app, id);

        var old = (await ProposalKindHelpers.ReadAsync(app, first)).GetProperty("proposal");
        Assert.Equal(("superseded", second.GetProperty("id").GetGuid()), (S(old, "status"), old.GetProperty("supersededById").GetGuid()));
        Assert.Equal(second.GetProperty("id").GetGuid(), Assert.Single(await ProposalsAsync(app, id)).GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task The_same_suggestion_is_not_stored_twice()
    {
        await using var app = await StartAsync();
        var id = await FlatAsync(app);
        await StoreAsync(app, TenSales());

        Assert.True(await ProposeAsync(app, id));
        Assert.False(await ProposeAsync(app, id));

        var stored = Assert.Single(await ProposalsAsync(app, id));
        Assert.Equal(DvfSuggestions.SourceLabel, S(stored, "sourceLabel"));
        Assert.Equal(HttpStatusCode.OK, (await SubmitAsync(app, id)).StatusCode);
        Assert.Single(await ProposalsAsync(app, id));
    }

    [Fact]
    public async Task Each_refusal_is_named()
    {
        await using var app = await StartAsync();
        async Task RefusedAsync(Guid id, string code)
        {
            var refused = await RefusalAsync(await SubmitAsync(app, id));
            Assert.Equal((HttpStatusCode.UnprocessableEntity, code), (refused.Status, refused.Code));
            Assert.Empty(await ProposalsAsync(app, id));
        }

        var flat = await FlatAsync(app);
        await RefusedAsync(flat, "realestate.dvf_no_sales");
        await StoreAsync(app, TenSales().Take(3).ToList());
        await RefusedAsync(flat, "realestate.dvf_too_few_sales");
        await SwitchAsync(app, false);
        await RefusedAsync(flat, "realestate.dvf_disabled");
        await SwitchAsync(app, true);

        var optedOut = await FlatAsync(app);
        Assert.Equal(HttpStatusCode.OK, (await app.RawAsync(app.AdultA, HttpMethod.Delete, $"{Properties}/{optedOut}/dvf")).StatusCode);
        await RefusedAsync(optedOut, "realestate.dvf_not_opted_in");

        var parking = await FlatAsync(app);
        await PatchAsync(app, parking, new { type = "parking" });
        await RefusedAsync(parking, "realestate.dvf_not_eligible");

        await RefusedAsync(await FlatAsync(app, surface: null), "realestate.dvf_no_surface");
        await RefusedAsync(await FlatAsync(app, currency: "USD"), "realestate.dvf_not_euro");

        var moved = await FlatAsync(app);
        app.Geocoder.Unavailable = true;
        await PatchAsync(app, moved, new { postalAddress = "12 rue de l'Exemple, 69002 Lyon" });
        await RefusedAsync(moved, "realestate.dvf_not_located");

        await RefusedAsync(await FlatAsync(app, InLyon with { CityCode = "57463" }), "realestate.dvf_not_covered");
    }

    [Fact]
    public async Task Approving_records_the_value_with_its_note()
    {
        await using var app = await StartAsync();
        var id = await FlatAsync(app);
        await StoreAsync(app, TenSales());
        var proposal = await SubmittedAsync(app, id);

        var approved = await ProposalKindHelpers.ApproveAsync(app, proposal);

        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        var valuation = Assert.Single(await ValuationsAsync(app, id));
        Assert.Equal(("2026-12-01", "173000.00", "Estimation DVF"), (S(valuation, "asOf"), S(valuation, "amount"), S(valuation, "note")));
    }

    [Fact]
    public async Task Approving_with_an_edited_amount_records_it()
    {
        await using var app = await StartAsync();
        var id = await FlatAsync(app);
        await StoreAsync(app, TenSales());
        var proposal = await SubmittedAsync(app, id);
        var edited = JsonNode.Parse(proposal.GetProperty("payload").GetRawText())!;
        edited["amount"]!["amount"] = "180000.00";

        Assert.Equal(HttpStatusCode.OK, (await ProposalKindHelpers.ApproveAsync(app, proposal, edited)).StatusCode);

        Assert.Equal("180000.00", S(Assert.Single(await ValuationsAsync(app, id)), "amount"));
    }

    [Fact]
    public async Task An_edit_may_change_only_the_amount()
    {
        await using var app = await StartAsync();
        var id = await FlatAsync(app);
        await StoreAsync(app, TenSales());
        var proposal = await SubmittedAsync(app, id);
        JsonNode Edited(Action<JsonNode> change)
        {
            var payload = JsonNode.Parse(proposal.GetProperty("payload").GetRawText())!;
            change(payload);
            return payload;
        }

        var date = await RefusalAsync(await ProposalKindHelpers.ApproveAsync(app, proposal, Edited(p => p["asOf"] = "2026-11-30")));
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "payload.asOf"), (date.Status, date.Path));
        // A refused approval adds its warning: the version moved.
        var reloaded = (await ProposalKindHelpers.ReadAsync(app, proposal)).GetProperty("proposal");
        var block = await RefusalAsync(await ProposalKindHelpers.ApproveAsync(app, reloaded, Edited(p => p["dvf"]!["value"] = "180000.00")));
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "payload.dvf"), (block.Status, block.Path));

        Assert.Empty(await ValuationsAsync(app, id));
    }

    [Fact]
    public async Task An_edited_amount_is_checked()
    {
        await using var app = await StartAsync();
        var id = await FlatAsync(app);
        await StoreAsync(app, TenSales());
        var proposal = await SubmittedAsync(app, id);

        foreach (var (field, value, path) in new[]
                 {
                     ("currency", "USD", "payload.amount.currency"), ("amount", "-173000.00", "payload.amount.amount"), ("amount", "1.234", "payload.amount.amount"),
                 })
        {
            var edited = JsonNode.Parse(proposal.GetProperty("payload").GetRawText())!;
            edited["amount"]![field] = value;
            // A refused approval adds its warning: the version moves each time.
            var current = (await ProposalKindHelpers.ReadAsync(app, proposal)).GetProperty("proposal");
            var refused = await RefusalAsync(await ProposalKindHelpers.ApproveAsync(app, current, edited));
            Assert.Equal((HttpStatusCode.UnprocessableEntity, path), (refused.Status, refused.Path));
        }

        Assert.Empty(await ValuationsAsync(app, id));
    }

    [Fact]
    public async Task The_first_reason_in_order_is_named()
    {
        await using var app = await StartAsync();
        var id = await FlatAsync(app, currency: "USD");
        Assert.Equal(HttpStatusCode.OK, (await app.RawAsync(app.AdultA, HttpMethod.Delete, $"{Properties}/{id}/dvf")).StatusCode);

        var refused = await RefusalAsync(await SubmitAsync(app, id));

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "realestate.dvf_not_opted_in"), (refused.Status, refused.Code));
    }

    [Fact]
    public async Task Approving_after_a_reload_records_the_amount_shown()
    {
        await using var app = await StartAsync();
        var id = await FlatAsync(app);
        await StoreAsync(app, TenSales());
        var proposal = await SubmittedAsync(app, id);

        await StoreAsync(app, TenSales(5000m));
        Assert.Equal(HttpStatusCode.OK, (await ProposalKindHelpers.ApproveAsync(app, proposal)).StatusCode);

        Assert.Equal("173000.00", S(Assert.Single(await ValuationsAsync(app, id)), "amount"));
    }

    [Fact]
    public async Task Approving_once_opted_out_is_refused_with_the_reason()
    {
        await using var app = await StartAsync();
        var id = await FlatAsync(app);
        await StoreAsync(app, TenSales());
        var proposal = await SubmittedAsync(app, id);

        Assert.Equal(HttpStatusCode.OK, (await app.RawAsync(app.AdultA, HttpMethod.Delete, $"{Properties}/{id}/dvf")).StatusCode);
        var refused = await RefusalAsync(await ProposalKindHelpers.ApproveAsync(app, proposal));

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "realestate.dvf_not_opted_in"), (refused.Status, refused.Code));
        Assert.Empty(await ValuationsAsync(app, id));
    }

    [Fact]
    public async Task The_preview_shows_an_estimate_recorded_meanwhile()
    {
        await using var app = await StartAsync();
        var id = await FlatAsync(app);
        await StoreAsync(app, TenSales());
        var proposal = await SubmittedAsync(app, id);

        await CreatedAsync(await app.RawAsync(app.AdultA, HttpMethod.Post, $"{Properties}/{id}/valuations", new { asOf = "2026-12-01", amount = "150000" }));
        var preview = (await ProposalKindHelpers.ReadAsync(app, proposal)).GetProperty("preview");

        var current = preview.GetProperty("current");
        Assert.Equal(("2026-12-01", 150_000m), (S(current, "asOf"), decimal.Parse(S(current.GetProperty("amount"), "amount")!, System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Equal(JsonValueKind.Null, preview.GetProperty("previous").ValueKind);
        var proposed = preview.GetProperty("proposed");
        Assert.Equal(("2026-12-01", "173000.00", "EUR"), (S(proposed, "asOf"), S(proposed.GetProperty("amount"), "amount"), S(proposed.GetProperty("amount"), "currency")));
    }

    [Fact]
    public async Task A_reader_can_neither_submit_nor_approve()
    {
        await using var app = await StartAsync();
        var id = await FlatAsync(app);
        await StoreAsync(app, TenSales());

        Assert.Equal(HttpStatusCode.Forbidden, (await SubmitAsync(app, id, actor: app.AdultB)).StatusCode);
        var proposal = await SubmittedAsync(app, id);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.RawAsync(app.AdultB, HttpMethod.Post, $"{Proposals}/{proposal.GetProperty("id").GetGuid()}/approve",
            new { version = proposal.GetProperty("version").GetUInt32() })).StatusCode);

        Assert.Empty(await ValuationsAsync(app, id));
    }

    /// <summary>
    /// At the read cap the nearest sales stop short of a ladder step: 4 990 old sales within 400 m, ten recent ones at 700 m and ten
    /// at 950 m, the last cut off. The 1 000 m step would see only half its recent sales, so the widest trusted step (500 m) is used.
    /// </summary>
    [Fact]
    public async Task A_truncated_read_never_reaches_past_its_farthest_sale()
    {
        await using var app = await StartAsync();
        var id = await FlatAsync(app);
        var old = new LocalDate(2022, 3, 1);
        await StoreAsync(app, [.. Enumerable.Range(0, 4_990).Select(i => Sale(i % 400, 3000m, old, $"old{i}"))], 2022);
        await StoreAsync(app, [.. Enumerable.Range(0, 10).Select(i => Sale(700, 4000m + 10m * i, id: $"near{i}")),
            .. Enumerable.Range(0, 10).Select(i => Sale(950, 4000m + 10m * i, id: $"far{i}"))]);

        var dvf = (await SubmittedAsync(app, id)).GetProperty("payload").GetProperty("dvf");

        Assert.Equal((500, JsonValueKind.Null), (dvf.GetProperty("radiusM").GetInt32(), dvf.GetProperty("since").ValueKind));
        Assert.Equal("3000.00", S(dvf, "medianPerM2"));
    }
}
