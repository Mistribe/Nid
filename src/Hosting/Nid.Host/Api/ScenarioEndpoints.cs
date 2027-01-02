using Nid.Core.Application.Projection;
using Nid.Core.Application.Scenarios;
using Nid.Core.Contracts;
using Nid.Platform.Contracts;
using UnambitiousFx.Synapse.Abstractions;
using static Nid.Host.Api.SubscriptionEndpoints;

namespace Nid.Host.Api;

public static class ScenarioEndpoints
{
    /// <summary>Property purchase scenario spec §6, and the sale scenarios (issue #416).</summary>
    public static IEndpointRouteBuilder MapScenarioEndpoints(this IEndpointRouteBuilder routes)
    {
        var api = routes.MapGroup("/api/v1/scenarios").RequireAuthorization()
            .AddEndpointFilter<MalformedInputFilter>().AddEndpointFilter<ActorFilter>();

        api.MapGet("", async (string? scope, IInvoker invoker, CancellationToken ct)
            => await FieldReader.Run(invoker, r => new ListScenariosQuery(r.Scope(scope)), list => list, ct))
            .Returns<ScenarioList>();

        api.MapPost("", async (ScenarioBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var command = body.ToCreate(reader);
                return command is null
                    ? reader.Problem()
                    : (await invoker.InvokeAsync(command, ct)).ToHttp(id => new IdResponse(id.Value), StatusCodes.Status201Created);
            })
            .Returns<IdResponse>(StatusCodes.Status201Created);

        api.MapPost("/simulate", async (SimulateBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var document = ReadDocument(body.Document, reader);
                var scope = reader.Scope(body.Scope);
                return document is null || !reader.Ok
                    ? reader.Problem()
                    : (await invoker.InvokeAsync(new SimulateScenarioQuery(scope, document), ct)).ToHttp(view => view);
            })
            .Returns<ScenarioResultView>();

        // The down payment and what is left to borrow, before the loans a simulation needs are typed.
        api.MapPost("/funding", async (FundingSummaryBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var query = new SummarizeFundingQuery(
                    reader.Scope(body.Scope), Amounts(reader, body.Costs, "costs"), Amounts(reader, body.Envelopes, "envelopes"), ReadPurchaseSale(body.Sale, reader));
                return !reader.Ok ? reader.Problem() : (await invoker.InvokeAsync(query, ct)).ToHttp(view => view);
            })
            .Returns<FundingSummaryView>();

        api.MapGet("/defaults", async (string? scope, IInvoker invoker, CancellationToken ct)
            => await FieldReader.Run(invoker, r => new GetScenarioDefaultsQuery(r.Scope(scope)), view => view, ct))
            .Returns<ScenarioDefaultsView>();

        // Net worth projection spec §14: the base and 1 to 3 scenarios, projections or purchases, on the request's grid.
        api.MapGet("/compare", async (string? scope, string? horizon, string? ids, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var list = ParseIds(ids, reader);
                var visibility = reader.Scope(scope);
                var span = ProjectionEndpoints.ParseHorizon(horizon, reader);
                return !reader.Ok
                    ? reader.Malformed()
                    : (await invoker.InvokeAsync(new CompareScenariosQuery(visibility, span, list), ct))
                        .ToHttp(view => view);
            })
            .Returns<ProjectionCompareView>();

        api.MapGet("/{id:guid}", async (Guid id, IInvoker invoker, CancellationToken ct)
            => (await invoker.InvokeAsync(new GetScenarioQuery(new ItemId(id)), ct)).ToHttp(view => view))
            .Returns<ScenarioView>();

        api.MapPut("/{id:guid}", async (Guid id, ScenarioBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var command = body.ToReplace(reader, new ItemId(id));
                return command is null
                    ? reader.Problem()
                    : (await invoker.InvokeAsync(command, ct)).ToHttp(view => view);
            })
            .Returns<ScenarioView>();

        api.MapDelete("/{id:guid}", async (Guid id, IInvoker invoker, CancellationToken ct) =>
            {
                var result = await invoker.InvokeAsync(new DeleteScenarioCommand(new ItemId(id)), ct);
                return result.TryGetValue(out _) ? Results.NoContent() : result.ToHttp(x => x);
            })
            .ReturnsNoContent();

        MapSaleScenarioEndpoints(routes);
        return routes;
    }

    /// <summary>Issue #416: the sale scenarios' own routes; the list, the deletion and « Comparer » are the purchases'.</summary>
    private static void MapSaleScenarioEndpoints(IEndpointRouteBuilder routes)
    {
        var api = routes.MapGroup("/api/v1/scenarios/sale").RequireAuthorization()
            .AddEndpointFilter<MalformedInputFilter>().AddEndpointFilter<ActorFilter>();

        api.MapPost("/simulate", async (SimulateSaleBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var document = ReadSale(body.Document, reader);
                var scope = reader.Scope(body.Scope);
                return document is null || !reader.Ok
                    ? reader.Problem()
                    : (await invoker.InvokeAsync(new SimulateSaleScenarioQuery(scope, document), ct)).ToHttp(view => view);
            })
            .Returns<SaleResultView>();

        api.MapPost("", async (SaleScenarioBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var (name, visibility, document) = body.Fields(reader);
                var scope = reader.Scope(body.Scope);
                return !reader.Ok
                    ? reader.Problem()
                    : (await invoker.InvokeAsync(new CreateSaleScenarioCommand(name!, visibility, (body.Owners ?? [])
                        .Select(o => new OwnerShare(new PersonId(o.PersonId), o.ShareBp)).ToList(), scope, document!), ct))
                        .ToHttp(id => new IdResponse(id.Value), StatusCodes.Status201Created);
            })
            .Returns<IdResponse>(StatusCodes.Status201Created);

        api.MapGet("/{id:guid}", async (Guid id, IInvoker invoker, CancellationToken ct)
            => (await invoker.InvokeAsync(new GetSaleScenarioQuery(new ItemId(id)), ct)).ToHttp(view => view))
            .Returns<SaleScenarioView>();

        api.MapPut("/{id:guid}", async (Guid id, SaleScenarioBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var (name, visibility, document) = body.Fields(reader);
                var scope = reader.Scope(body.Scope);
                return !reader.Ok
                    ? reader.Problem()
                    : (await invoker.InvokeAsync(new ReplaceSaleScenarioCommand(new ItemId(id), name!, visibility, scope, document!), ct))
                        .ToHttp(view => view);
            })
            .Returns<SaleScenarioView>();
    }

    public sealed record SimulateSaleBody(string? Scope, SaleScenarioDocView? Document);

    /// <summary>The document is the shape the reads answer with (<see cref="SaleScenarioDocView"/>); owners are read on creation only.</summary>
    public sealed record SaleScenarioBody(string? Name, string? Visibility, IReadOnlyList<OwnerBody>? Owners, string? Scope, SaleScenarioDocView? Document)
    {
        internal (string? Name, Visibility Visibility, SaleScenario? Document) Fields(FieldReader reader)
        {
            var name = reader.Text(Name, "name");
            var visibility = reader.Visibility(Visibility ?? "shared", "visibility");
            var document = ReadSale(Document, reader);
            return (name, visibility ?? default, document);
        }
    }

    private static SaleScenario? ReadSale(SaleScenarioDocView? body, FieldReader reader)
    {
        if (body is null) { reader.Add("document", "request.required", "A document is required."); return null; }
        if (body.Property is null) reader.Add("property", "request.required", "A property is required.");
        // A missing date binds to the default LocalDate; an unreadable one never gets here (the binder answers 400).
        if (body.SaleOn == default) reader.Add("saleOn", "request.required", "A sale date is required.");
        var document = new SaleScenario(
            body.Version, body.Property ?? default, body.SaleOn, Amount(reader, body.Price, "price"), Amount(reader, body.AgencyFees, "agencyFees"),
            Amount(reader, body.Penalties, "penalties"), body.HorizonYears);
        return reader.Ok ? document : null;
    }

    /// <summary>Spec §14.1: comma-separated ids, in order; a part that is no id is a bad request at <c>ids</c> (the count is the handler's rule).</summary>
    private static List<ItemId> ParseIds(string? ids, FieldReader reader)
    {
        var list = new List<ItemId>();
        foreach (var part in (ids ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (Guid.TryParse(part, out var id)) list.Add(new ItemId(id));
            else reader.Add("ids", MalformedInputFilter.Code, $"'{part}' is not a scenario id.");
        return list;
    }

    /// <summary>The document is the same shape as the one the reads answer with; a missing member is read as such, never passed on as null.</summary>
    public sealed record ScenarioBody(string? Name, string? Visibility, IReadOnlyList<OwnerBody>? Owners, string? Scope, PropertyPurchaseView? Document)
    {
        internal CreateScenarioCommand? ToCreate(FieldReader reader)
            => Fields(reader) is var (name, visibility, scope, document)
                ? new CreateScenarioCommand(name, visibility, (Owners ?? []).Select(o => new OwnerShare(new PersonId(o.PersonId), o.ShareBp)).ToList(),
                    scope, document)
                : null;

        internal ReplaceScenarioCommand? ToReplace(FieldReader reader, ItemId id)
            => Fields(reader) is var (name, visibility, scope, document) ? new ReplaceScenarioCommand(id, name, visibility, scope, document) : null;

        private (string, Visibility, VisibilityScope, PropertyPurchase)? Fields(FieldReader reader)
        {
            var name = reader.Text(Name, "name");
            var visibility = reader.Visibility(Visibility ?? "shared", "visibility");
            var scope = reader.Scope(Scope);
            var document = ReadDocument(Document, reader);
            return reader.Ok ? (name!, visibility!.Value, scope, document!) : null;
        }
    }

    public sealed record SimulateBody(string? Scope, PropertyPurchaseView? Document);

    /// <summary><c>Costs</c>: the price, its fees and the loans' fees; <c>Envelopes</c>: what each one gives.</summary>
    public sealed record FundingSummaryBody(string? Scope, IReadOnlyList<string>? Costs, IReadOnlyList<string>? Envelopes, PurchaseSaleView? Sale);

    private static List<decimal> Amounts(FieldReader reader, IReadOnlyList<string>? values, string path)
        => (values ?? []).Select((v, i) => Amount(reader, v, $"{path}[{i}]")).ToList();

    private static PurchaseSale? ReadPurchaseSale(PurchaseSaleView? sold, FieldReader reader)
    {
        if (sold is null) return null;
        if (sold.Property is null) reader.Add("sale.property", "request.required", "A property is required.");
        if (sold.SaleOn == default) reader.Add("sale.saleOn", "request.required", "A sale date is required.");
        return new PurchaseSale(
            sold.Property ?? default, sold.SaleOn, Amount(reader, sold.Price, "sale.price"), Amount(reader, sold.AgencyFees, "sale.agencyFees"),
            Amount(reader, sold.Penalties, "sale.penalties"));
    }

    private static PropertyPurchase? ReadDocument(PropertyPurchaseView? body, FieldReader reader)
    {
        if (body is null) { reader.Add("document", "request.required", "A document is required."); return null; }
        // A missing date binds to the default LocalDate; an unreadable one never gets here (the binder answers 400).
        if (body.PurchaseOn == default) reader.Add("purchaseOn", "request.required", "A purchase date is required.");
        PurchaseUse use = default;
        if (body.Use == "primary") use = PurchaseUse.Primary;
        else if (body.Use == "rental") use = PurchaseUse.Rental;
        else reader.Add("use", "request.use", "A use is primary or rental.");

        var funding = (body.Funding ?? []).Select((f, i) => new FundingLine(f.Item, Amount(reader, f.Amount, $"funding[{i}].amount"))).ToList();
        var loans = new List<ScenarioLoan>();
        for (var i = 0; i < (body.Loans?.Count ?? 0); i++)
        {
            var l = body.Loans![i];
            var at = $"loans[{i}]";
            ScenarioDeferral? deferral = null;
            if (l.Deferral is { } d)
            {
                var kind = d.Kind switch { "partial" => DeferralKind.Partial, "total" => DeferralKind.Total, _ => (DeferralKind?)null };
                if (kind is null) reader.Add($"{at}.deferral.kind", "request.kind", "A deferral is partial or total.");
                deferral = new ScenarioDeferral(kind ?? default, d.Months);
            }
            ScenarioInsurance insurance = new(default, 0m);
            if (l.Insurance is null) reader.Add($"{at}.insurance", "request.required", "An insurance is required.");
            else if (l.Insurance.Kind == "rate_on_initial")
                insurance = new(ScenarioInsuranceKind.RateOnInitial, Rate(reader, l.Insurance.Value, $"{at}.insurance.value"));
            else if (l.Insurance.Kind == "fixed_monthly")
                insurance = new(ScenarioInsuranceKind.FixedMonthly, Amount(reader, l.Insurance.Value, $"{at}.insurance.value"));
            else reader.Add($"{at}.insurance.kind", "request.kind", "An insurance is rate_on_initial or fixed_monthly.");
            loans.Add(new ScenarioLoan(
                l.Name ?? "", Amount(reader, l.Amount, $"{at}.amount"), Rate(reader, l.Rate, $"{at}.rate"), l.Months, deferral, insurance,
                Amount(reader, l.FileFees, $"{at}.fileFees"), Amount(reader, l.GuaranteeFees, $"{at}.guaranteeFees")));
        }

        ScenarioAssumptions? assumptions = null;
        if (body.Assumptions is not { } a) reader.Add("assumptions", "request.required", "Assumptions are required.");
        else if (a.ClassRates is null) reader.Add("assumptions.classRates", "request.required", "Class rates are required.");
        else
            assumptions = new ScenarioAssumptions(
                a.HorizonYears, a.ClassRates.ToDictionary(r => r.Key, r => Rate(reader, r.Value, $"assumptions.classRates.{r.Key}")),
                a.PropertyGrowth is null ? null : Rate(reader, a.PropertyGrowth, "assumptions.propertyGrowth"),
                Amount(reader, a.MonthlySavings, "assumptions.monthlySavings"), a.SavingsClass ?? "");

        var document = new PropertyPurchase(
            body.Version, use, body.PurchaseOn, Amount(reader, body.Price, "price"), Amount(reader, body.NotaryFees, "notaryFees"),
            Amount(reader, body.AgencyFees, "agencyFees"), Amount(reader, body.OtherCosts, "otherCosts"),
            Amount(reader, body.MonthlyCharges, "monthlyCharges"), Amount(reader, body.CurrentRent, "currentRent"),
            Amount(reader, body.ExpectedRent, "expectedRent"), body.VacancyMonths, body.RentalRegime, funding, loans, assumptions!)
        {
            Sale = ReadPurchaseSale(body.Sale, reader),
        };
        return reader.Ok ? document : null;
    }

    /// <summary>A percent string as a fraction; absent is 0. Its bounds are the scenario validators' (#515).</summary>
    private static decimal Rate(FieldReader reader, string? value, string path) => reader.Decimal(value, path) / 100 ?? 0m;

    /// <summary>A decimal string; absent is 0. Its bounds are the scenario validators' (#515).</summary>
    private static decimal Amount(FieldReader reader, string? value, string path) => reader.Decimal(value, path) ?? 0m;
}
