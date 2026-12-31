using Nid.Core.Contracts;
using Nid.RealEstate.Application;
using Nid.RealEstate.Contracts;
using Nid.RealEstate.Domain;
using UnambitiousFx.Synapse.Abstractions;
using static Nid.Host.Api.RealEstateEndpoints;
using static Nid.Host.Api.SubscriptionEndpoints;

namespace Nid.Host.Api;

/// <summary>SCI spec: <c>/api/v1/realestate/companies</c>. Amounts are euros, as decimal strings.</summary>
public static class CompanyEndpoints
{
    public static IEndpointRouteBuilder MapCompanyEndpoints(this IEndpointRouteBuilder routes)
    {
        var api = routes.MapGroup("/api/v1/realestate/companies").RequireAuthorization()
            .AddEndpointFilter<MalformedInputFilter>().AddEndpointFilter<ActorFilter>();

        api.MapGet("", async (string? scope, IInvoker invoker, CancellationToken ct)
            => await FieldReader.Run(invoker, r => new ListCompaniesQuery(r.Scope(scope)), list => list, ct))
            .Returns<CompanyList>();

        api.MapGet("/{id:guid}", async (Guid id, IInvoker invoker, CancellationToken ct)
            => (await invoker.InvokeAsync(new GetCompanyQuery(new ItemId(id)), ct)).ToHttp(detail => detail))
            .Returns<CompanyDetail>();

        api.MapPost("", async (CreateCompanyBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var command = body.ToCommand(reader);
                if (command is null)
                    return reader.Problem();
                // Before the pipeline reads the owners out of the partners: it would answer « not allowed » to an SCI without any.
                return CompanyRules.Partners(command.Partners) is { } refused
                    ? ResultHttp.Problem(refused)
                    : (await invoker.InvokeAsync(command, ct)).ToHttp(id => new IdResponse(id.Value), StatusCodes.Status201Created);
            })
            .Returns<IdResponse>(StatusCodes.Status201Created);

        api.MapPatch("/{id:guid}", async (Guid id, EditCompanyBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var command = body.ToCommand(new ItemId(id), reader);
                return command is null ? reader.Problem() : (await invoker.InvokeAsync(command, ct)).ToHttp(x => new IdResponse(x.Value));
            })
            .Returns<IdResponse>();

        api.MapPost("/{id:guid}/statements", (Guid id, CompanyStatementBody body, IInvoker invoker, CancellationToken ct)
                => SaveStatementAsync(new ItemId(id), Guid.Empty, true, body, invoker, ct))
            .Returns<IdResponse>();

        api.MapPut("/{id:guid}/statements/{statementId:guid}", (Guid id, Guid statementId, CompanyStatementBody body, IInvoker invoker, CancellationToken ct)
                => SaveStatementAsync(new ItemId(id), statementId, false, body, invoker, ct))
            .Returns<IdResponse>();

        api.MapDelete("/{id:guid}/statements/{statementId:guid}", async (Guid id, Guid statementId, uint? version, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                if (RequireVersion(reader, version) is not { } read)
                    return reader.Problem();
                var result = await invoker.InvokeAsync(new DeleteCompanyStatementCommand(new ItemId(id), statementId, read), ct);
                return result.TryGetValue(out _) ? Results.NoContent() : result.ToHttp(x => x);
            })
            .ReturnsNoContent();

        api.MapPost("/{id:guid}/archive", async (Guid id, IInvoker invoker, CancellationToken ct)
            => (await invoker.InvokeAsync(new ArchiveCompanyCommand(new ItemId(id)), ct)).ToHttp(x => new IdResponse(x.Value)))
            .Returns<IdResponse>();

        api.MapPost("/{id:guid}/unarchive", async (Guid id, IInvoker invoker, CancellationToken ct)
            => (await invoker.InvokeAsync(new UnarchiveCompanyCommand(new ItemId(id)), ct)).ToHttp(x => new IdResponse(x.Value)))
            .Returns<IdResponse>();

        api.MapGet("/{id:guid}/deletion", async (Guid id, IInvoker invoker, CancellationToken ct)
            => (await invoker.InvokeAsync(new CompanyDeletionQuery(new ItemId(id)), ct)).ToHttp(preview => preview))
            .Returns<ItemDeletionPreview>();

        api.MapDelete("/{id:guid}", async (Guid id, uint? version, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                if (RequireVersion(reader, version) is not { } read)
                    return reader.Problem();
                var result = await invoker.InvokeAsync(new DeleteCompanyCommand(new ItemId(id), read), ct);
                return result.TryGetValue(out _) ? Results.NoContent() : result.ToHttp(x => x);
            })
            .ReturnsNoContent();

        return routes;
    }

    private static async Task<IResult> SaveStatementAsync(
        ItemId id, Guid statementId, bool isNew, CompanyStatementBody body, IInvoker invoker, CancellationToken ct)
    {
        var reader = new FieldReader();
        var statement = body.Read(reader, "", statementId);
        var version = RequireVersion(reader, body.Version);
        return statement is null || version is null
            ? reader.Problem()
            : (await invoker.InvokeAsync(new SaveCompanyStatementCommand(id, statement, isNew, version.Value), ct)).ToHttp(x => new IdResponse(x.Value));
    }

    /// <summary><c>Id</c>: the partner's own on an edit; for a new one, any id the sums owed name it by. <c>PersonId</c> or <c>Name</c>, never both.</summary>
    public sealed record CompanyPartnerBody(Guid? Id, Guid? PersonId, string? Name, int? Shares);

    public sealed record CompanyOwedBody(Guid? PartnerId, string? Amount);

    /// <summary><c>Version</c>: the SCI's as read, required except in a creation.</summary>
    public sealed record CompanyStatementBody(
        string? AsOf, string? HouseValue, string? LoanBalance, IReadOnlyList<CompanyOwedBody>? Owed, string? Note, uint? Version = null)
    {
        internal CompanyStatement? Read(FieldReader reader, string prefix, Guid id)
        {
            var asOf = reader.Date(AsOf, prefix + "asOf");
            var house = LoanBodies.Number(reader, HouseValue, prefix + "houseValue");
            var loan = LoanBodies.Number(reader, LoanBalance, prefix + "loanBalance");
            var owed = new Dictionary<Guid, decimal>();
            for (var i = 0; i < (Owed?.Count ?? 0); i++)
            {
                var line = Owed![i];
                var amount = LoanBodies.Number(reader, line?.Amount, $"{prefix}owed[{i}].amount");
                if (line?.PartnerId is not { } partner)
                    reader.Add($"{prefix}owed[{i}].partnerId", "request.required", "Say which partner is owed this sum.");
                else if (!owed.TryAdd(partner, amount ?? 0m))
                    reader.Add($"{prefix}owed[{i}].partnerId", CompanyCodes.InvalidField, "A partner is owed one sum.");
            }
            return reader.Ok ? new CompanyStatement(id, asOf!.Value, house!.Value, loan!.Value, owed, Note) : null;
        }
    }

    public sealed record CreateCompanyBody(
        string? Name, string? HouseLabel, string? Note, string? Visibility, string? ShareLevel, IReadOnlyList<CompanyPartnerBody>? Partners,
        CompanyStatementBody? Statement)
    {
        internal CreateCompanyCommand? ToCommand(FieldReader reader)
        {
            var visibility = reader.Visibility(Visibility, "visibility");
            var level = reader.ShareLevel(ShareLevel, "shareLevel");
            var partners = ReadPartners(reader, Partners ?? []);
            if (Statement is null)
                reader.Add("statement", "request.required", "An SCI starts with a statement.");
            var first = Statement?.Read(reader, "statement.", Guid.Empty);
            return reader.Ok
                ? new CreateCompanyCommand(Name ?? "", HouseLabel ?? "", Note, visibility!.Value, level!.Value, partners, first!)
                : null;
        }
    }

    /// <summary>The <c>version</c> read, and the name, the house's and the note as they are to be; an omitted sharing or list of partners is kept.</summary>
    public sealed record EditCompanyBody(
        uint? Version, string? Name, string? HouseLabel, string? Note, string? Visibility = null, string? ShareLevel = null,
        IReadOnlyList<CompanyPartnerBody>? Partners = null)
    {
        internal EditCompanyCommand? ToCommand(ItemId id, FieldReader reader)
        {
            var version = RequireVersion(reader, Version);
            var visibility = Visibility is null ? null : reader.Visibility(Visibility, "visibility");
            var level = ShareLevel is null ? null : reader.ShareLevel(ShareLevel, "shareLevel");
            var partners = Partners is null ? null : ReadPartners(reader, Partners);
            return reader.Ok ? new EditCompanyCommand(id, Name ?? "", HouseLabel ?? "", Note, visibility, level, partners, version!.Value) : null;
        }
    }

    private static List<CompanyPartner> ReadPartners(FieldReader reader, IReadOnlyList<CompanyPartnerBody> body)
    {
        var partners = new List<CompanyPartner>();
        for (var i = 0; i < body.Count; i++)
        {
            var p = body[i];
            if (p?.Shares is not { } shares) // nullable annotations stop at collection elements
                reader.Add($"partners[{i}].shares", "request.required", "The number of shares is required.");
            else
                partners.Add(new CompanyPartner(p.Id ?? Guid.CreateVersion7(), p.PersonId is { } person ? new PersonId(person) : null, p.Name?.Trim(), shares));
        }
        return partners;
    }
}
