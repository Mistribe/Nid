using Nid.Core.Contracts;
using Nid.Platform.Contracts;
using Nid.RealEstate.Contracts;
using Nid.RealEstate.Domain;
using UnambitiousFx.Functional;
using UnambitiousFx.Functional.Failures;
using UnambitiousFx.Synapse.Abstractions;

namespace Nid.RealEstate.Application;

/// <summary>Succession spec: the family situation of one partner; an unset one answers with <c>Set</c> false.</summary>
public sealed record GetCompanyFamilyQuery(ItemId ItemId, Guid Partner) : IQuery<FamilyView>, IItemScoped
{
    public AccessKind Access => AccessKind.Read;
}

/// <summary>Replaces the situation whole; its relatives' ids are given anew. As the partners themselves, it takes an owner.</summary>
public sealed record SaveCompanyFamilyCommand(ItemId ItemId, Guid Partner, FamilySituation Situation, uint Version) : ICommand<ItemId>, IItemScoped, ITransactional
{
    public AccessKind Access => AccessKind.Write;
}

public sealed record DeleteCompanyFamilyCommand(ItemId ItemId, Guid Partner, uint Version) : ICommand<ItemId>, IItemScoped, ITransactional
{
    public AccessKind Access => AccessKind.Write;
}

/// <summary>What would happen if the partner died today; a <c>Reason</c> rather than a wrong figure.</summary>
public sealed record GetCompanySuccessionQuery(ItemId ItemId, Guid Partner) : IQuery<SuccessionView>, IItemScoped
{
    public AccessKind Access => AccessKind.Read;
}

internal static class FamilyCheck
{
    public static Result<CompanyPartner> Partner(StoredCompany company, Guid partner)
        => company.Partners.FirstOrDefault(p => p.Id == partner) is { } found
            ? Result.Success(found)
            : Result.Failure<CompanyPartner>(new NotFoundFailure("company_partner", partner.ToString()));

    /// <summary>The partner of a locked SCI, for a writer who owns it.</summary>
    public static async Task<Result<(StoredCompany Company, CompanyPartner Partner)>> OwnedAsync(
        ICompanyStore companies, IItemRegistry items, IItemRules rules, IActorAccessor actor, ItemId id, Guid partner, uint version, CancellationToken ct)
    {
        var loaded = await CompanyCheck.LockAsync(companies, items, id, version, ct);
        if (loaded.TryGetFailure(out var failure))
            return Result.Failure<(StoredCompany, CompanyPartner)>(failure!);
        loaded.TryGetValue(out var found);
        return !rules.CanCreate(actor.Current!.PersonId!.Value, found.Item.Owners)
            ? Result.Failure<(StoredCompany, CompanyPartner)>(new UnauthorizedFailure("Only the SCI's household partners change a family situation.", null))
            : Partner(found.Company, partner).Map(p => (found.Company, p));
    }

    /// <summary>What a household partner owns besides this SCI, as the reader sees it; nothing for a partner outside the household.</summary>
    public static async Task<Result<IReadOnlyList<PersonHolding>>> AssetsAsync(
        IPersonHoldings holdings, IActorAccessor actor, IHouseholdCalendar calendar, ItemId company, CompanyPartner partner, CancellationToken ct)
        => partner.Person is not { } person ? Result.Success<IReadOnlyList<PersonHolding>>([])
            : (await holdings.ForAsync(actor.Current!.PersonId!.Value, person, await calendar.TodayAsync(ct), ct))
                .Map(all => (IReadOnlyList<PersonHolding>)all.Where(h => h.Item != company).ToList());
}

[RequestHandler<GetCompanyFamilyQuery, FamilyView>]
public sealed class GetCompanyFamilyHandler(
    ICompanyStore companies, IItemRegistry items, IAccessPolicy policy, IItemRules rules, IActorAccessor actor, IPersonHoldings holdings, IHouseholdCalendar calendar)
    : IRequestHandler<GetCompanyFamilyQuery, FamilyView>
{
    public async ValueTask<Result<FamilyView>> HandleAsync(GetCompanyFamilyQuery query, CancellationToken ct = default)
    {
        var loaded = await CompanyCheck.LoadAsync(companies, items, query.ItemId, ct);
        if (loaded.TryGetFailure(out var failure))
            return Result.Failure<FamilyView>(failure!);
        loaded.TryGetValue(out var found);
        var partner = FamilyCheck.Partner(found.Company, query.Partner);
        if (partner.TryGetFailure(out failure))
            return Result.Failure<FamilyView>(failure!);
        partner.TryGetValue(out var of);
        var assets = await FamilyCheck.AssetsAsync(holdings, actor, calendar, query.ItemId, of!, ct);
        if (assets.TryGetFailure(out failure))
            return Result.Failure<FamilyView>(failure!);
        assets.TryGetValue(out var known);

        var reader = actor.Current!.PersonId!.Value;
        var canEdit = (await policy.CheckAsync(reader, query.ItemId, AccessKind.Write, ct)).IsSuccess && rules.CanCreate(reader, found.Item.Owners);
        return Result.Success(FamilyViews.Family(found.Company, await companies.FindFamilyAsync(query.ItemId, query.Partner, ct), canEdit,
            of!.Person is null ? null : FamilyViews.Counted(known!)));
    }
}

[RequestHandler<SaveCompanyFamilyCommand, ItemId>]
public sealed class SaveCompanyFamilyHandler(
    ICompanyStore companies, IItemRegistry items, IItemRules rules, IPersonRegistry persons, IActorAccessor actor, IHouseholdCalendar calendar)
    : IRequestHandler<SaveCompanyFamilyCommand, ItemId>
{
    public async ValueTask<Result<ItemId>> HandleAsync(SaveCompanyFamilyCommand command, CancellationToken ct = default)
    {
        var owned = await FamilyCheck.OwnedAsync(companies, items, rules, actor, command.ItemId, command.Partner, command.Version, ct);
        if (owned.TryGetFailure(out var failure))
            return Result.Failure<ItemId>(failure!);
        owned.TryGetValue(out var found);

        var situation = command.Situation;
        if (FamilyRules.Check(situation, found.Company.Partners, found.Partner, await calendar.TodayAsync(ct)) is { } refused)
            return Result.Failure<ItemId>(refused);
        var known = (await persons.ListAsync(ct)).Select(p => p.Id).ToHashSet();
        for (var i = 0; i < situation.Relatives.Count; i++)
            if (situation.Relatives[i].Person is { } person && !known.Contains(person))
                return Result.Failure<ItemId>(CompanyCheck.Refuse(CompanyCodes.InvalidFamilyField, "This person is not in the household.", $"relatives[{i}].personId"));

        await companies.SaveFamilyAsync(command.ItemId, command.Partner,
            situation with { Relatives = situation.Relatives.Select(r => r with { Id = Guid.CreateVersion7() }).ToList() }, ct);
        return Result.Success(command.ItemId);
    }
}

[RequestHandler<DeleteCompanyFamilyCommand, ItemId>]
public sealed class DeleteCompanyFamilyHandler(ICompanyStore companies, IItemRegistry items, IItemRules rules, IActorAccessor actor)
    : IRequestHandler<DeleteCompanyFamilyCommand, ItemId>
{
    public async ValueTask<Result<ItemId>> HandleAsync(DeleteCompanyFamilyCommand command, CancellationToken ct = default)
    {
        var owned = await FamilyCheck.OwnedAsync(companies, items, rules, actor, command.ItemId, command.Partner, command.Version, ct);
        if (owned.TryGetFailure(out var failure))
            return Result.Failure<ItemId>(failure!);
        if (await companies.FindFamilyAsync(command.ItemId, command.Partner, ct) is null)
            return Result.Failure<ItemId>(new NotFoundFailure("family_situation", command.Partner.ToString()));
        await companies.DeleteFamilyAsync(command.ItemId, command.Partner, ct);
        return Result.Success(command.ItemId);
    }
}

[RequestHandler<GetCompanySuccessionQuery, SuccessionView>]
public sealed class GetCompanySuccessionHandler(
    ICompanyStore companies, IItemRegistry items, IPersonRegistry persons, IPersonHoldings holdings, IActorAccessor actor, IHouseholdCalendar calendar)
    : IRequestHandler<GetCompanySuccessionQuery, SuccessionView>
{
    public async ValueTask<Result<SuccessionView>> HandleAsync(GetCompanySuccessionQuery query, CancellationToken ct = default)
    {
        var loaded = await CompanyCheck.LoadAsync(companies, items, query.ItemId, ct);
        if (loaded.TryGetFailure(out var failure))
            return Result.Failure<SuccessionView>(failure!);
        loaded.TryGetValue(out var found);
        var partner = FamilyCheck.Partner(found.Company, query.Partner);
        if (partner.TryGetFailure(out failure))
            return Result.Failure<SuccessionView>(failure!);
        partner.TryGetValue(out var of);
        if (await companies.FindFamilyAsync(query.ItemId, query.Partner, ct) is not { } situation)
            return Result.Success(SuccessionView.Without(query.ItemId, "estate.situation_missing"));
        var assets = await FamilyCheck.AssetsAsync(holdings, actor, calendar, query.ItemId, of!, ct);
        if (assets.TryGetFailure(out failure))
            return Result.Failure<SuccessionView>(failure!);
        assets.TryGetValue(out var held);

        var spouse = situation.Relatives.FirstOrDefault(r => r.Link == FamilyLink.Partner);
        var birth = spouse?.BirthDate ?? (spouse?.Person is { } person ? (await persons.FindAsync(person, ct))?.BirthDate : null);
        var today = await calendar.TodayAsync(ct);
        var figures = CompanyViews.Today(found.Company, today);
        var outcome = EstateMath.Of(new EstateInput(today, found.Company.Partners, figures, query.Partner, situation,
            situation.OtherAssets ?? FamilyViews.Counted(held!), birth));
        return Result.Success(FamilyViews.Succession(found.Company, figures, situation, outcome, held!));
    }
}
