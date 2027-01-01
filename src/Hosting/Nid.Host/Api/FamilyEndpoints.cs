using Nid.Core.Contracts;
using Nid.RealEstate.Application;
using Nid.RealEstate.Contracts;
using UnambitiousFx.Synapse.Abstractions;
using static Nid.Host.Api.RealEstateEndpoints;
using static Nid.Host.Api.SubscriptionEndpoints;

namespace Nid.Host.Api;

/// <summary>Succession spec: the family situation of an SCI's partner and the estimate that follows from it. Amounts are euros, as decimal strings.</summary>
public static class FamilyEndpoints
{
    public static IEndpointRouteBuilder MapFamilyEndpoints(this IEndpointRouteBuilder routes)
    {
        var api = routes.MapGroup("/api/v1/realestate/companies/{id:guid}/partners/{partnerId:guid}").RequireAuthorization()
            .AddEndpointFilter<MalformedInputFilter>().AddEndpointFilter<ActorFilter>();

        api.MapGet("/family", async (Guid id, Guid partnerId, IInvoker invoker, CancellationToken ct)
            => (await invoker.InvokeAsync(new GetCompanyFamilyQuery(new ItemId(id), partnerId), ct)).ToHttp(view => view))
            .Returns<FamilyView>();

        api.MapPut("/family", async (Guid id, Guid partnerId, SaveFamilyBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var version = RequireVersion(reader, body.Version);
                var situation = body.Read(reader);
                return situation is null || version is null
                    ? reader.Problem()
                    : (await invoker.InvokeAsync(new SaveCompanyFamilyCommand(new ItemId(id), partnerId, situation, version.Value), ct)).ToHttp(x => new IdResponse(x.Value));
            })
            .Returns<IdResponse>();

        api.MapDelete("/family", async (Guid id, Guid partnerId, uint? version, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                if (RequireVersion(reader, version) is not { } read)
                    return reader.Problem();
                var result = await invoker.InvokeAsync(new DeleteCompanyFamilyCommand(new ItemId(id), partnerId, read), ct);
                return result.TryGetValue(out _) ? Results.NoContent() : result.ToHttp(x => x);
            })
            .ReturnsNoContent();

        api.MapGet("/succession", async (Guid id, Guid partnerId, IInvoker invoker, CancellationToken ct)
            => (await invoker.InvokeAsync(new GetCompanySuccessionQuery(new ItemId(id), partnerId), ct)).ToHttp(view => view))
            .Returns<SuccessionView>();

        return routes;
    }

    public sealed record FamilyGiftBody(string? On, string? Amount, bool? Exempt = null);

    /// <summary>One of <c>PersonId</c> (the household), <c>PartnerId</c> (an outside partner of the SCI) and <c>Name</c>.</summary>
    public sealed record FamilyRelativeBody(
        string? Link, Guid? PersonId = null, Guid? PartnerId = null, string? Name = null, string? BirthDate = null, bool? OfCouple = null,
        IReadOnlyList<FamilyGiftBody>? Gifts = null, string? WillPercent = null);

    /// <summary><c>Version</c>: the SCI's as read. An omitted yes or no is a no.</summary>
    public sealed record SaveFamilyBody(
        uint? Version, string? Union, string? Regime = null, bool? SharesOfCouple = null, bool? PartnerSharesOfCouple = null, bool? GiftBetweenSpouses = null,
        IReadOnlyList<FamilyRelativeBody>? Relatives = null, string? OtherAssets = null)
    {
        internal FamilySituation? Read(FieldReader reader)
        {
            var union = LoanBodies.Wire<FamilyUnion>(reader, Union, "union");
            var regime = Regime is null ? null : LoanBodies.Wire<MarriageRegime>(reader, Regime, "regime");
            var relatives = (Relatives ?? []).Select((r, i) => Relative(reader, r, $"relatives[{i}]")).ToList();
            var other = LoanBodies.Number(reader, OtherAssets, "otherAssets", required: false);
            return reader.Ok
                ? new FamilySituation(union!.Value, regime, SharesOfCouple ?? false, PartnerSharesOfCouple ?? false, GiftBetweenSpouses ?? false, relatives!, other)
                : null;
        }

        private static FamilyRelative? Relative(FieldReader reader, FamilyRelativeBody? body, string at)
        {
            if (body is null) // nullable annotations stop at collection elements
            {
                reader.Add(at, "request.required", "A relative is required.");
                return null;
            }
            var link = LoanBodies.Wire<FamilyLink>(reader, body.Link, $"{at}.link");
            var birth = reader.OptionalDate(body.BirthDate, $"{at}.birthDate");
            var percent = LoanBodies.Number(reader, body.WillPercent, $"{at}.willPercent", required: false);
            var gifts = (body.Gifts ?? []).Select((g, i) => new FamilyGift(reader.Date(g?.On, $"{at}.gifts[{i}].on") ?? default,
                LoanBodies.Number(reader, g?.Amount, $"{at}.gifts[{i}].amount") ?? 0m, g?.Exempt ?? false)).ToList();
            return new FamilyRelative(Guid.Empty, link ?? default, body.PersonId is { } person ? new PersonId(person) : null, body.PartnerId, body.Name?.Trim(),
                birth, body.OfCouple ?? false, gifts, percent);
        }
    }
}
