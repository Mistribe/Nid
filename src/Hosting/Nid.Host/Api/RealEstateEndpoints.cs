using Nid.Core.Contracts;
using Nid.RealEstate.Application;
using Nid.RealEstate.Application.Dvf;
using Nid.RealEstate.Application.Irl;
using Nid.RealEstate.Contracts;
using Nid.RealEstate.Domain;
using NodaTime;
using NodaTime.Text;
using UnambitiousFx.Synapse.Abstractions;
using static Nid.Host.Api.SubscriptionEndpoints;

namespace Nid.Host.Api;

/// <summary>Spec 3A2 §4: <c>/api/v1/realestate</c>. Every body member is read through <see cref="FieldReader"/>: a missing one binds to null.</summary>
public static class RealEstateEndpoints
{
    /// <summary><c>Value</c>: a decimal string, like every amount on the wire; <c>PublishedOn</c>: the Journal officiel's date.</summary>
    public sealed record IrlValueBody(string? Value, string? PublishedOn);

    public static IEndpointRouteBuilder MapRealEstateEndpoints(this IEndpointRouteBuilder routes)
    {
        var api = routes.MapGroup("/api/v1/realestate").RequireAuthorization()
            .AddEndpointFilter<MalformedInputFilter>().AddEndpointFilter<ActorFilter>();

        api.MapPost("/irl/sync", async (IInvoker invoker, CancellationToken ct)
            => (await invoker.InvokeAsync(new RequestIrlSyncCommand(), ct)).ToHttp(r => r, StatusCodes.Status202Accepted))
            .Returns<IrlSyncRequested>(StatusCodes.Status202Accepted);

        api.MapGet("/irl", async (int? page, IInvoker invoker, CancellationToken ct)
            => (await invoker.InvokeAsync(new GetIrlAdminQuery(page), ct)).ToHttp(r => r))
            .Returns<IrlValuePage>();

        api.MapGet("/irl/runs", async (int? page, IInvoker invoker, CancellationToken ct)
            => (await invoker.InvokeAsync(new GetIrlRunsQuery(page), ct)).ToHttp(r => r))
            .Returns<IrlRunPage>();

        api.MapPut("/irl/{year:int}/{quarter:int}", async (int year, int quarter, IrlValueBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                if (!decimal.TryParse(body.Value, System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var value))
                    reader.Add("value", "request.amount", "An IRL value is a decimal string such as \"148.37\".");
                var publishedOn = reader.Date(body.PublishedOn, "publishedOn");
                return !reader.Ok
                    ? reader.Problem()
                    : (await invoker.InvokeAsync(new SetIrlValueCommand(year, quarter, value, publishedOn!.Value), ct)).ToHttp(r => r);
            })
            .Returns<IrlValueView>();

        api.MapPost("/dvf/sync", async (IInvoker invoker, CancellationToken ct)
            => (await invoker.InvokeAsync(new RequestDvfSyncCommand(), ct)).ToHttp(r => r, StatusCodes.Status202Accepted))
            .Returns<DvfSyncRequested>(StatusCodes.Status202Accepted);

        api.MapGet("/dvf/runs", async (int? page, IInvoker invoker, CancellationToken ct)
            => (await invoker.InvokeAsync(new GetDvfRunsQuery(page), ct)).ToHttp(r => r))
            .Returns<DvfRunPage>();

        api.MapGet("/dvf/departements", async (IInvoker invoker, CancellationToken ct)
            => (await invoker.InvokeAsync(new GetDvfDepartementsQuery(), ct)).ToHttp(r => r))
            .Returns<DvfDepartementList>();

        api.MapGet("/loans", async (string? scope, bool? ended, Guid? envelope, bool? unfinanced, bool? writable, IInvoker invoker, CancellationToken ct)
            => await FieldReader.Run(invoker, r => new ListLoansQuery(r.Scope(scope), ended ?? false, envelope is { } e ? new ItemId(e) : null, unfinanced ?? false, writable ?? false), list => list, ct))
            .Returns<LoanList>();

        api.MapGet("/loans/overview", async (string? scope, IInvoker invoker, CancellationToken ct)
            => await FieldReader.Run(invoker, r => new GetLoansOverviewQuery(r.Scope(scope)), overview => overview, ct))
            .Returns<LoansOverview>();

        api.MapPost("/loans/overview/simulations", async (LoansSimulationBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var query = body.ToQuery(reader);
                return query is null ? reader.Problem() : (await invoker.InvokeAsync(query, ct)).ToHttp(simulation => simulation);
            })
            .Returns<LoansSimulation>();

        api.MapGet("/loans/{id:guid}", async (Guid id, IInvoker invoker, CancellationToken ct)
            => (await invoker.InvokeAsync(new GetLoanQuery(new ItemId(id)), ct)).ToHttp(detail => detail))
            .Returns<LoanDetail>();

        api.MapPost("/loans/{id:guid}/archive", async (Guid id, ArchiveLoanBody body, IInvoker invoker, CancellationToken ct)
            => await FieldReader.Run(invoker, r => new ArchiveLoanCommand(new ItemId(id), r.RequiredDate(body.On, "on")), x => new IdResponse(x.Value), ct))
            .Returns<IdResponse>();

        api.MapPost("/loans/{id:guid}/unarchive", async (Guid id, IInvoker invoker, CancellationToken ct)
            => (await invoker.InvokeAsync(new UnarchiveLoanCommand(new ItemId(id)), ct)).ToHttp(x => new IdResponse(x.Value)))
            .Returns<IdResponse>();

        api.MapGet("/loans/{id:guid}/deletion", async (Guid id, IInvoker invoker, CancellationToken ct)
            => (await invoker.InvokeAsync(new LoanDeletionQuery(new ItemId(id)), ct)).ToHttp(preview => preview))
            .Returns<ItemDeletionPreview>();

        api.MapDelete("/loans/{id:guid}", async (Guid id, uint? version, IInvoker invoker, CancellationToken ct) =>
            {
                // A missing version answers 422 at `version`: it would otherwise bind to 0 and pass for a conflict.
                var reader = new FieldReader();
                if (RequireVersion(reader, version) is not { } read)
                    return reader.Problem();
                var result = await invoker.InvokeAsync(new DeleteLoanCommand(new ItemId(id), read), ct);
                return result.TryGetValue(out _) ? Results.NoContent() : result.ToHttp(x => x);
            })
            .ReturnsNoContent();

        api.MapGet("/loans/{id:guid}/schedule", async (Guid id, IInvoker invoker, CancellationToken ct)
            => (await invoker.InvokeAsync(new GetLoanScheduleQuery(new ItemId(id)), ct)).ToHttp(schedule => schedule))
            .Returns<LoanScheduleView>();

        api.MapPost("/loans/{id:guid}/simulations", async (Guid id, LoanSimulationBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var query = body.ToQuery(new ItemId(id), reader);
                return query is null ? reader.Problem() : (await invoker.InvokeAsync(query, ct)).ToHttp(simulation => simulation);
            })
            .Returns<LoanSimulationView>();

        api.MapPost("/loans/{id:guid}/simulations/renegotiation", async (Guid id, LoanRenegotiationBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var query = body.ToQuery(new ItemId(id), reader);
                return query is null ? reader.Problem() : (await invoker.InvokeAsync(query, ct)).ToHttp(simulation => simulation);
            })
            .Returns<LoanRenegotiationView>();

        api.MapPost("/loans/{id:guid}/simulations/insurance", async (Guid id, LoanInsuranceComparisonBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var query = body.ToQuery(new ItemId(id), reader);
                return query is null ? reader.Problem() : (await invoker.InvokeAsync(query, ct)).ToHttp(comparison => comparison);
            })
            .Returns<LoanInsuranceComparisonView>();

        api.MapPost("/loans", async (CreateLoanBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var command = body.ToCommand(reader);
                return command is null
                    ? reader.Problem()
                    : (await invoker.InvokeAsync(command, ct)).ToHttp(id => new IdResponse(id.Value), StatusCodes.Status201Created);
            })
            .Returns<IdResponse>(StatusCodes.Status201Created);

        api.MapPatch("/loans/{id:guid}", async (Guid id, EditLoanBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var command = body.ToCommand(new ItemId(id), reader);
                return command is null ? reader.Problem() : (await invoker.InvokeAsync(command, ct)).ToHttp(x => new IdResponse(x.Value));
            })
            .Returns<IdResponse>();

        api.MapPut("/loans/{id:guid}/contract", async (Guid id, LoanContractBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var command = body.ToCommand(new ItemId(id), reader);
                return command is null ? reader.Problem() : (await invoker.InvokeAsync(command, ct)).ToHttp(x => new IdResponse(x.Value));
            })
            .Returns<IdResponse>();

        api.MapPost("/loans/{id:guid}/fees", async (Guid id, LoanFeeBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var fee = body.Read(reader);
                return fee is null
                    ? reader.Problem()
                    : (await invoker.InvokeAsync(new AddLoanFeeCommand(new ItemId(id), fee), ct))
                        .ToHttp(x => new IdResponse(x), StatusCodes.Status201Created);
            })
            .Returns<IdResponse>(StatusCodes.Status201Created);

        api.MapPut("/loans/{id:guid}/fees/{feeId:guid}", async (Guid id, Guid feeId, LoanFeeBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var fee = body.Read(reader);
                var version = RequireVersion(reader, body.Version);
                return fee is null || version is null
                    ? reader.Problem()
                    : (await invoker.InvokeAsync(new EditLoanFeeCommand(new ItemId(id), feeId, fee, version.Value), ct)).ToHttp(x => new IdResponse(x));
            })
            .Returns<IdResponse>();

        api.MapDelete("/loans/{id:guid}/fees/{feeId:guid}", async (Guid id, Guid feeId, uint? version, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                if (RequireVersion(reader, version) is not { } read)
                    return reader.Problem();
                // Written explicitly, as a phase's removal: ToHttp would still write a JSON body, which a 204 must not carry.
                var result = await invoker.InvokeAsync(new DeleteLoanFeeCommand(new ItemId(id), feeId, read), ct);
                return result.TryGetValue(out _) ? Results.NoContent() : result.ToHttp(x => x);
            })
            .ReturnsNoContent();

        api.MapPost("/loans/{id:guid}/repayments", async (Guid id, LoanRepaymentBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var repayment = body.Read(reader);
                return repayment is null
                    ? reader.Problem()
                    : (await invoker.InvokeAsync(new AddLoanRepaymentCommand(new ItemId(id), repayment), ct))
                        .ToHttp(x => new IdResponse(x), StatusCodes.Status201Created);
            })
            .Returns<IdResponse>(StatusCodes.Status201Created);

        api.MapPut("/loans/{id:guid}/repayments/{eventId:guid}", async (Guid id, Guid eventId, LoanRepaymentBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var repayment = body.Read(reader);
                var version = RequireVersion(reader, body.Version);
                return repayment is null || version is null
                    ? reader.Problem()
                    : (await invoker.InvokeAsync(new EditLoanRepaymentCommand(new ItemId(id), eventId, repayment, version.Value), ct))
                        .ToHttp(x => new IdResponse(x));
            })
            .Returns<IdResponse>();

        api.MapDelete("/loans/{id:guid}/repayments/{eventId:guid}", async (Guid id, Guid eventId, uint? version, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                if (RequireVersion(reader, version) is not { } read)
                    return reader.Problem();
                var result = await invoker.InvokeAsync(new DeleteLoanRepaymentCommand(new ItemId(id), eventId, read), ct);
                return result.TryGetValue(out _) ? Results.NoContent() : result.ToHttp(x => x);
            })
            .ReturnsNoContent();

        // Spec 3F2 §3: the bank's table, pasted as text; read access compares, write access stores and deletes.
        api.MapPost("/loans/{id:guid}/bank-schedule/preview", async (Guid id, BankSchedulePreviewBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var text = BankText(reader, body.Text);
                return text is null
                    ? reader.Problem()
                    : (await invoker.InvokeAsync(new PreviewBankScheduleQuery(new ItemId(id), text), ct)).ToHttp(preview => preview);
            })
            .Returns<BankSchedulePreview>();

        api.MapPut("/loans/{id:guid}/bank-schedule", async (Guid id, BankScheduleBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var text = BankText(reader, body.Text);
                var version = RequireVersion(reader, body.Version);
                return text is null || version is null
                    ? reader.Problem()
                    : (await invoker.InvokeAsync(new ReplaceBankScheduleCommand(new ItemId(id), text, version.Value), ct)).ToHttp(x => new IdResponse(x.Value));
            })
            .Returns<IdResponse>();

        api.MapDelete("/loans/{id:guid}/bank-schedule", async (Guid id, uint? version, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                if (RequireVersion(reader, version) is not { } read)
                    return reader.Problem();
                var result = await invoker.InvokeAsync(new DeleteBankScheduleCommand(new ItemId(id), read), ct);
                return result.TryGetValue(out _) ? Results.NoContent() : result.ToHttp(x => x);
            })
            .ReturnsNoContent();

        api.MapGet("/properties", async (string? scope, bool? archived, IInvoker invoker, CancellationToken ct)
            => await FieldReader.Run(invoker, r => new ListPropertiesQuery(r.Scope(scope), archived ?? false), list => list, ct))
            .Returns<PropertyList>();

        api.MapGet("/properties/overview", async (string? scope, string? span, IInvoker invoker, CancellationToken ct)
            => await FieldReader.Run(invoker, r => new GetPropertiesOverviewQuery(r.Scope(scope), ParseSpan(span, r)), overview => overview, ct))
            .Returns<PropertiesOverview>();

        api.MapGet("/properties/overview/rental", async (string? scope, Guid? property, IInvoker invoker, CancellationToken ct)
            => await FieldReader.Run(invoker, r => new GetPropertiesRentalQuery(r.Scope(scope), property is { } id ? new ItemId(id) : null), rental => rental, ct))
            .Returns<PropertiesRental>();

        api.MapGet("/properties/overview/costs", async (string? scope, Guid? property, IInvoker invoker, CancellationToken ct)
            => await FieldReader.Run(invoker, r => new GetPropertiesCostsQuery(r.Scope(scope), property is { } id ? new ItemId(id) : null), costs => costs, ct))
            .Returns<PropertiesCosts>();

        api.MapGet("/properties/overview/valuation", async (string? scope, IInvoker invoker, CancellationToken ct)
            => await FieldReader.Run(invoker, r => new GetPropertiesValuationQuery(r.Scope(scope)), valuation => valuation, ct))
            .Returns<PropertiesValuation>();

        api.MapGet("/properties/{id:guid}", async (Guid id, IInvoker invoker, CancellationToken ct)
            => (await invoker.InvokeAsync(new GetPropertyQuery(new ItemId(id)), ct)).ToHttp(detail => detail))
            .Returns<PropertyDetail>();

        api.MapPost("/properties/{id:guid}/archive", async (Guid id, ArchivePropertyBody body, IInvoker invoker, CancellationToken ct)
            => await FieldReader.Run(invoker, r => new ArchivePropertyCommand(new ItemId(id), r.RequiredDate(body.On, "on"),
                (body.Loans ?? []).Select(l => new ItemId(l)).ToList()), x => new IdResponse(x.Value), ct))
            .Returns<IdResponse>();

        api.MapPost("/properties/{id:guid}/unarchive", async (Guid id, IInvoker invoker, CancellationToken ct)
            => (await invoker.InvokeAsync(new UnarchivePropertyCommand(new ItemId(id)), ct)).ToHttp(x => new IdResponse(x.Value)))
            .Returns<IdResponse>();

        api.MapGet("/properties/{id:guid}/deletion", async (Guid id, IInvoker invoker, CancellationToken ct)
            => (await invoker.InvokeAsync(new PropertyDeletionQuery(new ItemId(id)), ct)).ToHttp(preview => preview))
            .Returns<ItemDeletionPreview>();

        api.MapDelete("/properties/{id:guid}", async (Guid id, uint? version, IInvoker invoker, CancellationToken ct) =>
            {
                // A missing version answers 422 at `version`: it would otherwise bind to 0 and pass for a conflict.
                var reader = new FieldReader();
                if (RequireVersion(reader, version) is not { } read)
                    return reader.Problem();
                var result = await invoker.InvokeAsync(new DeletePropertyCommand(new ItemId(id), read), ct);
                return result.TryGetValue(out _) ? Results.NoContent() : result.ToHttp(x => x);
            })
            .ReturnsNoContent();

        // Rental receipts spec §4: the receipt of a month (yyyy-mm), by default the latest cash in's.
        api.MapGet("/properties/{id:guid}/receipts", async (Guid id, string? month, IInvoker invoker, CancellationToken ct) =>
            {
                LocalDate? asked = null;
                if (month is not null)
                {
                    var parsed = LocalDatePattern.CreateWithInvariantCulture("yyyy-MM").Parse(month);
                    if (!parsed.Success)
                    {
                        var reader = new FieldReader();
                        reader.Add("month", PropertyCodes.ReceiptMonth, "The month is yyyy-mm.");
                        return reader.Problem();
                    }
                    asked = parsed.Value;
                }
                return (await invoker.InvokeAsync(new GetRentReceiptQuery(new ItemId(id), asked), ct)).ToHttp(view => view);
            })
            .Returns<RentReceiptView>();

        // Rental arrears spec §5: the months still due and the reminder letter's content.
        api.MapGet("/properties/{id:guid}/arrears", async (Guid id, IInvoker invoker, CancellationToken ct)
            => (await invoker.InvokeAsync(new GetPropertyArrearsQuery(new ItemId(id)), ct)).ToHttp(view => view))
            .Returns<PropertyArrearsView>();

        api.MapPost("/properties", async (CreatePropertyBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var command = body.ToCommand(reader);
                return command is null
                    ? reader.Problem()
                    : (await invoker.InvokeAsync(command, ct)).ToHttp(id => new IdResponse(id.Value), StatusCodes.Status201Created);
            })
            .Returns<IdResponse>(StatusCodes.Status201Created);

        api.MapPatch("/properties/{id:guid}", async (Guid id, EditPropertyBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var command = body.ToCommand(new ItemId(id), reader);
                return command is null ? reader.Problem() : (await invoker.InvokeAsync(command, ct)).ToHttp(x => new IdResponse(x.Value));
            })
            .Returns<IdResponse>();

        // Property return spec §5: the return of the whole operation and its assumptions.
        api.MapGet("/properties/{id:guid}/return", async (Guid id, IInvoker invoker, CancellationToken ct)
            => (await invoker.InvokeAsync(new GetPropertyReturnQuery(new ItemId(id)), ct)).ToHttp(view => view))
            .Returns<PropertyReturnView>();

        api.MapPut("/properties/{id:guid}/return-assumptions", async (Guid id, PropertyReturnAssumptionsBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var assumptions = new ReturnAssumptions(
                    body.YearsAfterPinel, LoanBodies.Number(reader, body.ResalePrice, "resalePrice", required: false),
                    LoanBodies.Number(reader, body.ValueGrowth, "valueGrowth", required: false), LoanBodies.Number(reader, body.RentGrowth, "rentGrowth", required: false),
                    LoanBodies.Number(reader, body.ChargesGrowth, "chargesGrowth", required: false), body.VacancyMonths,
                    LoanBodies.Number(reader, body.RentAfterPinel, "rentAfterPinel", required: false),
                    LoanBodies.Number(reader, body.MarginalRate, "marginalRate", required: false), LoanBodies.Number(reader, body.ResaleFees, "resaleFees", required: false));
                return !reader.Ok
                    ? reader.Problem()
                    : (await invoker.InvokeAsync(new SavePropertyReturnAssumptionsCommand(new ItemId(id), assumptions), ct)).ToHttp(x => new IdResponse(x.Value));
            })
            .Returns<IdResponse>();

        api.MapDelete("/properties/{id:guid}/return-assumptions", async (Guid id, IInvoker invoker, CancellationToken ct)
            => (await invoker.InvokeAsync(new ClearPropertyReturnAssumptionsCommand(new ItemId(id)), ct)).ToHttp(x => new IdResponse(x.Value)))
            .Returns<IdResponse>();

        // #11: a property's opt-in to public sales data (DVF) and where the geocoder put it; a GET never sends the address.
        api.MapGet("/properties/{id:guid}/dvf", async (Guid id, IInvoker invoker, CancellationToken ct)
            => (await invoker.InvokeAsync(new GetPropertyDvfQuery(new ItemId(id)), ct)).ToHttp(view => view))
            .Returns<PropertyDvfView>();

        api.MapPut("/properties/{id:guid}/dvf", async (Guid id, PropertyDvfBody body, IInvoker invoker, CancellationToken ct)
            => LoanWire.TryParse<Dwelling>(body.Dwelling, out var dwelling)
                ? (await invoker.InvokeAsync(new OptInPropertyDvfCommand(new ItemId(id), dwelling), ct)).ToHttp(view => view)
                : ResultHttp.Problem(new UnambitiousFx.Functional.Failures.Failure(DvfCodes.InvalidDwelling, "A dwelling is flat or house.",
                    new Dictionary<string, object?> { ["field"] = "dwelling" })))
            .Returns<PropertyDvfView>();

        api.MapDelete("/properties/{id:guid}/dvf", async (Guid id, IInvoker invoker, CancellationToken ct)
            => (await invoker.InvokeAsync(new OptOutPropertyDvfCommand(new ItemId(id)), ct)).ToHttp(view => view))
            .Returns<PropertyDvfView>();

        // « Recalculer »: reads the stored sales only (never the geocoder) and submits the suggestion as a proposal.
        api.MapPost("/properties/{id:guid}/dvf/suggestion", async (Guid id, IInvoker invoker, CancellationToken ct)
            => (await invoker.InvokeAsync(new SuggestPropertyValuationCommand(new ItemId(id)), ct)).ToHttp(r => r))
            .Returns<DvfSuggested>();

        api.MapPost("/properties/{id:guid}/valuations", async (Guid id, PropertyValuationBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var asOf = reader.Date(body.AsOf, "asOf");
                var amount = LoanBodies.Number(reader, body.Amount, "amount");
                return !reader.Ok
                    ? reader.Problem()
                    : (await invoker.InvokeAsync(new RecordPropertyValuationCommand(new ItemId(id), asOf!.Value, amount!.Value, body.Note), ct))
                        .ToHttp(x => new IdResponse(x), StatusCodes.Status201Created);
            })
            .Returns<IdResponse>(StatusCodes.Status201Created);

        api.MapDelete("/properties/{id:guid}/valuations/{valuationId:guid}", async (Guid id, Guid valuationId, IInvoker invoker, CancellationToken ct)
            => (await invoker.InvokeAsync(new VoidPropertyValuationCommand(new ItemId(id), valuationId), ct)).ToHttp(x => new IdResponse(x)))
            .Returns<IdResponse>();

        api.MapPost("/properties/{id:guid}/flows", async (Guid id, PropertyFlowBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var draft = body.Read(reader);
                return draft is null
                    ? reader.Problem()
                    : (await invoker.InvokeAsync(new RecordPropertyFlowCommand(new ItemId(id), draft), ct))
                        .ToHttp(x => new IdResponse(x), StatusCodes.Status201Created);
            })
            .Returns<IdResponse>(StatusCodes.Status201Created);

        api.MapPut("/properties/{id:guid}/flows/{flowId:guid}", async (Guid id, Guid flowId, PropertyFlowBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var draft = body.Read(reader);
                return draft is null
                    ? reader.Problem()
                    : (await invoker.InvokeAsync(new CorrectPropertyFlowCommand(new ItemId(id), flowId, draft), ct)).ToHttp(x => new IdResponse(x));
            })
            .Returns<IdResponse>();

        api.MapDelete("/properties/{id:guid}/flows/{flowId:guid}", async (Guid id, Guid flowId, IInvoker invoker, CancellationToken ct)
            => (await invoker.InvokeAsync(new VoidPropertyFlowCommand(new ItemId(id), flowId), ct)).ToHttp(x => new IdResponse(x)))
            .Returns<IdResponse>();

        api.MapPost("/properties/{id:guid}/recurring-costs", async (Guid id, PropertyRecurringCostBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var cost = body.Read(reader);
                return cost is null
                    ? reader.Problem()
                    : (await invoker.InvokeAsync(new AddPropertyRecurringCostCommand(new ItemId(id), cost), ct))
                        .ToHttp(x => new IdResponse(x), StatusCodes.Status201Created);
            })
            .Returns<IdResponse>(StatusCodes.Status201Created);

        api.MapPut("/properties/{id:guid}/recurring-costs/{costId:guid}", async (Guid id, Guid costId, PropertyRecurringCostBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var cost = body.Read(reader);
                var version = RequireVersion(reader, body.Version);
                return cost is null || version is null
                    ? reader.Problem()
                    : (await invoker.InvokeAsync(new EditPropertyRecurringCostCommand(new ItemId(id), costId, cost, version.Value), ct))
                        .ToHttp(x => new IdResponse(x));
            })
            .Returns<IdResponse>();

        api.MapDelete("/properties/{id:guid}/recurring-costs/{costId:guid}", async (Guid id, Guid costId, uint? version, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                if (RequireVersion(reader, version) is not { } read)
                    return reader.Problem();
                var result = await invoker.InvokeAsync(new DeletePropertyRecurringCostCommand(new ItemId(id), costId, read), ct);
                return result.TryGetValue(out _) ? Results.NoContent() : result.ToHttp(x => x);
            })
            .ReturnsNoContent();
        api.MapPost("/properties/{id:guid}/tenancies", async (Guid id, PropertyTenancyBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var tenancy = body.Read(reader);
                return tenancy is null
                    ? reader.Problem()
                    : (await invoker.InvokeAsync(new AddPropertyTenancyCommand(new ItemId(id), tenancy), ct))
                        .ToHttp(x => new IdResponse(x), StatusCodes.Status201Created);
            })
            .Returns<IdResponse>(StatusCodes.Status201Created);

        api.MapPut("/properties/{id:guid}/tenancies/{tenancyId:guid}", async (Guid id, Guid tenancyId, PropertyTenancyBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var tenancy = body.Read(reader);
                var version = RequireVersion(reader, body.Version);
                return tenancy is null || version is null
                    ? reader.Problem()
                    : (await invoker.InvokeAsync(new EditPropertyTenancyCommand(new ItemId(id), tenancyId, tenancy, version.Value, body.Indexed, body.IrlReferenceQuarter,
                        body.ClearsRentsTrackedFrom), ct))
                        .ToHttp(x => new IdResponse(x));
            })
            .Returns<IdResponse>();

        api.MapDelete("/properties/{id:guid}/tenancies/{tenancyId:guid}", async (Guid id, Guid tenancyId, uint? version, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                if (RequireVersion(reader, version) is not { } read)
                    return reader.Problem();
                var result = await invoker.InvokeAsync(new DeletePropertyTenancyCommand(new ItemId(id), tenancyId, read), ct);
                return result.TryGetValue(out _) ? Results.NoContent() : result.ToHttp(x => x);
            })
            .ReturnsNoContent();

        // Rental spec §3.4: the tenancy's revision of the moment, accepting it, undoing the chain's last one.
        api.MapGet("/properties/{id:guid}/tenancies/{tenancyId:guid}/revision", async (Guid id, Guid tenancyId, IInvoker invoker, CancellationToken ct)
            => (await invoker.InvokeAsync(new GetTenancyRevisionQuery(new ItemId(id), tenancyId), ct)).ToHttp(view => view))
            .Returns<TenancyRevisionView>();

        api.MapPost("/properties/{id:guid}/tenancies/{tenancyId:guid}/revision", async (Guid id, Guid tenancyId, RentRevisionBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var effectiveOn = reader.Date(body.EffectiveOn, "effectiveOn");
                var newRent = LoanBodies.Number(reader, body.NewRent, "newRent", required: false);
                return !reader.Ok
                    ? reader.Problem()
                    : (await invoker.InvokeAsync(new AcceptRentRevisionCommand(new ItemId(id), tenancyId, effectiveOn!.Value, newRent), ct))
                        .ToHttp(x => new IdResponse(x), StatusCodes.Status201Created);
            })
            .Returns<IdResponse>(StatusCodes.Status201Created);

        api.MapDelete("/properties/{id:guid}/tenancies/{tenancyId:guid}/revision", async (Guid id, Guid tenancyId, IInvoker invoker, CancellationToken ct) =>
            {
                var result = await invoker.InvokeAsync(new UndoRentRevisionCommand(new ItemId(id), tenancyId), ct);
                return result.TryGetValue(out _) ? Results.NoContent() : result.ToHttp(x => x);
            })
            .ReturnsNoContent();

        // Spec 3E2 §2: the month's estimates, planned costs and rents of the properties the reader writes.
        api.MapGet("/routine", async (string? on, IInvoker invoker, CancellationToken ct)
            => await FieldReader.Run(invoker, r => new GetPropertyRoutineQuery(r.OptionalDate(on, "on")), view => view, ct))
            .Returns<PropertyRoutineView>();

        // Spec 3E2 §3: all or nothing; the recap names each fact recorded, which the undo voids.
        api.MapPost("/routine", async (PropertyRoutineBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var command = body.ToCommand(reader);
                return command is null ? reader.Problem() : (await invoker.InvokeAsync(command, ct)).ToHttp(recap => recap);
            })
            .Returns<PropertyRoutineRecap>();

        api.MapPost("/routine/undo", async (PropertyRoutineUndoBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var command = body.ToCommand(reader);
                return command is null ? reader.Problem() : (await invoker.InvokeAsync(command, ct)).ToHttp(undone => undone);
            })
            .Returns<PropertyRoutineUndone>();

        return routes;
    }

    /// <summary>A missing version answers 422 at <c>version</c>: it would otherwise bind to 0 and pass for a conflict.</summary>
    /// <summary>Properties dashboard spec §3.2, as the net worth curve: absent is three years, an unknown span refused at <c>span</c>.</summary>
    private static PropertiesSpan ParseSpan(string? span, FieldReader reader)
    {
        switch (span)
        {
            case "12m": return PropertiesSpan.TwelveMonths;
            case null or "3y": return PropertiesSpan.ThreeYears;
            case "all": return PropertiesSpan.All;
            default:
                reader.Add("span", "request.span", $"'{span}' is not a span: send '12m', '3y' or 'all'.");
                return PropertiesSpan.ThreeYears;
        }
    }

    internal static uint? RequireVersion(FieldReader reader, uint? version)
    {
        if (version is null)
            reader.Add("version", "request.required", "The version read with it is required.");
        return version;
    }

    /// <summary>Spec 3F2 §3: the pasted table is required.</summary>
    private static string? BankText(FieldReader reader, string? text)
    {
        if (text is null)
            reader.Add("text", "request.required", "The table's text is required.");
        return text;
    }

    /// <summary>Spec §4: the visibility is required, with no default on the wire; the contract sits at the top level of the body.</summary>
    public sealed record CreateLoanBody(
        string? Name, string? Currency, string? Visibility, IReadOnlyList<OwnerBody>? Borrowers, string? Lender, string? Note,
        string? Principal, string? DisbursedOn, string? FirstPaymentDate, int? TotalPayments, string? Rounding, string? FirstPeriod,
        IReadOnlyList<LoanPhaseBody>? Phases, IReadOnlyList<LoanInsuranceBody>? Insurances, Guid? PropertyId, string? ShareLevel = null,
        Guid? EnvelopeId = null, Guid? AssetId = null)
    {
        internal CreateLoanCommand? ToCommand(FieldReader reader)
        {
            var visibility = reader.Visibility(Visibility, "visibility");
            var level = reader.ShareLevel(ShareLevel, "shareLevel");
            if (!Nid.Core.Contracts.Currency.TryCreate(Currency, out var currency))
                reader.Add("currency", PersonCodes.UnknownCurrency, "A currency is a three-letter ISO 4217 code, in capitals.");
            var borrowers = LoanBodies.Borrowers(reader, Borrowers);
            var contract = LoanBodies.Contract(reader, Principal, DisbursedOn, FirstPaymentDate, TotalPayments, Rounding, FirstPeriod, Phases, Insurances);
            return reader.Ok
                ? new CreateLoanCommand(Name ?? "", currency, visibility!.Value, borrowers!, Lender, Note, contract!,
                    PropertyId is { } property ? new ItemId(property) : null, level!.Value, EnvelopeId is { } envelope ? new ItemId(envelope) : null,
                    AssetId is { } asset ? new ItemId(asset) : null)
                : null;
        }
    }

    /// <summary>
    /// Spec §4: name, lender, note, the linked property (spec 3C1 §4) or SCPI envelope (#180) or asset (#188) and the schedule's reference (spec 3F2 §3), only what is sent;
    /// <c>clear…</c> empties an optional field. Borrowers, visibility and currency are set at creation: the body has no such members (as an income source's).
    /// </summary>
    public sealed record EditLoanBody(
        string? Name, string? Lender, bool ClearLender, string? Note, bool ClearNote, Guid? PropertyId, bool ClearProperty, string? ScheduleSource,
        Guid? EnvelopeId = null, bool ClearEnvelope = false, Guid? AssetId = null, bool ClearAsset = false)
    {
        /// <summary>Spec 3F2 §3: <c>scheduleSource</c> is <c>computed</c> or <c>bank</c>, anything else refused at it (the enum named in full: this member shadows it).</summary>
        internal EditLoanCommand? ToCommand(ItemId id, FieldReader reader)
        {
            var source = ScheduleSource is null ? null : LoanBodies.Wire<Nid.RealEstate.Contracts.ScheduleSource>(reader, ScheduleSource, "scheduleSource");
            return reader.Ok
                ? new EditLoanCommand(id, Name, new LoanDetailsChange(Lender, ClearLender, Note, ClearNote, PropertyId is { } property ? new ItemId(property) : null,
                    ClearProperty, source, EnvelopeId is { } envelope ? new ItemId(envelope) : null, ClearEnvelope,
                    AssetId is { } asset ? new ItemId(asset) : null, ClearAsset))
                : null;
        }
    }

    /// <summary>Spec §4: the whole contract and the <c>version</c> read with it.</summary>
    public sealed record LoanContractBody(
        uint? Version, string? Principal, string? DisbursedOn, string? FirstPaymentDate, int? TotalPayments, string? Rounding,
        string? FirstPeriod, IReadOnlyList<LoanPhaseBody>? Phases, IReadOnlyList<LoanInsuranceBody>? Insurances)
    {
        internal ReplaceLoanContractCommand? ToCommand(ItemId id, FieldReader reader)
        {
            var contract = LoanBodies.Contract(reader, Principal, DisbursedOn, FirstPaymentDate, TotalPayments, Rounding, FirstPeriod, Phases, Insurances);
            var version = RequireVersion(reader, Version);
            return contract is null || version is null ? null : new ReplaceLoanContractCommand(id, contract, version.Value);
        }
    }

    /// <summary>A phase; the rate and the amounts are invariant decimal strings (<c>"0.035"</c>, precision 1).</summary>
    public sealed record LoanPhaseBody(
        int? Seq, string? Mode, string? AnnualRate, string? RateType, int? Payments, string? PaymentOverride, string? OpeningBalanceOverride, string? Note);

    /// <summary><c>PaidApart</c>: the insurance is debited on its own (a delegated insurance), not with the loan's payment.</summary>
    public sealed record LoanInsuranceBody(string? Mode, string? MonthlyAmount, string? AnnualRate, string? StartsOn, string? EndsOn, string? Note, bool? PaidApart = null);

    /// <summary>A fee (precision 13): the <c>PUT</c> reads <c>version</c>, the <c>POST</c> ignores it.</summary>
    public sealed record LoanFeeBody(string? Kind, string? Amount, string? OnDate, string? Note, uint? Version)
    {
        internal FeeDraft? Read(FieldReader reader)
        {
            var kind = LoanBodies.Wire<FeeKind>(reader, Kind, "kind");
            var amount = LoanBodies.Number(reader, Amount, "amount");
            var onDate = reader.Date(OnDate, "onDate");
            return kind is null || amount is null || onDate is null ? null : new FeeDraft(kind.Value, amount.Value, onDate.Value, Note);
        }
    }

    /// <summary>An early repayment and its optional <c>penalty</c> (precision 13: the <c>PUT</c> reads <c>version</c>).</summary>
    public sealed record LoanRepaymentBody(string? OnDate, string? Amount, string? Effect, string? Penalty, string? Note, uint? Version)
    {
        internal RepaymentDraft? Read(FieldReader reader)
        {
            var onDate = reader.Date(OnDate, "onDate");
            var amount = LoanBodies.Number(reader, Amount, "amount");
            var effect = LoanBodies.Wire<RepaymentEffect>(reader, Effect, "effect");
            var penalty = LoanBodies.Number(reader, Penalty, "penalty", required: false);
            return onDate is null || amount is null || effect is null || (Penalty is not null && penalty is null)
                ? null
                : new RepaymentDraft(onDate.Value, amount.Value, effect.Value, penalty, Note);
        }
    }

    /// <summary>Spec §4: <c>{ on, amount, effect?, penalty? }</c>; no effect compares both.</summary>
    public sealed record LoanSimulationBody(string? On, string? Amount, string? Effect, string? Penalty)
    {
        internal SimulateLoanRepaymentQuery? ToQuery(ItemId id, FieldReader reader)
        {
            var on = reader.Date(On, "on");
            var amount = LoanBodies.Number(reader, Amount, "amount");
            var effect = Effect is null ? null : LoanBodies.Wire<RepaymentEffect>(reader, Effect, "effect");
            var penalty = LoanBodies.Number(reader, Penalty, "penalty", required: false);
            return reader.Ok ? new SimulateLoanRepaymentQuery(id, on!.Value, amount!.Value, effect, penalty ?? 0m) : null;
        }
    }

    public sealed record LoanPenaltyBody(Guid? LoanId, string? Amount);

    /// <summary>
    /// Issue #403: <c>{ on, annualRate, payments?, bankFees?, guaranteeFees?, penalty? }</c>; no <c>payments</c> keeps the payments
    /// left. Rates and amounts are decimal strings.
    /// </summary>
    public sealed record LoanRenegotiationBody(string? On, string? AnnualRate, int? Payments, string? BankFees, string? GuaranteeFees, string? Penalty)
    {
        internal SimulateLoanRenegotiationQuery? ToQuery(ItemId id, FieldReader reader)
        {
            var on = reader.Date(On, "on");
            var rate = LoanBodies.Number(reader, AnnualRate, "annualRate");
            var bank = LoanBodies.Number(reader, BankFees, "bankFees", required: false);
            var guarantee = LoanBodies.Number(reader, GuaranteeFees, "guaranteeFees", required: false);
            var penalty = LoanBodies.Number(reader, Penalty, "penalty", required: false);
            return reader.Ok ? new SimulateLoanRenegotiationQuery(id, on!.Value, rate!.Value, Payments, bank ?? 0m, guarantee ?? 0m, penalty ?? 0m) : null;
        }
    }

    /// <summary>Issue #404: a quote for the contract's insurance <c>insurance</c> (its index): a monthly premium, or a rate and its base.</summary>
    public sealed record InsuranceQuoteBody(int? Insurance, string? Mode, string? MonthlyAmount, string? AnnualRate);

    /// <summary>Issue #404: <c>{ on, quotes: [ { insurance, mode, monthlyAmount?, annualRate? } ] }</c>, one quote at least.</summary>
    public sealed record LoanInsuranceComparisonBody(string? On, IReadOnlyList<InsuranceQuoteBody>? Quotes)
    {
        internal CompareLoanInsuranceQuery? ToQuery(ItemId id, FieldReader reader)
        {
            var on = reader.Date(On, "on");
            if (Quotes is null || Quotes.Count == 0)
                reader.Add("quotes", "request.required", "At least one quote is required.");
            var quotes = new List<InsuranceQuote>();
            for (var j = 0; j < (Quotes?.Count ?? 0); j++)
            {
                var q = Quotes![j];
                if (q?.Insurance is null)
                    reader.Add($"quotes[{j}].insurance", "request.required", "A quote names the insurance it replaces.");
                var mode = LoanBodies.Wire<InsuranceMode>(reader, q?.Mode, $"quotes[{j}].mode");
                var monthly = LoanBodies.Number(reader, q?.MonthlyAmount, $"quotes[{j}].monthlyAmount", required: false);
                var rate = LoanBodies.Number(reader, q?.AnnualRate, $"quotes[{j}].annualRate", required: false);
                if (q?.Insurance is { } index && mode is { } m)
                    quotes.Add(new InsuranceQuote(index, m, monthly, rate));
            }
            return reader.Ok ? new CompareLoanInsuranceQuery(id, on!.Value, quotes) : null;
        }
    }

    /// <summary>
    /// Loans dashboard spec §5.2: <c>penalties</c> optional; the amount, <c>loanId</c> and penalty rules are the query's validator's (#515).
    /// </summary>
    public sealed record LoansSimulationBody(
        string? Scope, string? On, string? Amount, string? Split, Guid? LoanId, string? Effect, IReadOnlyList<LoanPenaltyBody>? Penalties)
    {
        internal SimulateLoansQuery? ToQuery(FieldReader reader)
        {
            var scope = reader.Scope(Scope);
            var on = reader.Date(On, "on");
            var amount = LoanBodies.Number(reader, Amount, "amount");
            var split = LoanBodies.Wire<SplitRule>(reader, Split, "split");
            var effect = LoanBodies.Wire<RepaymentEffect>(reader, Effect, "effect");
            var penalties = new List<LoanPenalty>();
            for (var i = 0; i < (Penalties?.Count ?? 0); i++)
            {
                var p = Penalties![i];
                if (p?.LoanId is not { } loan)
                    reader.Add($"penalties[{i}].loanId", "request.required", "A penalty names its loan.");
                var value = LoanBodies.Number(reader, p?.Amount, $"penalties[{i}].amount");
                if (p?.LoanId is { } id && value is { } v)
                    penalties.Add(new LoanPenalty(new ItemId(id), v));
            }
            return reader.Ok
                ? new SimulateLoansQuery(scope, on!.Value, amount!.Value, split!.Value, LoanId is { } chosen ? new ItemId(chosen) : null,
                    effect!.Value, penalties)
                : null;
        }
    }

    /// <summary>Spec 3F2 §3: the pasted table.</summary>
    public sealed record BankSchedulePreviewBody(string? Text);

    /// <summary>Spec 3F2 §3: the pasted table and the loan's <c>version</c> read with it.</summary>
    public sealed record BankScheduleBody(string? Text, uint? Version);

    /// <summary>Spec 3C1 §4: the visibility is required, with no default on the wire; the property's fields sit at the top level.</summary>
    public sealed record CreatePropertyBody(
        string? Name, string? Currency, string? Visibility, IReadOnlyList<OwnerBody>? Owners, string? Type, string? PurchaseDate,
        string? PurchasePrice, string? NotaryFees, string? AgencyFees, string? OtherAcquisitionCosts, string? SurfaceM2,
        string? LocationLabel, string? ValuationCadence, int? StaleAfterDays, string? RentalStartsOn, string? Note, string? EnergyClass = null, string? PostalAddress = null,
        string? ShareLevel = null)
    {
        internal CreatePropertyCommand? ToCommand(FieldReader reader)
        {
            var visibility = reader.Visibility(Visibility, "visibility");
            var level = reader.ShareLevel(ShareLevel, "shareLevel");
            if (!Nid.Core.Contracts.Currency.TryCreate(Currency, out var currency))
                reader.Add("currency", PersonCodes.UnknownCurrency, "A currency is a three-letter ISO 4217 code, in capitals.");
            var owners = LoanBodies.Borrowers(reader, Owners, "owners");
            var type = PropertyBodies.Wire<PropertyType>(reader, Type, "type", required: true);
            var purchaseDate = reader.Date(PurchaseDate, "purchaseDate");
            var price = LoanBodies.Number(reader, PurchasePrice, "purchasePrice");
            var notary = LoanBodies.Number(reader, NotaryFees, "notaryFees", required: false);
            var agency = LoanBodies.Number(reader, AgencyFees, "agencyFees", required: false);
            var other = LoanBodies.Number(reader, OtherAcquisitionCosts, "otherAcquisitionCosts", required: false);
            var surface = LoanBodies.Number(reader, SurfaceM2, "surfaceM2", required: false);
            var cadence = PropertyBodies.Wire<PropertyCadence>(reader, ValuationCadence, "valuationCadence", required: false);
            var rentalStartsOn = reader.Date(RentalStartsOn, "rentalStartsOn", required: false);
            return reader.Ok
                ? new CreatePropertyCommand(Name ?? "", currency, visibility!.Value, owners!, new PropertyDetails(
                    type!.Value, purchaseDate!.Value, price!.Value, notary ?? 0m, agency ?? 0m, other ?? 0m, surface, LocationLabel,
                    cadence ?? PropertyCadence.Yearly, StaleAfterDays, rentalStartsOn, Note, EnergyClass, PostalAddress?.Trim()), level!.Value)
                : null;
        }
    }

    /// <summary>
    /// Spec 3C1 §4: the <c>version</c> read and only what changes; <c>clear…</c> empties an optional field. Owners, visibility and
    /// currency are set at creation: the body has no such members.
    /// </summary>
    public sealed record EditPropertyBody(
        uint? Version, string? Name, string? Type, string? PurchaseDate, string? PurchasePrice, string? NotaryFees, string? AgencyFees,
        string? OtherAcquisitionCosts, string? SurfaceM2, bool ClearSurfaceM2, string? LocationLabel, bool ClearLocationLabel,
        string? ValuationCadence, int? StaleAfterDays, bool ClearStaleAfterDays, string? RentalStartsOn, bool ClearRentalStartsOn,
        string? Note, bool ClearNote, string? EnergyClass = null, bool ClearEnergyClass = false, string? PostalAddress = null,
        bool ClearPostalAddress = false, string? Visibility = null, string? ShareLevel = null, IReadOnlyList<OwnerBody>? Owners = null)
    {
        internal EditPropertyCommand? ToCommand(ItemId id, FieldReader reader)
        {
            var version = RequireVersion(reader, Version);
            // #70: the sharing and the owners, each omitted kept.
            var visibility = Visibility is null ? null : reader.Visibility(Visibility, "visibility");
            var level = ShareLevel is null ? null : reader.ShareLevel(ShareLevel, "shareLevel");
            var change = new PropertyChange(
                PropertyBodies.Wire<PropertyType>(reader, Type, "type", required: false),
                reader.Date(PurchaseDate, "purchaseDate", required: false),
                LoanBodies.Number(reader, PurchasePrice, "purchasePrice", required: false),
                LoanBodies.Number(reader, NotaryFees, "notaryFees", required: false),
                LoanBodies.Number(reader, AgencyFees, "agencyFees", required: false),
                LoanBodies.Number(reader, OtherAcquisitionCosts, "otherAcquisitionCosts", required: false),
                LoanBodies.Number(reader, SurfaceM2, "surfaceM2", required: false), ClearSurfaceM2,
                LocationLabel, ClearLocationLabel,
                PropertyBodies.Wire<PropertyCadence>(reader, ValuationCadence, "valuationCadence", required: false),
                StaleAfterDays, ClearStaleAfterDays,
                reader.Date(RentalStartsOn, "rentalStartsOn", required: false), ClearRentalStartsOn,
                Note, ClearNote, EnergyClass, ClearEnergyClass, PostalAddress?.Trim(), ClearPostalAddress);
            return reader.Ok
                ? new EditPropertyCommand(id, Name, change, version!.Value, visibility, level,
                    Owners?.Select(o => new OwnerShare(new PersonId(o.PersonId), o.ShareBp)).ToList())
                : null;
        }
    }

    /// <summary>Spec 3C1 §4: an estimate, under the envelopes' member names; the amount an invariant decimal string (precision 1).</summary>
    /// <summary><c>On</c>: the first day it no longer counts. <c>Loans</c>: the loans financing it, archived with it.</summary>
    public sealed record ArchivePropertyBody(string? On, IReadOnlyList<Guid>? Loans = null);

    public sealed record ArchiveLoanBody(string? On);

    public sealed record PropertyValuationBody(string? AsOf, string? Amount, string? Note);

    /// <summary><c>Dwelling</c>: <c>flat</c> or <c>house</c>.</summary>
    public sealed record PropertyDvfBody(string? Dwelling);

    /// <summary>Property return spec §3: every field optional; amounts and rates as decimal strings, rates as fractions.</summary>
    public sealed record PropertyReturnAssumptionsBody(
        int? YearsAfterPinel, string? ResalePrice, string? ValueGrowth, string? RentGrowth, string? ChargesGrowth, int? VacancyMonths,
        string? RentAfterPinel, string? MarginalRate, string? ResaleFees);

    /// <summary>
    /// Spec 3C1 §4: <c>{ occurredOn, kind, amount, category, note?, externalRef? }</c>; kind and category are the module's convention,
    /// checked by the handler. <c>externalRef</c> (5C D20: <c>bank:{lineId}</c>) is unique among the property's flows.
    /// </summary>
    public sealed record PropertyFlowBody(string? OccurredOn, string? Kind, string? Amount, string? Category, string? Note, string? ExternalRef = null)
    {
        internal PropertyFlowDraft? Read(FieldReader reader)
        {
            var occurredOn = reader.Date(OccurredOn, "occurredOn");
            var amount = LoanBodies.Number(reader, Amount, "amount");
            return occurredOn is null || amount is null ? null : new PropertyFlowDraft(occurredOn.Value, Kind, amount.Value, Category, Note, ExternalRef);
        }
    }

    /// <summary>
    /// Spec 3C2 §3: a planned cost, <c>every</c> the house <c>{ count, unit }</c>; the <c>PUT</c> reads <c>version</c>, the <c>POST</c>
    /// ignores it (as a loan's fee). The category and the period's bounds are the handler's (precisions 3–4).
    /// </summary>
    public sealed record PropertyRecurringCostBody(
        string? Category, string? Amount, DurationBody? Every, string? StartsOn, string? EndsOn, string? Note, uint? Version)
    {
        internal RecurringCostDraft? Read(FieldReader reader)
        {
            var amount = LoanBodies.Number(reader, Amount, "amount");
            if (Every is null)
                reader.Add("every", "request.required", "A period is required.");
            var unit = Every is null ? null : PropertyBodies.Wire<DurationUnit>(reader, Every.Unit, "every.unit", required: true);
            var startsOn = reader.Date(StartsOn, "startsOn");
            var endsOn = reader.Date(EndsOn, "endsOn", required: false);
            return reader.Ok ? new RecurringCostDraft(Category, amount!.Value, Every!.Count, unit!.Value, startsOn!.Value, endsOn, Note) : null;
        }
    }

    /// <summary>
    /// Spec 3C2 §3: a tenancy; a missing label reaches the rules as empty and is refused there, at <c>label</c>. The <c>PUT</c> reads
    /// <c>version</c>, the <c>POST</c> ignores it.
    /// </summary>
    public sealed record PropertyTenancyBody(
        string? Label, string? StartsOn, string? EndsOn, string? RentMonthly, string? ChargesMonthly, string? Deposit, string? Note, uint? Version, bool? Indexed = null, int? IrlReferenceQuarter = null,
        string? TenantNames = null, string? LandlordName = null, string? LandlordAddress = null, string? RentsTrackedFrom = null)
    {
        /// <summary>Rental receipts: <c>rentsTrackedFrom</c> is <c>yyyy-mm</c>; <c>""</c> clears it on a <c>PUT</c>, absent keeps it.</summary>
        internal bool ClearsRentsTrackedFrom => RentsTrackedFrom is { Length: 0 };

        internal Tenancy? Read(FieldReader reader)
        {
            LocalDate? tracked = null;
            if (RentsTrackedFrom is { Length: > 0 })
            {
                var parsed = LocalDatePattern.CreateWithInvariantCulture("yyyy-MM").Parse(RentsTrackedFrom);
                if (parsed.Success)
                    tracked = parsed.Value;
                else
                    reader.Add("rentsTrackedFrom", PropertyCodes.InvalidPropertyField, "The month is yyyy-mm.");
            }
            var startsOn = reader.Date(StartsOn, "startsOn");
            var endsOn = reader.Date(EndsOn, "endsOn", required: false);
            var rent = LoanBodies.Number(reader, RentMonthly, "rentMonthly");
            var charges = LoanBodies.Number(reader, ChargesMonthly, "chargesMonthly", required: false);
            var deposit = LoanBodies.Number(reader, Deposit, "deposit", required: false);
            return reader.Ok ? new Tenancy(Label ?? "", startsOn!.Value, endsOn, rent!.Value, charges ?? 0m, deposit, Note, Indexed ?? false, IrlReferenceQuarter,
                TenantNames?.Trim(), LandlordName?.Trim(), LandlordAddress?.Trim(), tracked) : null;
        }
    }

    /// <summary>
    /// Spec 3E2 §3: <c>{ on, estimates: [{ property, amount }], flows: [{ property, kind, category, occurredOn, amount }] }</c>, amounts
    /// invariant decimal strings in the property's currency; kind and category are the handler's.
    /// </summary>
    public sealed record PropertyRoutineBody(string? On, IReadOnlyList<PropertyRoutineEstimateBody>? Estimates, IReadOnlyList<PropertyRoutineFlowBody>? Flows)
    {
        internal RecordPropertyRoutineCommand? ToCommand(FieldReader reader)
        {
            var on = reader.Date(On, "on");
            var estimates = (Estimates ?? []).Select((e, i) =>
            {
                var path = $"estimates[{i}]";
                if (e is null) // nullable annotations stop at collection elements
                {
                    reader.Add(path, "request.required", "An estimate is required.");
                    return null;
                }
                var property = PropertyOf(reader, e.Property, path);
                var amount = LoanBodies.Number(reader, e.Amount, path + ".amount");
                return property is null || amount is null ? null : new PropertyRoutineEstimate(property.Value, amount.Value);
            }).ToList();
            var flows = (Flows ?? []).Select((f, i) =>
            {
                var path = $"flows[{i}]";
                if (f is null)
                {
                    reader.Add(path, "request.required", "A flow is required.");
                    return null;
                }
                var property = PropertyOf(reader, f.Property, path);
                var occurredOn = reader.Date(f.OccurredOn, path + ".occurredOn");
                var amount = LoanBodies.Number(reader, f.Amount, path + ".amount");
                return property is null || occurredOn is null || amount is null
                    ? null
                    : new PropertyRoutineFlow(property.Value, f.Kind, f.Category, occurredOn.Value, amount.Value);
            }).ToList();
            return reader.Ok ? new RecordPropertyRoutineCommand(on!.Value, estimates.Select(e => e!).ToList(), flows.Select(f => f!).ToList()) : null;
        }
    }

    public sealed record RentRevisionBody(string? EffectiveOn, string? NewRent = null);

    public sealed record PropertyRoutineEstimateBody(Guid? Property, string? Amount);

    public sealed record PropertyRoutineFlowBody(Guid? Property, string? Kind, string? Category, string? OccurredOn, string? Amount);

    /// <summary>Spec 3E2 §3: the facts a routine's recap named, each on its property.</summary>
    public sealed record PropertyRoutineUndoBody(IReadOnlyList<PropertyRoutineFactBody>? Facts)
    {
        internal UndoPropertyRoutineCommand? ToCommand(FieldReader reader)
        {
            var facts = (Facts ?? []).Select((f, i) =>
            {
                var property = PropertyOf(reader, f?.Property, $"facts[{i}]");
                return property is null ? null : new PropertyRoutineFact(property.Value, f!.ValuationId, f.FlowId);
            }).ToList();
            return reader.Ok ? new UndoPropertyRoutineCommand(facts.Select(f => f!).ToList()) : null;
        }
    }

    public sealed record PropertyRoutineFactBody(Guid? Property, Guid? ValuationId, Guid? FlowId);

    private static ItemId? PropertyOf(FieldReader reader, Guid? property, string path)
    {
        if (property is null)
            reader.Add(path + ".property", "request.required", "A property is required.");
        return property is { } id ? new ItemId(id) : null;
    }

    internal static class PropertyBodies
    {
        /// <summary>A property enum in snake_case (<see cref="LoanWire"/>); a value sent outside the list is the module's refusal at its field.</summary>
        public static T? Wire<T>(FieldReader reader, string? value, string path, bool required) where T : struct, Enum
        {
            if (value is null)
            {
                if (required)
                    reader.Add(path, "request.required", "This field is required.");
                return null;
            }
            if (LoanWire.TryParse<T>(value, out var parsed))
                return parsed;
            reader.Add(path, PropertyCodes.InvalidPropertyField, $"'{value}' is not one of {string.Join(", ", Enum.GetValues<T>().Select(v => LoanWire.Of(v)))}.");
            return null;
        }
    }

    /// <summary>The readers the loan bodies share; each refusal is added to the reader at its body path.</summary>
    internal static class LoanBodies
    {
        public static decimal? Number(FieldReader reader, string? value, string path, bool required = true)
        {
            if (value is null)
            {
                if (required)
                    reader.Add(path, "request.required", "This amount is required.");
                return null;
            }
            return reader.Decimal(value, path);
        }

        /// <summary>A loans.md enum in snake_case (<see cref="LoanWire"/>); anything else is the module's refusal at its field.</summary>
        public static T? Wire<T>(FieldReader reader, string? value, string path) where T : struct, Enum
        {
            // Spec 3B1 §4.3: a missing enum is missing, as a missing amount or date is; only a value sent can be unknown.
            if (value is null)
            {
                reader.Add(path, "request.required", "This field is required.");
                return null;
            }
            if (LoanWire.TryParse<T>(value, out var parsed))
                return parsed;
            reader.Add(path, LoanCodes.InvalidLoan, $"'{value}' is not one of {string.Join(", ", Enum.GetValues<T>().Select(v => LoanWire.Of(v)))}.");
            return null;
        }

        /// <summary>A loan's borrowers, or a property's owners at <paramref name="path"/> (set at creation, never sent again); at least one.</summary>
        public static IReadOnlyList<OwnerShare>? Borrowers(FieldReader reader, IReadOnlyList<OwnerBody>? body, string path = "borrowers")
        {
            if (body is null || body.Count == 0)
            {
                reader.Add(path, "request.required", "At least one owner is required.");
                return null;
            }
            for (var i = 0; i < body.Count; i++)
                if (body[i] is null) // nullable annotations stop at collection elements
                    reader.Add($"{path}[{i}]", "request.required", "An owner is required.");
            return body.Where(o => o is not null).Select(o => new OwnerShare(new PersonId(o.PersonId), o.ShareBp)).ToList();
        }

        public static LoanContract? Contract(
            FieldReader reader, string? principal, string? disbursedOn, string? firstPaymentDate, int? totalPayments, string? rounding,
            string? firstPeriod, IReadOnlyList<LoanPhaseBody>? phases, IReadOnlyList<LoanInsuranceBody>? insurances)
        {
            var amount = Number(reader, principal, "principal");
            var disbursed = reader.Date(disbursedOn, "disbursedOn");
            var first = reader.Date(firstPaymentDate, "firstPaymentDate");
            if (totalPayments is null)
                reader.Add("totalPayments", "request.required", "The number of payments is required.");
            var roundingMode = Wire<InterestRounding>(reader, rounding, "rounding");
            var firstPeriodMode = Wire<FirstPeriod>(reader, firstPeriod, "firstPeriod");
            var phaseEntries = (phases ?? []).Select((p, i) => Phase(reader, p, $"phases[{i}]")).ToList();
            var insuranceEntries = (insurances ?? []).Select((x, i) => Insurance(reader, x, $"insurances[{i}]")).ToList();
            return reader.Ok
                ? new LoanContract(amount!.Value, disbursed!.Value, first!.Value, totalPayments!.Value, roundingMode!.Value, firstPeriodMode!.Value,
                    phaseEntries.Select(p => p!).ToList(), insuranceEntries.Select(x => x!).ToList())
                : null;
        }

        private static LoanPhaseEntry? Phase(FieldReader reader, LoanPhaseBody? body, string path)
        {
            if (body is null)
            {
                reader.Add(path, "request.required", "A phase is required.");
                return null;
            }
            if (body.Seq is null)
                reader.Add(path + ".seq", "request.required", "A phase's seq is required.");
            var mode = Wire<PhaseMode>(reader, body.Mode, path + ".mode");
            var rate = Number(reader, body.AnnualRate, path + ".annualRate");
            var rateType = Wire<RateType>(reader, body.RateType, path + ".rateType");
            var payment = Number(reader, body.PaymentOverride, path + ".paymentOverride", required: false);
            var opening = Number(reader, body.OpeningBalanceOverride, path + ".openingBalanceOverride", required: false);
            return body.Seq is null || mode is null || rate is null || rateType is null
                ? null
                : new LoanPhaseEntry(new LoanPhase(body.Seq.Value, mode.Value, rate.Value, rateType.Value, body.Payments, payment, opening), body.Note);
        }

        private static LoanInsuranceEntry? Insurance(FieldReader reader, LoanInsuranceBody? body, string path)
        {
            if (body is null)
            {
                reader.Add(path, "request.required", "An insurance is required.");
                return null;
            }
            var mode = Wire<InsuranceMode>(reader, body.Mode, path + ".mode");
            var monthly = Number(reader, body.MonthlyAmount, path + ".monthlyAmount", required: false);
            var rate = Number(reader, body.AnnualRate, path + ".annualRate", required: false);
            var startsOn = reader.Date(body.StartsOn, path + ".startsOn");
            var endsOn = reader.Date(body.EndsOn, path + ".endsOn", required: false);
            return mode is null || startsOn is null
                ? null
                : new LoanInsuranceEntry(new LoanInsurance(mode.Value, monthly, rate, startsOn.Value, endsOn), body.Note, body.PaidApart == true);
        }
    }
}
