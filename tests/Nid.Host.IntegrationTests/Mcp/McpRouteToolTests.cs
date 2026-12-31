using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using Nid.Core.Contracts;
using Nid.Host.Mcp;
using Nid.Host.IntegrationTests.Admin;
using Nid.TestSupport;

namespace Nid.Host.IntegrationTests.Mcp;

/// <summary>Spec 4D3: every web write as a tool, proposed by default and approved by replaying its route.</summary>
public class McpRouteToolTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    /// <summary>The writes no tool proposes, on purpose (<see cref="RouteActions"/>' summary).</summary>
    private static readonly string[] NotProposed =
    [
        "/realestate/companies", // the SCI is read only for now: proposals are a follow-up (#932)
        "/api/v1/admin/", "/api/v1/ai/", "/api/v1/platform/imports", "/api/v1/core/proposals", "/api/v1/core/me/", "/api/v1/core/fx-rates/",
        "/api/v1/subscriptions/catalog/sync", "/api/v1/investments/prices/sync", "/price/accept", "/api/v1/realestate/irl/sync",
        // #11: an admin's « update now » of the public sales data, a heavy download that writes nothing of the household's.
        "/api/v1/realestate/dvf/sync",
        "PUT /api/v1/realestate/irl/{year:int}/{quarter:int}", "/api/v1/core/inflation/sync", "PUT /api/v1/core/inflation/{year:int}/{month:int}", "/api/v1/realestate/loans/{id:guid}/simulations", "/api/v1/realestate/loans/overview/simulations",
        "/api/v1/realestate/loans/{id:guid}/bank-schedule/preview", "PUT /api/v1/realestate/loans/{id:guid}/bank-schedule",
        "/api/v1/tax/", "PUT /api/v1/dashboard/allocation-target", "PUT /api/v1/investments/fee-references", "/api/v1/scenarios/", "/api/v1/platform/notifications/",
        // Other assets (#186): create_asset, update_asset and add_asset_valuation are tools; the other writes stay a click.
        // Deleting an asset cannot be undone: the person does it in the app, after its preview.
        "DELETE /api/v1/assets/{id:guid}",
        // Archiving hides an asset from the lists and the figures: the person's own gesture, with its undo.
        "POST /api/v1/assets/{id:guid}/archive", "POST /api/v1/assets/{id:guid}/unarchive",
        // Voiding a valuation changes the asset's latest value: done in the app, where the history is visible.
        "DELETE /api/v1/assets/{id:guid}/valuations/{valuationId:guid}",
        // #650: removing a mileage reading changes the cost per km: done in the app, where the readings are listed.
        "DELETE /api/v1/assets/{id:guid}/mileage-readings/{on}",
        // Documents: the assistant links, edits and files them through proposals (#305), never archives or unlinks them.
        "/archive", "/unarchive", "DELETE /api/v1/documents/{id:guid}/links/{targetKind}/{targetId:guid}",
        // #600: deleting a document cannot be undone: the person does it in the app, after its confirmation.
        "DELETE /api/v1/documents/{id:guid}",
        // Its uploads change no figure: upload_document and request_document_upload write directly, this URL carrying the file.
        "POST /api/v1/documents/uploads/{token}",
        // The household's projection assumptions (spec §7): read in the web app, which is where they are set.
        "/api/v1/core/projection-assumptions",
        // Bank sync §8: connecting a bank needs the person at their bank, in the browser; no tool touches a connection.
        "/api/v1/banking/connections",
        // An adult's Enable Banking application (#382): a private key is never handed to the assistant.
        "PUT /api/v1/banking/application", "DELETE /api/v1/banking/application", "POST /api/v1/banking/application/test",
        // The sync reads the person's banks with their browser's address: a click, not a proposal.
        "/api/v1/banking/sync",
        // A statement file is dropped in the browser and confirmed after its preview: browser-only.
        "/api/v1/banking/statements",
        // An envelope made and linked from « Régler » (#346): a tool creates the envelope, then bank_account_update links it.
        "POST /api/v1/banking/accounts/{id:guid}/envelope",
        // #873: merging a statement account into another deletes it after a preview the person confirms: a click, not a proposal.
        "POST /api/v1/banking/accounts/{id:guid}/merge",
        // A line linked to a charge: propose_bank_link proposes it, with the line and the charge in its preview.
        "POST /api/v1/banking/transactions/{id:guid}/link",
        // #83: the household's category list is edited in Réglages › Banques, and a line's category chosen in the browser; the
        // assistant gets its own batch proposal for line categories.
        "/api/v1/banking/categories", "/api/v1/banking/transactions/{id:guid}/category",
        // #426: several lines categorised at once in « Opérations »; the assistant's batch is that same proposal.
        "POST /api/v1/banking/transactions/category",
        // #84: a split is a person's own bookkeeping on a bank line, not proposed to the assistant (a note is, #892).
        "/api/v1/banking/transactions/{id:guid}/split",
        // #83: category rules are set, previewed and applied in Réglages › Banques.
        "/api/v1/banking/category-rules",
        // #85: the household's budget is set on the Dépenses page.
        "/api/v1/banking/budgets",
        // #449: a suggestion is ignored, or its dismissal withdrawn, in Dépenses (a list_category_suggestions tool is a possible follow-up).
        "/api/v1/banking/category-suggestions",
        // An insurance is set by propose_set_insurance (spec 2026-10-30 §10); removing it is a click in the web app.
        "DELETE /api/v1/subscriptions/{id:guid}/insurance",
        // Childcare spec decision 27: validating, reopening or restarting a statement stays the person's gesture in the browser.
        "/api/v1/childcare/{id:guid}/statements/{month}/validate", "/api/v1/childcare/{id:guid}/statements/{month}/reopen",
        "DELETE /api/v1/childcare/{id:guid}/statements/{month}",
        // A holding's breakdown is proposed by propose_breakdown (from its factsheet, with its document), by ISIN; changing or deleting one is a click.
        "/holdings/{holdingId:guid}/breakdown",
        // #294: who may edit an item is its owners' click in the web app, never a proposal.
        "PUT /api/v1/core/items/{id:guid}/sharing",
        // Property return (#313, spec §1 « Hors périmètre ») : its what-if assumptions are set in the web app, no assistant tool.
        "/api/v1/realestate/properties/{id:guid}/return-assumptions",
        // #11: a property's DVF opt-in is a household choice about outbound data, not something to propose.
        "PUT /api/v1/realestate/properties/{id:guid}/dvf", "DELETE /api/v1/realestate/properties/{id:guid}/dvf",
        // #11: « Recalculer » submits a proposal itself; the assistant reads it in À valider.
        "POST /api/v1/realestate/properties/{id:guid}/dvf/suggestion",
        // #414: « Pas disponible » on an expected document is the person's own answer, a click in the web app.
        "POST /api/v1/documents/expected/dismissals",
        // #156: renaming or removing a child is done in Réglages › Personnes (a follow-up may give the assistant a tool).
        "/api/v1/core/persons/dependents/{id:guid}",
    ];

    /// <summary>A route that is a prefix of covered ones: the web's upload form.</summary>
    private const string WebUpload = "POST /api/v1/documents/";

    private static async Task<McpClient> ClientAsync(NidApp app, string preset, PersonId? person = null)
        => await McpHarness.ClientAsync(app, (await TokenApi.CreateAsync(app, person ?? app.AdultA, preset)).Secret);

    private static async Task<(bool Error, string Text)> CallAsync(McpClient client, string tool, object args)
    {
        var result = await client.CallToolAsync(tool, JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(args))!);
        return (result.IsError == true, McpHarness.TextOf(result));
    }

    private static async Task<JsonElement> AnswerAsync(McpClient client, string tool, object args)
    {
        var (error, text) = await CallAsync(client, tool, args);
        Assert.False(error, text);
        return JsonDocument.Parse(text).RootElement;
    }

    private static async Task<JsonElement> PendingAsync(NidApp app, PersonId person)
        => JsonDocument.Parse(await app.GetRawAsync(person, ProposalKindHelpers.Proposals)).RootElement.GetProperty("items");

    private static async Task<HttpResponseMessage> ApproveAsync(NidApp app, PersonId person, Guid proposal)
    {
        var detail = JsonDocument.Parse(await app.GetRawAsync(person, $"{ProposalKindHelpers.Proposals}/{proposal}")).RootElement;
        return await app.RawAsync(person, HttpMethod.Post, $"{ProposalKindHelpers.Proposals}/{proposal}/approve",
            new { version = detail.GetProperty("proposal").GetProperty("version").GetUInt32() });
    }

    private static async Task<int> PropertyCountAsync(NidApp app)
        => JsonDocument.Parse(await app.GetRawAsync(app.AdultA, PropertyApi.Properties)).RootElement.GetProperty("items").GetArrayLength();

    [Fact]
    public async Task Every_web_write_is_a_tool_or_left_out_on_purpose_and_each_tool_matches_its_route()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var endpoints = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.IHttpMethodMetadata>()?.HttpMethods ?? [])
                .Where(m => m is "POST" or "PUT" or "PATCH" or "DELETE").Select(m => (Method: m, Endpoint: e)))
            .Where(w => w.Endpoint.RoutePattern.RawText!.StartsWith("/api/v1/"))
            .ToList();

        foreach (var action in RouteActions.All)
        {
            var match = Assert.Single(endpoints, w => w.Method == action.Method && w.Endpoint.RoutePattern.RawText == action.Route);
            Assert.Equal(action.Body, match.Endpoint.Metadata.GetMetadata<IAcceptsMetadata>()?.RequestType);
        }
        var uncovered = endpoints
            .Where(w => !RouteActions.All.Any(a => a.Method == w.Method && a.Route == w.Endpoint.RoutePattern.RawText))
            .Select(w => $"{w.Method} {w.Endpoint.RoutePattern.RawText}")
            .Where(w => w != WebUpload && !NotProposed.Any(left => w.Contains(left, StringComparison.Ordinal)))
            .ToList();
        Assert.Empty(uncovered);

        // Issue #321: the read of what a correction or a deletion changes is a GET with the action's own route parameters.
        foreach (var action in RouteActions.All.Where(a => a.Current is not null))
        {
            var read = new RouteAction(action.Name, "GET", action.Current!, null, "");
            Assert.NotNull(app.Services.GetRequiredService<RouteReplay>().Find(read));
            Assert.Subset(action.RouteParameters.ToHashSet(), read.RouteParameters.ToHashSet());
        }

        await using var client = await ClientAsync(app, TokenPresets.Propose);
        var tools = (await client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken)).ToDictionary(t => t.Name);
        Assert.All(RouteActions.All, a => Assert.Contains(a.Tool, tools.Keys));
        Assert.Equal(RouteActions.All.Count, RouteActions.All.Select(a => a.Tool).Distinct().Count());
    }

    /// <summary>Net worth projection §7: the read tool answers as its route does, its points trimmed to today, the year ends and the last.</summary>
    [Fact]
    public async Task Get_projection_returns_the_route_answer_at_year_ends()
    {
        await using var app = await NidApp.StartAsync(fixture);
        await using var client = await ClientAsync(app, TokenPresets.Read);

        var rest = JsonDocument.Parse(await app.GetRawAsync(app.AdultA, "/api/v1/projection?scope=me&horizon=5y")).RootElement;
        var mcp = await AnswerAsync(client, "get_projection", new { scope = "me", horizon = "5y" });

        var all = rest.GetProperty("points").EnumerateArray().ToList();
        var kept = all.Where((p, i) => i == 0 || i == all.Count - 1 || p.GetProperty("on").GetString()!.EndsWith("-12-31", StringComparison.Ordinal))
            .Select(p => p.ToString()).ToList();
        Assert.Equal(7, kept.Count); // 2025-10-15, five December 31sts, 2030-10-31
        Assert.Equal(kept, mcp.GetProperty("points").EnumerateArray().Select(p => p.ToString()));
        Assert.Equal(rest.EnumerateObject().Where(p => p.Name != "points").Select(p => p.ToString()),
            mcp.EnumerateObject().Where(p => p.Name != "points").Select(p => p.ToString()));

        var (error, text) = await CallAsync(client, "get_projection", new { horizon = "41y" });
        Assert.True(error);
        Assert.NotEmpty(text);
    }

    private static IEnumerable<string> YearEndPoints(JsonElement view)
    {
        var all = view.GetProperty("points").EnumerateArray().ToList();
        return all.Where((p, i) => i == 0 || i == all.Count - 1 || p.GetProperty("on").GetString()!.EndsWith("-12-31", StringComparison.Ordinal))
            .Select(p => p.ToString());
    }

    private static object ProjectionDocument(params object[] events)
        => new { version = 1, horizon = "5y", assumptions = new { }, events };

    private static object RetirementIncome()
        => new { id = Guid.NewGuid(), kind = "income_change", label = "Retraite", start = new { on = "2028-01-01" }, monthlyAmount = "-1800" };

    private static async Task<Guid> SaveAsync(NidApp app, string url, object document)
    {
        var response = await app.RawAsync(app.AdultA, HttpMethod.Post, url, new
        {
            name = "Test", visibility = "shared", scope = "household", owners = new[] { new { personId = app.AdultA.Value, shareBp = 10_000 } }, document,
        });
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, body);
        return JsonDocument.Parse(body).RootElement.GetProperty("id").GetGuid();
    }

    /// <summary>Net worth projection §7: a saved projection scenario read by id answers as its route does, both curves at year ends; a purchase's id is « Not found. ».</summary>
    [Fact]
    public async Task Get_projection_with_a_scenario_returns_both_curves()
    {
        await using var app = await NidApp.StartAsync(fixture);
        await using var client = await ClientAsync(app, TokenPresets.Read);
        var id = await SaveAsync(app, "/api/v1/scenarios/projection", ProjectionDocument(RetirementIncome()));

        var rest = JsonDocument.Parse(await app.GetRawAsync(app.AdultA, $"/api/v1/scenarios/projection/{id}")).RootElement.GetProperty("result");
        // The scenario's stored horizon (5y) governs, whatever horizon is sent.
        var mcp = await AnswerAsync(client, "get_projection", new { scenarioId = id, horizon = "20y" });

        Assert.Equal(YearEndPoints(rest.GetProperty("base")), YearEndPoints(mcp.GetProperty("base")));
        Assert.Equal(YearEndPoints(rest.GetProperty("scenario")), YearEndPoints(mcp.GetProperty("scenario")));
        Assert.Equal(7, mcp.GetProperty("scenario").GetProperty("points").GetArrayLength());
        Assert.Equal(rest.GetProperty("gapNominal").GetString(), mcp.GetProperty("gapNominal").GetString());
        // The gaps trimmed to the same year ends as the points, each the route's own.
        var gaps = mcp.GetProperty("gaps").EnumerateArray().ToList();
        Assert.Equal(7, gaps.Count);
        var restGaps = rest.GetProperty("gaps").EnumerateArray().ToDictionary(g => g.GetProperty("on").GetString()!, g => g.GetProperty("nominal").GetString());
        Assert.All(gaps, g => Assert.Equal(restGaps[g.GetProperty("on").GetString()!], g.GetProperty("nominal").GetString()));
        Assert.Equal(rest.GetProperty("gapNominal").GetString(), gaps[^1].GetProperty("nominal").GetString());

        var (error, text) = await CallAsync(client, "get_projection", new { scenarioId = Guid.NewGuid() });
        Assert.True(error);
        Assert.Equal("NOT_FOUND: The requested item was not found.", text);
    }

    /// <summary>Net worth projection §7: simulating answers as the simulate route does, trimmed; an invalid event is a tool error naming its field.</summary>
    [Fact]
    public async Task Simulate_projection_returns_the_simulate_route_answer_trimmed()
    {
        await using var app = await NidApp.StartAsync(fixture);
        await using var client = await ClientAsync(app, TokenPresets.Read);
        var ev = RetirementIncome();

        var rest = JsonDocument.Parse(await (await app.RawAsync(app.AdultA, HttpMethod.Post, "/api/v1/scenarios/projection/simulate",
            new { scope = "household", document = ProjectionDocument(ev) })).Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement;
        var mcp = await AnswerAsync(client, "simulate_projection", new { horizon = "5y", events = new[] { ev } });

        Assert.Equal(YearEndPoints(rest.GetProperty("base")), YearEndPoints(mcp.GetProperty("base")));
        Assert.Equal(YearEndPoints(rest.GetProperty("scenario")), YearEndPoints(mcp.GetProperty("scenario")));
        Assert.Equal(7, mcp.GetProperty("base").GetProperty("points").GetArrayLength());
        Assert.Equal(rest.GetProperty("gapNominal").GetString(), mcp.GetProperty("gapNominal").GetString());
        Assert.Equal(rest.GetProperty("gapReal").GetString(), mcp.GetProperty("gapReal").GetString());
    }

    /// <summary>Inflation spec C18: the yearly rates and the income growth reach the engine through the tool as through the route.</summary>
    [Fact]
    public async Task Simulate_projection_takes_the_yearly_rates_as_the_route_does()
    {
        await using var app = await NidApp.StartAsync(fixture);
        await using var client = await ClientAsync(app, TokenPresets.Read);
        var ev = RetirementIncome();
        var yearly = new
        {
            inflationByYear = new Dictionary<string, string> { ["2026"] = "4" },
            classRatesByYear = new Dictionary<string, Dictionary<string, string>> { ["cash"] = new() { ["2026"] = "3" } },
            incomeGrowth = "0.5",
        };

        var rest = JsonDocument.Parse(await (await app.RawAsync(app.AdultA, HttpMethod.Post, "/api/v1/scenarios/projection/simulate",
            new { scope = "household", document = new { version = 1, horizon = "5y", assumptions = yearly, events = new[] { ev } } }))
            .Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement;
        var mcp = await AnswerAsync(client, "simulate_projection", new { horizon = "5y", assumptions = yearly, events = new[] { ev } });

        Assert.Equal(YearEndPoints(rest.GetProperty("scenario")), YearEndPoints(mcp.GetProperty("scenario")));
        Assert.Equal(rest.GetProperty("gapNominal").GetString(), mcp.GetProperty("gapNominal").GetString());
        Assert.Equal(rest.GetProperty("gapReal").GetString(), mcp.GetProperty("gapReal").GetString());
        Assert.Equal("""{"2026":"4"}""", mcp.GetProperty("scenario").GetProperty("assumptions").GetProperty("inflationByYear").GetRawText());
    }

    [Fact]
    public async Task Simulate_projection_invalid_event_is_a_tool_error()
    {
        await using var app = await NidApp.StartAsync(fixture);
        await using var client = await ClientAsync(app, TokenPresets.Read);

        var (error, text) = await CallAsync(client, "simulate_projection", new
        {
            events = new[] { new { kind = "income_change", start = new { on = "2028-01-01" }, monthlyAmount = "abc" } },
        });
        Assert.True(error);
        Assert.Contains("events[0].monthlyAmount", text);

        var (badHorizon, horizonText) = await CallAsync(client, "simulate_projection", new { horizon = "soon", events = Array.Empty<object>() });
        Assert.True(badHorizon);
        Assert.Contains("horizon", horizonText);

        var (badScope, scopeText) = await CallAsync(client, "simulate_projection", new { scope = "everyone", events = Array.Empty<object>() });
        Assert.True(badScope);
        Assert.Contains("'everyone' is not a scope", scopeText);
    }

    /// <summary>Retirement spec §2: the tool takes departures into the document; an unreadable pension or an age out of range is a tool error naming its field.</summary>
    [Fact]
    public async Task Simulate_projection_takes_departures()
    {
        await using var app = await NidApp.StartAsync(fixture);
        await using var client = await ClientAsync(app, TokenPresets.Read);

        var ok = await AnswerAsync(client, "simulate_projection", new
        {
            horizon = "5y", retirements = new[] { new { person = app.AdultA.Value, years = 60, months = 3, monthlyPension = "1500" } },
        });
        Assert.Equal(7, ok.GetProperty("base").GetProperty("points").GetArrayLength());

        var (unreadable, unreadableText) = await CallAsync(client, "simulate_projection", new
        {
            retirements = new[] { new { person = app.AdultA.Value, years = 60, months = 0, monthlyPension = "abc" } },
        });
        Assert.True(unreadable);
        Assert.Contains("retirements[0].monthlyPension", unreadableText);

        var (young, youngText) = await CallAsync(client, "simulate_projection", new
        {
            retirements = new[] { new { person = app.AdultA.Value, years = 40, months = 0 } },
        });
        Assert.True(young);
        Assert.Contains("retirements[0].years", youngText);
    }

    /// <summary>Issue #416: the sale simulation answers as its route does; a missing price or an unreadable date is a tool error.</summary>
    [Fact]
    public async Task Simulate_property_sale_returns_the_simulate_route_answer()
    {
        await using var app = await NidApp.StartAsync(fixture);
        await using var client = await ClientAsync(app, TokenPresets.Read);
        var home = await PropertyApi.NewPropertyAsync(app, PropertyApi.Home(app));

        var rest = JsonDocument.Parse(await (await app.RawAsync(app.AdultA, HttpMethod.Post, "/api/v1/scenarios/sale/simulate", new
        {
            document = new { version = 1, property = home, saleOn = "2026-06-01", price = "300000", agencyFees = "9000", penalties = "0", horizonYears = 10 },
        })).Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement;
        var mcp = await AnswerAsync(client, "simulate_property_sale", new { property = home, saleOn = "2026-06-01", price = "300000", agencyFees = "9000" });

        Assert.Equal(rest.GetProperty("sale").GetProperty("netSeller").GetProperty("amount").GetString(),
            mcp.GetProperty("sale").GetProperty("netSeller").GetProperty("amount").GetString());
        Assert.Equal(rest.GetProperty("gap").GetProperty("amount").GetString(), mcp.GetProperty("gap").GetProperty("amount").GetString());

        var (noPrice, priceText) = await CallAsync(client, "simulate_property_sale", new { property = home, saleOn = "2026-06-01" });
        Assert.True(noPrice);
        Assert.Contains("price", priceText);
        var (badDate, dateText) = await CallAsync(client, "simulate_property_sale", new { property = home, saleOn = "soon", price = "1" });
        Assert.True(badDate);
        Assert.Contains("saleOn", dateText);
        // #515: a negative amount reads (wire) and is refused by the sale validator, as the route refuses it (a lone field: code and sentence).
        var (negative, negativeText) = await CallAsync(client, "simulate_property_sale", new { property = home, saleOn = "2026-06-01", price = "300000", agencyFees = "-1" });
        Assert.True(negative);
        Assert.Contains("An amount is not negative and below 10^12.", negativeText);
    }

    /// <summary>« À valider » names each action from <c>proposals.action</c> of the web's locale.</summary>
    [Fact]
    public void Every_action_has_its_french_label()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Nid.slnx")))
            root = root.Parent!;
        var labels = JsonDocument.Parse(File.ReadAllText(Path.Combine(root.FullName, "web", "src", "locales", "fr.proposals.json")))
            .RootElement.GetProperty("proposal").GetProperty("action");
        Assert.Equal(RouteActions.All.Select(a => a.Name).Order(StringComparer.Ordinal), labels.EnumerateObject().Select(l => l.Name).Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// Issue #290: « À valider » reads every field of a route action through <c>proposal.field</c> (an array's entries through
    /// <c>proposal.entry</c>, an enum's values through <c>proposal.value</c>), so a new action brings its French labels with it.
    /// </summary>
    [Fact]
    public void Every_field_of_every_action_has_its_french_label()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Nid.slnx")))
            root = root.Parent!;
        var strings = JsonDocument.Parse(File.ReadAllText(Path.Combine(root.FullName, "web", "src", "locales", "fr.proposals.json"))).RootElement.GetProperty("proposal");
        bool Has(string group, params string[] path)
        {
            if (!strings.TryGetProperty(group, out var node))
                return false;
            foreach (var key in path)
                if (node.ValueKind != JsonValueKind.Object || !node.TryGetProperty(key, out node))
                    return false;
            return true;
        }

        var missing = new SortedSet<string>(StringComparer.Ordinal);
        void Walk(string name, JsonElement schema)
        {
            if (schema.TryGetProperty("enum", out var values))
                foreach (var v in values.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String))
                    if (!Has("value", name, v.GetString()!)) missing.Add($"value.{name}.{v.GetString()}");
            if (schema.TryGetProperty("items", out var items))
            {
                if (!Has("entry", name)) missing.Add($"entry.{name}");
                Walk(name, items);
            }
            if (schema.TryGetProperty("properties", out var properties))
                foreach (var p in properties.EnumerateObject())
                {
                    // Technical: the web never shows them (issue #290).
                    if (p.Name is not ("version" or "rank") && !Has("field", p.Name)) missing.Add($"field.{p.Name}");
                    Walk(p.Name, p.Value);
                }
        }
        foreach (var action in RouteActions.All)
            foreach (var p in new RouteTool(action).ProtocolTool.InputSchema.GetProperty("properties").EnumerateObject())
                if (p.Name == "body") Walk("body", p.Value);
                else if (p.Name is not ("sourceLabel" or "apply" or "version") && !Has("field", p.Name)) missing.Add($"field.{p.Name}");
        Assert.True(missing.Count == 0, string.Join('\n', missing));
    }

    [Fact]
    public async Task A_property_and_its_loan_are_proposed_then_created_when_the_adult_approves()
    {
        await using var app = await NidApp.StartAsync(fixture);
        await using var propose = await ClientAsync(app, TokenPresets.Propose);

        var first = await AnswerAsync(propose, "propose_create_property", new { body = PropertyApi.Home(app), sourceLabel = "Acte de vente" });
        Assert.Equal(("proposed", true), (first.GetProperty("outcome").GetString(), first.GetProperty("created").GetBoolean()));
        Assert.Equal(JsonValueKind.Null, first.GetProperty("proposal").GetProperty("targetItemId").ValueKind);
        // Idempotent: the same call is the same proposal; the dry run wrote nothing.
        Assert.False((await AnswerAsync(propose, "propose_create_property", new { body = PropertyApi.Home(app), sourceLabel = "Acte de vente" }))
            .GetProperty("created").GetBoolean());
        Assert.Equal(0, await PropertyCountAsync(app));

        // A proposal without a target is its submitter's alone.
        Assert.Equal(0, (await PendingAsync(app, app.AdultB)).GetArrayLength());
        var pending = Assert.Single((await PendingAsync(app, app.AdultA)).EnumerateArray());
        Assert.Equal("realestate.create_property", pending.GetProperty("kind").GetString());
        var proposalId = pending.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await app.RawAsync(app.AdultB, HttpMethod.Get, $"{ProposalKindHelpers.Proposals}/{proposalId}")).StatusCode);

        var approved = await ApproveAsync(app, app.AdultA, proposalId);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        var property = JsonDocument.Parse(await approved.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement.GetProperty("appliedRefs")[0].GetGuid();
        Assert.Equal("Maison", (await PropertyApi.PropertyAsync(app, property)).GetProperty("name").GetString());

        var loanBody = LoanApi.Golden(app);
        loanBody["propertyId"] = property;
        var loan = await AnswerAsync(propose, "propose_create_loan", new { body = loanBody });
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(app, app.AdultA, loan.GetProperty("proposal").GetProperty("id").GetGuid())).StatusCode);
        Assert.Single(JsonDocument.Parse(await app.GetRawAsync(app.AdultA, LoanApi.Loans)).RootElement.GetProperty("items").EnumerateArray());
    }

    /// <summary>Issue #284: a person is no item, so the proposal has no target; once approved, the projection to their retirement answers.</summary>
    [Fact]
    public async Task A_birth_date_is_proposed_and_the_projection_to_retirement_answers_once_approved()
    {
        await using var app = await NidApp.StartAsync(fixture);
        await using var propose = await ClientAsync(app, TokenPresets.Propose);
        var id = app.AdultA.Value;
        var horizon = $"retire:{id}";

        var (refused, why) = await CallAsync(propose, "get_projection", new { horizon });
        Assert.True(refused);
        Assert.Contains("projection.no_birth_date", why);

        var proposed = await AnswerAsync(propose, "propose_set_retirement", new { id, body = new { birthDate = "1984-05-20", retirementAge = 62 } });
        Assert.Equal(JsonValueKind.Null, proposed.GetProperty("proposal").GetProperty("targetItemId").ValueKind);
        var (stillRefused, _) = await CallAsync(propose, "get_projection", new { horizon }); // the dry run wrote nothing
        Assert.True(stillRefused);

        var pending = Assert.Single((await PendingAsync(app, app.AdultA)).EnumerateArray());
        Assert.Equal("core.set_retirement", pending.GetProperty("kind").GetString());
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(app, app.AdultA, pending.GetProperty("id").GetGuid())).StatusCode);

        var person = (await AnswerAsync(propose, "list_persons", new { })).EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == id);
        Assert.Equal(("1984-05-20", 62), (person.GetProperty("birthDate").GetString(), person.GetProperty("retirementAge").GetInt32()));
        await AnswerAsync(propose, "get_projection", new { horizon });

        var (invalid, reason) = await CallAsync(propose, "propose_set_retirement", new { id, body = new { birthDate = "1984-05-20", retirementAge = 40 } });
        Assert.True(invalid);
        Assert.Contains("payload.body.retirementAge", reason);
    }

    /// <summary>Retirement #8 PR 5: the departure read off the official statement (62 years 9 months) is proposed and stored as is.</summary>
    [Fact]
    public async Task A_departure_with_months_is_proposed_and_stored_when_approved()
    {
        await using var app = await NidApp.StartAsync(fixture);
        await using var propose = await ClientAsync(app, TokenPresets.Propose);
        var id = app.AdultA.Value;

        var proposed = await AnswerAsync(propose, "propose_set_retirement",
            new { id, body = new { birthDate = "1984-05-20", retirementAge = 62, retirementMonths = 9 }, sourceLabel = "Estimation indicative globale" });
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(app, app.AdultA, proposed.GetProperty("proposal").GetProperty("id").GetGuid())).StatusCode);

        var person = (await AnswerAsync(propose, "list_persons", new { })).EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == id);
        Assert.Equal((62, 9), (person.GetProperty("retirementAge").GetInt32(), person.GetProperty("retirementMonths").GetInt32()));
    }

    /// <summary>Retirement #8 PR 5: the pension the guidance describes (private, monthly, starting the month after the departure) validates and is created; the statement is then linked to its period.</summary>
    [Fact]
    public async Task A_private_pension_from_the_statement_is_proposed_created_and_its_document_linked()
    {
        await using var app = await NidApp.StartAsync(fixture);
        await using var propose = await ClientAsync(app, TokenPresets.Propose);
        var body = new
        {
            displayName = "Retraite de base", kind = "pension", currency = "EUR", visibility = "private",
            owners = new[] { new { personId = app.AdultA.Value, shareBp = 10_000 } },
            phases = new[]
            {
                new
                {
                    label = "Pension", startsOn = "2047-03-01", netAmount = new { amount = "1500.00", currency = "EUR" },
                    every = new { count = 1, unit = "month" },
                },
            },
        };

        // Born 1984-05-20, 62 y 9 m: departure 2047-02, so the pension starts 2047-03-01.
        var departure = await AnswerAsync(propose, "propose_set_retirement", new { id = app.AdultA.Value, body = new { birthDate = "1984-05-20", retirementAge = 62, retirementMonths = 9 } });
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(app, app.AdultA, departure.GetProperty("proposal").GetProperty("id").GetGuid())).StatusCode);
        var proposed = await AnswerAsync(propose, "propose_create_income_source", new { body, sourceLabel = "Estimation indicative globale" });
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(app, app.AdultA, proposed.GetProperty("proposal").GetProperty("id").GetGuid())).StatusCode);

        var items = JsonDocument.Parse(await app.GetRawAsync(app.AdultA, "/api/v1/income/sources?scope=me")).RootElement.GetProperty("items");
        var source = Assert.Single(items.EnumerateArray());
        Assert.Equal(("pension", "private"), (source.GetProperty("kind").GetString(), source.GetProperty("visibility").GetString()));
        var phase = JsonDocument.Parse(await app.GetRawAsync(app.AdultA, $"/api/v1/income/sources/{source.GetProperty("id").GetGuid()}")).RootElement
            .GetProperty("phases")[0].GetProperty("id").GetGuid();

        var document = await DocumentApi.UploadedAsync(app, app.AdultA, DocumentApi.Pdf);
        var link = await AnswerAsync(propose, "propose_link_document",
            new { id = document, body = new { targetKind = "income.phase", targetId = phase, role = "statement" } });
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(app, app.AdultA, link.GetProperty("proposal").GetProperty("id").GetGuid())).StatusCode);
        Assert.Single(JsonDocument.Parse(await app.GetRawAsync(app.AdultA,
            $"{DocumentApi.Documents}?targetKind=income.phase&targetId={phase}")).RootElement.GetProperty("items").EnumerateArray());
    }

    /// <summary>Issue #34 §2.5: a cost report's year is the first integer route parameter.</summary>
    [Fact]
    public async Task A_cost_report_is_proposed_with_its_year_and_written_when_approved()
    {
        await using var app = await NidApp.StartAsync(fixture);
        await using var propose = await ClientAsync(app, TokenPresets.Propose);
        var envelope = await app.NewEnvelopeAsync("Assurance-vie", app.AdultA, Visibility.Shared);
        var envelopes = $"/api/v1/investments/envelopes/{envelope.Value}";
        var holding = JsonDocument.Parse(await (await app.RawAsync(app.AdultA, HttpMethod.Post, $"{envelopes}/holdings", new { name = "Fonds A", kind = "fund" }))
            .Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement.GetProperty("id").GetGuid();
        var body = new { grossReturnPct = 8.0m, totalFeesPct = 2.5m, netReturnPct = 5.5m };

        var (error, text) = await CallAsync(propose, "propose_save_holding_cost_report", new { id = envelope.Value, holdingId = holding, year = "2024", body });
        Assert.True(error);
        Assert.Matches(@"- payload\.year \([^)]*\): An integer is required\.", text);

        var proposed = await AnswerAsync(propose, "propose_save_holding_cost_report", new { id = envelope.Value, holdingId = holding, year = 2024, body });
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(app, app.AdultA, proposed.GetProperty("proposal").GetProperty("id").GetGuid())).StatusCode);
        Assert.Equal(5.5m, JsonDocument.Parse(await app.GetRawAsync(app.AdultA, $"{envelopes}/holdings/{holding}/cost-reports/2024")).RootElement
            .GetProperty("netReturnPct").GetDecimal());
    }

    /// <summary>Issue #179: a document already in Nid is linked to an income period, an ended one included, without a pay change.</summary>
    [Fact]
    public async Task A_document_link_is_proposed_without_a_target_item_and_linked_when_approved()
    {
        await using var app = await NidApp.StartAsync(fixture);
        await using var propose = await ClientAsync(app, TokenPresets.Propose);
        var source = await app.NewIncomeSourceAsync("Salaire", Visibility.Shared, (app.AdultA, 10_000));
        var phase = JsonDocument.Parse(await app.GetRawAsync(app.AdultA, $"/api/v1/income/sources/{source.Value}")).RootElement
            .GetProperty("phases")[0].GetProperty("id").GetGuid();
        var document = await DocumentApi.UploadedAsync(app, app.AdultA, DocumentApi.Pdf);
        async Task<JsonElement> LinkedAsync() => JsonDocument.Parse(await app.GetRawAsync(app.AdultA,
            $"{DocumentApi.Documents}?targetKind=income.phase&targetId={phase}")).RootElement.GetProperty("items");

        var proposed = await AnswerAsync(propose, "propose_link_document",
            new { id = document, body = new { targetKind = "income.phase", targetId = phase, role = "payslip" } });

        var proposal = proposed.GetProperty("proposal");
        Assert.Equal(("documents.link_document", JsonValueKind.Null), (proposal.GetProperty("kind").GetString(), proposal.GetProperty("targetItemId").ValueKind));
        Assert.Equal(0, (await LinkedAsync()).GetArrayLength());

        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(app, app.AdultA, proposal.GetProperty("id").GetGuid())).StatusCode);
        var linked = Assert.Single((await LinkedAsync()).EnumerateArray());
        Assert.Equal(document, linked.GetProperty("id").GetGuid());
        Assert.Equal("payslip", Assert.Single(linked.GetProperty("links").EnumerateArray()).GetProperty("role").GetString());
        Assert.Single(JsonDocument.Parse(await app.GetRawAsync(app.AdultA, $"/api/v1/income/sources/{source.Value}")).RootElement.GetProperty("phases").EnumerateArray());
    }

    /// <summary>Bank sync §8: associating a bank account is a web write like the others; its <c>{id}</c> is a bank account, no item.</summary>
    [Fact]
    public async Task A_bank_account_update_is_proposed_without_a_target_and_applied_when_approved()
    {
        await using var app = await BankingApi.StartAsync(fixture);
        await BankingApi.ConnectAsync(app, app.AdultA, "code", BankingApi.Account("uid", "hash", null, "Courant"));
        var account = (await BankingApi.AccountsAsync(app, app.AdultA))[0].GetProperty("id").GetGuid();
        var envelope = await app.NewEnvelopeAsync("Courant", app.AdultA, Visibility.Private);
        async Task<JsonValueKind> AssociatedAsync() => (await BankingApi.AccountsAsync(app, app.AdultA))[0].GetProperty("envelopeId").ValueKind;
        await using var propose = await ClientAsync(app, TokenPresets.Propose);

        var (error, _) = await CallAsync(propose, "propose_bank_account_update", new { id = Guid.NewGuid(), body = new { ignored = true } });
        Assert.True(error); // the dry run meets the route's « not found »

        var proposed = await AnswerAsync(propose, "propose_bank_account_update", new { id = account, body = new { envelopeId = envelope.Value } });
        var proposal = proposed.GetProperty("proposal");
        Assert.Equal(("banking.bank_account_update", JsonValueKind.Null), (proposal.GetProperty("kind").GetString(), proposal.GetProperty("targetItemId").ValueKind));
        Assert.Equal(JsonValueKind.Null, await AssociatedAsync());

        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(app, app.AdultA, proposal.GetProperty("id").GetGuid())).StatusCode);
        Assert.Equal(envelope.Value, (await BankingApi.AccountsAsync(app, app.AdultA))[0].GetProperty("envelopeId").GetGuid());
    }

    [Fact]
    public async Task A_refused_field_is_named_by_its_payload_path_and_nothing_is_proposed()
    {
        await using var app = await NidApp.StartAsync(fixture);
        await using var propose = await ClientAsync(app, TokenPresets.Propose);
        var body = PropertyApi.Home(app);
        body["purchasePrice"] = "250 000,00";

        var (error, text) = await CallAsync(propose, "propose_create_property", new { body });

        Assert.True(error);
        Assert.Matches("^[a-z_]+\\.[a-z_]+: ", text);
        Assert.Contains("- payload.body.purchasePrice (", text);
        Assert.Equal(0, (await PendingAsync(app, app.AdultA)).GetArrayLength());
        Assert.Equal(0, await PropertyCountAsync(app));
    }

    [Fact]
    public async Task Applying_directly_needs_write_direct_and_then_writes_at_once()
    {
        await using var app = await NidApp.StartAsync(fixture);
        await using (var propose = await ClientAsync(app, TokenPresets.Propose))
        {
            var (error, text) = await CallAsync(propose, "propose_create_property", new { body = PropertyApi.Home(app), apply = true });
            Assert.True(error);
            Assert.Contains("write:direct", text);
        }

        await using var direct = await ClientAsync(app, TokenPresets.Direct);
        var applied = await AnswerAsync(direct, "propose_create_property", new { body = PropertyApi.Home(app), apply = true });
        Assert.Equal("applied", applied.GetProperty("outcome").GetString());
        Assert.Equal("Maison", (await PropertyApi.PropertyAsync(app, applied.GetProperty("appliedRefs")[0].GetGuid())).GetProperty("name").GetString());
        Assert.Equal(0, (await PendingAsync(app, app.AdultA)).GetArrayLength());
    }

    /// <summary>Savings goals §5: a progress entry's route names its date, an ISO date the tool reads and replays.</summary>
    [Fact]
    public async Task A_goal_progress_entry_is_written_through_its_date_route_parameter()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var goal = await app.NewGoalAsync("Voyage", app.AdultA);
        await using var direct = await ClientAsync(app, TokenPresets.Direct);

        var (error, text) = await CallAsync(direct, "propose_record_goal_progress", new { id = goal.Value, on = "15/10/2025", body = new { amount = "100" }, apply = true });
        Assert.True(error);
        Assert.Matches(@"- payload\.on \([^)]*\): An ISO date \(yyyy-mm-dd\) is required\.", text);

        var applied = await AnswerAsync(direct, "propose_record_goal_progress", new { id = goal.Value, on = "2025-10-15", body = new { amount = "100" }, apply = true });
        Assert.Equal("applied", applied.GetProperty("outcome").GetString());
        await using var scope = app.Services.CreateAsyncScope();
        var entry = Assert.Single(await scope.ServiceProvider.GetRequiredService<Nid.Goals.Application.IGoalStore>().EntriesOfAsync([goal], TestContext.Current.CancellationToken));
        Assert.Equal((new NodaTime.LocalDate(2025, 10, 15), 100m), (entry.On, entry.Amount));
    }

    [Fact]
    public async Task A_change_to_an_item_targets_it_and_another_adults_private_item_is_not_found()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var source = await McpSeed.IncomeSourceAsync(app, app.AdultA);
        var hidden = await app.NewEnvelopeAsync("Privé", app.AdultB, Visibility.Private);
        await using var propose = await ClientAsync(app, TokenPresets.Propose);

        var bonus = await AnswerAsync(propose, "propose_add_one_off_income", new
        {
            id = source, body = new { occurredOn = "2025-06-20", amount = new { amount = "1500.00", currency = "EUR" }, note = "Prime" },
        });
        Assert.Equal(source, bonus.GetProperty("proposal").GetProperty("targetItemId").GetGuid());
        // The other adult reads the shared source but cannot write it, so its proposal is not theirs to decide nor to see pending.
        Assert.Empty((await PendingAsync(app, app.AdultB)).EnumerateArray());
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(app, app.AdultA, bonus.GetProperty("proposal").GetProperty("id").GetGuid())).StatusCode);
        var detail = JsonDocument.Parse(await app.GetRawAsync(app.AdultA, $"/api/v1/income/sources/{source}")).RootElement;
        Assert.Contains("1500", detail.GetRawText());

        Assert.Equal((true, "NOT_FOUND: The requested item was not found."), await CallAsync(propose, "propose_add_valuation", new
        {
            id = hidden.Value, body = new { asOf = "2025-09-30", amount = new { amount = "1.00", currency = "EUR" } },
        }));
    }

    /// <summary>Issue #208: the contract terms are set through the edit tool, approved, then read back by the web's route.</summary>
    [Fact]
    public async Task Contract_terms_are_proposed_through_edit_subscription_and_set_when_approved()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await app.NewMonthlyAsync(app.AdultA, 10m);
        await using var propose = await ClientAsync(app, TokenPresets.Propose);

        var proposed = await AnswerAsync(propose, "propose_edit_subscription", new
        {
            id = id.Value,
            body = new { anniversaryOn = "2026-03-01", notice = new { count = 2, unit = "month" }, cancellableFrom = "2026-03-01" },
        });
        Assert.Equal(id.Value, proposed.GetProperty("proposal").GetProperty("targetItemId").GetGuid());
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(app, app.AdultA, proposed.GetProperty("proposal").GetProperty("id").GetGuid())).StatusCode);

        var terms = JsonDocument.Parse(await app.GetRawAsync(app.AdultA, $"/api/v1/subscriptions/{id.Value}")).RootElement.GetProperty("contractTerms");
        Assert.Equal("2026-03-01", terms.GetProperty("anniversaryOn").GetString());
        Assert.Equal((2, "month"), (terms.GetProperty("notice").GetProperty("count").GetInt32(), terms.GetProperty("notice").GetProperty("unit").GetString()));
    }

    /// <summary>#11: a proposed address change is only a dry run: the address reaches the geocoder once the adult approves it.</summary>
    [Fact]
    public async Task A_proposed_address_is_geocoded_only_once_approved()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var body = PropertyApi.Home(app);
        body["postalAddress"] = "10 rue de l'Exemple, 69002 Lyon";
        var id = await PropertyApi.NewPropertyAsync(app, body);
        (await app.RawAsync(app.AdultA, HttpMethod.Patch, "/api/v1/admin/household", new { dvfEnabled = true })).EnsureSuccessStatusCode();
        app.Geocoder.Unavailable = false;
        app.Geocoder.Answer = new Nid.RealEstate.Contracts.GeocodeMatch(45.75m, 4.83m, "10 Rue de l'Exemple 69002 Lyon", 0.9m, "69382");
        Assert.Equal(HttpStatusCode.OK, (await app.RawAsync(app.AdultA, HttpMethod.Put, $"{PropertyApi.Properties}/{id}/dvf", new { dwelling = "flat" })).StatusCode);
        await using var propose = await ClientAsync(app, TokenPresets.Propose);

        var proposed = await AnswerAsync(propose, "propose_edit_property", new
        {
            id, body = new { postalAddress = "12 rue de l'Exemple, 69002 Lyon", version = await PropertyApi.VersionAsync(app, id) },
        });
        Assert.Single(app.Geocoder.Calls);

        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(app, app.AdultA, proposed.GetProperty("proposal").GetProperty("id").GetGuid())).StatusCode);
        Assert.Equal(new[] { "10 rue de l'Exemple, 69002 Lyon", "12 rue de l'Exemple, 69002 Lyon" }, app.Geocoder.Calls);
    }

    /// <summary>Issue #208: the insurance is proposed through set_insurance, approved, then read back by the web's route.</summary>
    [Fact]
    public async Task Insurance_is_proposed_through_set_insurance_and_set_when_approved()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await app.NewMonthlyAsync(app.AdultA, 10m);
        var property = await app.NewPropertyAsync("Maison", Visibility.Shared, (app.AdultA, 10_000));
        await using var propose = await ClientAsync(app, TokenPresets.Propose);

        var proposed = await AnswerAsync(propose, "propose_set_insurance", new
        {
            id = id.Value,
            body = new
            {
                kind = "home", propertyId = property.Value, policyNumber = "HX-123",
                guarantees = new[] { new { label = "Fire", ceiling = "100 000 EUR", deductible = "150 EUR" } },
            },
        });
        Assert.Equal(id.Value, proposed.GetProperty("proposal").GetProperty("targetItemId").GetGuid());
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(app, app.AdultA, proposed.GetProperty("proposal").GetProperty("id").GetGuid())).StatusCode);

        var insurance = JsonDocument.Parse(await app.GetRawAsync(app.AdultA, $"/api/v1/subscriptions/{id.Value}")).RootElement.GetProperty("insurance");
        Assert.Equal("home", insurance.GetProperty("kind").GetString());
        Assert.Equal(property.Value, insurance.GetProperty("property").GetProperty("id").GetGuid());
        Assert.Equal("Fire", insurance.GetProperty("guarantees")[0].GetProperty("label").GetString());
    }

    /// <summary>A co-owner who cannot read the property proposes with keepProperty: once approved, the stored link is still there.</summary>
    [Fact]
    public async Task A_set_insurance_proposal_with_keep_property_keeps_a_stored_link_once_approved()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var id = await app.NewOwnedSubscriptionAsync("Home insurance", Visibility.Shared, (app.AdultA, 5_000), (app.AdultB, 5_000));
        var property = await app.NewPropertyAsync("Private house", Visibility.Private, (app.AdultA, 10_000));
        (await app.RawAsync(app.AdultA, HttpMethod.Put, $"/api/v1/subscriptions/{id.Value}/insurance",
            new { kind = "home", propertyId = property.Value, guarantees = new[] { new { label = "Fire" } } })).EnsureSuccessStatusCode();
        await using var propose = await ClientAsync(app, TokenPresets.Propose, app.AdultB);

        var proposed = await AnswerAsync(propose, "propose_set_insurance", new
        {
            id = id.Value,
            body = new { kind = "home", keepProperty = true, policyNumber = "HX-999", guarantees = new[] { new { label = "Fire" }, new { label = "Flood" } } },
        });
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync(app, app.AdultB, proposed.GetProperty("proposal").GetProperty("id").GetGuid())).StatusCode);

        var insurance = JsonDocument.Parse(await app.GetRawAsync(app.AdultA, $"/api/v1/subscriptions/{id.Value}")).RootElement.GetProperty("insurance");
        Assert.Equal(property.Value, insurance.GetProperty("property").GetProperty("id").GetGuid());
        Assert.Equal("HX-999", insurance.GetProperty("policyNumber").GetString());
        Assert.Equal(2, insurance.GetProperty("guarantees").GetArrayLength());
    }
}
