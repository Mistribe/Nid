using System.Globalization;
using Nid.Core.Contracts;
using Nid.Platform.Contracts;
using Nid.RealEstate.Contracts;
using Nid.RealEstate.Domain;
using NodaTime;
using UnambitiousFx.Functional;
using UnambitiousFx.Functional.Failures;
using UnambitiousFx.Synapse.Abstractions;

namespace Nid.RealEstate.Application;

public sealed record ListCompaniesQuery(VisibilityScope Scope) : IQuery<CompanyList>;

public sealed record GetCompanyQuery(ItemId ItemId) : IQuery<CompanyDetail>, IItemScoped
{
    public AccessKind Access => AccessKind.Read;
}

/// <summary>
/// SCI spec: an SCI with its first statement, in euros. Its owners are its household partners. The ids of <paramref name="Partners"/> only
/// link them to the sums <paramref name="First"/> says they are owed: they are stored under new ones.
/// </summary>
public sealed record CreateCompanyCommand(
    string Name, string HouseLabel, string? Note, Visibility Visibility, ShareLevel ShareLevel, IReadOnlyList<CompanyPartner> Partners,
    CompanyStatement First) : ICommand<ItemId>, ICreatesItem, ITransactional
{
    public IReadOnlyList<OwnerShare> Owners => CompanyMath.OwnerShares(Partners);
}

/// <summary>
/// The name, the house's and the note as they are to be; a null <paramref name="Partners"/>, <paramref name="Visibility"/> or
/// <paramref name="ShareLevel"/> keeps the SCI's. Partners are matched by id, one with an unknown id joins. Changing them takes an owner.
/// </summary>
public sealed record EditCompanyCommand(
    ItemId ItemId, string Name, string HouseLabel, string? Note, Visibility? Visibility, ShareLevel? ShareLevel,
    IReadOnlyList<CompanyPartner>? Partners, uint Version) : ICommand<ItemId>, IItemScoped, ITransactional
{
    public AccessKind Access => AccessKind.Write;
}

/// <summary><paramref name="New"/>: a statement to add; otherwise the one of the same id is replaced.</summary>
public sealed record SaveCompanyStatementCommand(ItemId ItemId, CompanyStatement Statement, bool New, uint Version) : ICommand<ItemId>, IItemScoped, ITransactional
{
    public AccessKind Access => AccessKind.Write;
}

public sealed record DeleteCompanyStatementCommand(ItemId ItemId, Guid Statement, uint Version) : ICommand<ItemId>, IItemScoped, ITransactional
{
    public AccessKind Access => AccessKind.Write;
}

public sealed record ArchiveCompanyCommand(ItemId ItemId) : ICommand<ItemId>, IItemScoped, ITransactional
{
    public AccessKind Access => AccessKind.Write;
}

public sealed record UnarchiveCompanyCommand(ItemId ItemId) : ICommand<ItemId>, IItemScoped, ITransactional
{
    public AccessKind Access => AccessKind.Write;
}

public sealed record CompanyDeletionQuery(ItemId ItemId) : IQuery<ItemDeletionPreview>, IItemScoped
{
    public AccessKind Access => AccessKind.Write;
}

/// <summary><paramref name="Version"/>: the one the preview read.</summary>
public sealed record DeleteCompanyCommand(ItemId ItemId, uint Version) : ICommand<ItemId>, IItemScoped, IConfirmedInBrowser
{
    public AccessKind Access => AccessKind.Write;
}

internal static class CompanyCheck
{
    /// <summary>The SCI and its item; any other item answers as a missing SCI.</summary>
    public static async Task<Result<(StoredCompany Company, ItemAccess Item)>> LoadAsync(
        ICompanyStore companies, IItemRegistry items, ItemId id, CancellationToken ct)
        => await companies.FindAsync(id, ct) is { } company && await items.FindAsync(id, ct) is { } item
            ? Result.Success((company, item))
            : Result.Failure<(StoredCompany, ItemAccess)>(new NotFoundFailure("company", id.ToString()));

    /// <summary>Every write locks the SCI's row for its transaction, then compares its version, which any change of any part moves.</summary>
    public static async Task<Result<(StoredCompany Company, ItemAccess Item)>> LockAsync(
        ICompanyStore companies, IItemRegistry items, ItemId id, uint version, CancellationToken ct)
    {
        await companies.LockAsync(id, ct);
        var loaded = await LoadAsync(companies, items, id, ct);
        return loaded.TryGetValue(out var found) && found.Company.Version != version
            ? Result.Failure<(StoredCompany, ItemAccess)>(LoanCheck.Conflict(CompanyCodes.Conflict, "SCI"))
            : loaded;
    }

    /// <summary>The owners are the household partners: a refusal of theirs is the partners field's.</summary>
    public static Failure AtPartners(Failure refused) => FieldErrors.At(refused, "partners");

    public static Failure Refuse(string code, string message, string field)
        => new(code, message, new Dictionary<string, object?> { ["field"] = field });
}

[RequestHandler<ListCompaniesQuery, CompanyList>]
public sealed class ListCompaniesHandler(
    IVisibleItems visible, IItemRegistry items, ICompanyStore companies, IHouseholdCalendar calendar, IActorAccessor actor)
    : IRequestHandler<ListCompaniesQuery, CompanyList>
{
    private static readonly StringComparer French = StringComparer.Create(new CultureInfo("fr-FR"), true);

    public async ValueTask<Result<CompanyList>> HandleAsync(ListCompaniesQuery query, CancellationToken ct = default)
    {
        var ids = await visible.ForAsync(actor.Current!.PersonId!.Value, query.Scope, includeArchived: true, ct);
        var today = await calendar.TodayAsync(ct);
        var found = await companies.FindManyAsync(ids.ToList(), ct);
        var accesses = await items.FindManyAsync(found.Select(c => c.ItemId).ToList(), ct);
        return Result.Success(new CompanyList(found.Where(c => accesses.ContainsKey(c.ItemId))
            .Select(c => CompanyViews.Summary(accesses[c.ItemId], c, today))
            .OrderBy(c => c.Name, French).ThenBy(c => c.Id.Value).ToList()));
    }
}

[RequestHandler<GetCompanyQuery, CompanyDetail>]
public sealed class GetCompanyHandler(
    ICompanyStore companies, IItemRegistry items, IHouseholdCalendar calendar, IAccessPolicy policy, IActorAccessor actor, IItemRules rules)
    : IRequestHandler<GetCompanyQuery, CompanyDetail>
{
    public async ValueTask<Result<CompanyDetail>> HandleAsync(GetCompanyQuery query, CancellationToken ct = default)
    {
        var loaded = await CompanyCheck.LoadAsync(companies, items, query.ItemId, ct);
        if (loaded.TryGetFailure(out var failure))
            return Result.Failure<CompanyDetail>(failure!);
        loaded.TryGetValue(out var found);
        var person = actor.Current!.PersonId!.Value;
        var canWrite = (await policy.CheckAsync(person, query.ItemId, AccessKind.Write, ct)).IsSuccess;
        return Result.Success(CompanyViews.Detail(found.Item, found.Company, await calendar.TodayAsync(ct), canWrite,
            canWrite && rules.CanCreate(person, found.Item.Owners)));
    }
}

[RequestHandler<CreateCompanyCommand, ItemId>]
public sealed class CreateCompanyHandler(IItemRegistry items, ICompanyStore companies, IHouseholdCalendar calendar)
    : IRequestHandler<CreateCompanyCommand, ItemId>
{
    public async ValueTask<Result<ItemId>> HandleAsync(CreateCompanyCommand command, CancellationToken ct = default)
    {
        if ((CompanyRules.Text(command.Name, "name") ?? CompanyRules.Text(command.HouseLabel, "houseLabel") ?? CompanyRules.Note(command.Note)
             ?? CompanyRules.Partners(command.Partners)
             ?? CompanyRules.Statement(command.First, command.Partners, await calendar.TodayAsync(ct))) is { } refused)
            return Result.Failure<ItemId>(refused);

        var created = await items.CreateAsync(new NewItem("realestate", "company", command.Name, command.Visibility, Currency.Eur.Code,
            command.Owners, command.ShareLevel), ct);
        if (created.TryGetFailure(out var failure))
            return Result.Failure<ItemId>(CompanyCheck.AtPartners(failure!));
        created.TryGetValue(out var id);

        var ids = command.Partners.ToDictionary(p => p.Id, _ => Guid.CreateVersion7());
        await companies.CreateAsync(id, command.HouseLabel, command.Note, command.Partners.Select(p => p with { Id = ids[p.Id] }).ToList(),
            command.First with { Id = Guid.CreateVersion7(), Owed = command.First.Owed.ToDictionary(o => ids[o.Key], o => o.Value) }, ct);
        return Result.Success(id);
    }
}

[RequestHandler<EditCompanyCommand, ItemId>]
public sealed class EditCompanyHandler(
    IItemRegistry items, ICompanyStore companies, IItemRules rules, IPersonRegistry persons, IActorAccessor actor)
    : IRequestHandler<EditCompanyCommand, ItemId>
{
    public async ValueTask<Result<ItemId>> HandleAsync(EditCompanyCommand command, CancellationToken ct = default)
    {
        var loaded = await CompanyCheck.LockAsync(companies, items, command.ItemId, command.Version, ct);
        if (loaded.TryGetFailure(out var failure))
            return Result.Failure<ItemId>(failure!);
        loaded.TryGetValue(out var found);
        var (company, item) = found;

        var partners = command.Partners ?? company.Partners;
        if ((CompanyRules.Text(command.Name, "name") ?? CompanyRules.Text(command.HouseLabel, "houseLabel") ?? CompanyRules.Note(command.Note)
             ?? CompanyRules.Partners(partners)) is { } refused)
            return Result.Failure<ItemId>(refused);

        var person = actor.Current!.PersonId!.Value;
        // Any change of theirs takes an owner, even one the owners' basis points do not show (an outside partner's shares).
        if (!partners.SequenceEqual(company.Partners) && !rules.CanCreate(person, item.Owners))
            return Result.Failure<ItemId>(new UnauthorizedFailure("Only the SCI's household partners change its partners.", null));
        // A line given to someone else is a departure and an arrival: what the SCI owes stays with the person who lent it.
        var before = company.Partners.ToDictionary(p => p.Id, p => p.Person);
        partners = partners.Select(p => before.TryGetValue(p.Id, out var was) && was == p.Person ? p : p with { Id = Guid.CreateVersion7() }).ToList();
        var left = company.Partners.Select(p => p.Id).Except(partners.Select(p => p.Id)).ToList();
        if (left.Any(p => company.Statements[^1].Owed.GetValueOrDefault(p) > 0m))
            return Result.Failure<ItemId>(CompanyCheck.Refuse(CompanyCodes.PartnerOwed, "The SCI still owes this partner money in its latest statement.", "partners"));

        var target = OwnershipEdit.Of(item, command.Visibility, command.ShareLevel, CompanyMath.OwnerShares(partners));
        if (await OwnershipEdit.RefusalAsync(rules, persons, person, item, target, "SCI", ct) is { } refusedOwnership)
            return Result.Failure<ItemId>(CompanyCheck.AtPartners(refusedOwnership));
        var replaced = await OwnershipEdit.ReplaceAsync(items, item, command.Name, target, ct);
        if (replaced.TryGetFailure(out failure))
            return Result.Failure<ItemId>(CompanyCheck.AtPartners(failure!));

        await companies.UpdateAsync(command.ItemId, command.HouseLabel, command.Note, partners, ct);
        return Result.Success(command.ItemId);
    }
}

[RequestHandler<SaveCompanyStatementCommand, ItemId>]
public sealed class SaveCompanyStatementHandler(IItemRegistry items, ICompanyStore companies, IHouseholdCalendar calendar)
    : IRequestHandler<SaveCompanyStatementCommand, ItemId>
{
    public async ValueTask<Result<ItemId>> HandleAsync(SaveCompanyStatementCommand command, CancellationToken ct = default)
    {
        var loaded = await CompanyCheck.LockAsync(companies, items, command.ItemId, command.Version, ct);
        if (loaded.TryGetFailure(out var failure))
            return Result.Failure<ItemId>(failure!);
        loaded.TryGetValue(out var found);

        var statement = command.New ? command.Statement with { Id = Guid.CreateVersion7() } : command.Statement;
        if (!command.New && found.Company.Statements.All(s => s.Id != statement.Id))
            return Result.Failure<ItemId>(new NotFoundFailure("company_statement", statement.Id.ToString()));
        if (CompanyRules.Statement(statement, found.Company.Partners, await calendar.TodayAsync(ct)) is { } refused)
            return Result.Failure<ItemId>(refused);
        if (found.Company.Statements.Any(s => s.AsOf == statement.AsOf && s.Id != statement.Id))
            return Result.Failure<ItemId>(CompanyCheck.Refuse(CompanyCodes.StatementExists, "The SCI already has a statement on this date.", "asOf"));

        await companies.SaveStatementAsync(command.ItemId, statement, ct);
        return Result.Success(command.ItemId);
    }
}

[RequestHandler<DeleteCompanyStatementCommand, ItemId>]
public sealed class DeleteCompanyStatementHandler(IItemRegistry items, ICompanyStore companies) : IRequestHandler<DeleteCompanyStatementCommand, ItemId>
{
    public async ValueTask<Result<ItemId>> HandleAsync(DeleteCompanyStatementCommand command, CancellationToken ct = default)
    {
        var loaded = await CompanyCheck.LockAsync(companies, items, command.ItemId, command.Version, ct);
        if (loaded.TryGetFailure(out var failure))
            return Result.Failure<ItemId>(failure!);
        loaded.TryGetValue(out var found);
        if (found.Company.Statements.All(s => s.Id != command.Statement))
            return Result.Failure<ItemId>(new NotFoundFailure("company_statement", command.Statement.ToString()));
        if (found.Company.Statements.Count == 1)
            return Result.Failure<ItemId>(new Failure(CompanyCodes.LastStatement, "An SCI keeps at least one statement."));

        await companies.DeleteStatementAsync(command.ItemId, command.Statement, ct);
        return Result.Success(command.ItemId);
    }
}

[RequestHandler<ArchiveCompanyCommand, ItemId>]
public sealed class ArchiveCompanyHandler(ICompanyStore companies, IItemRegistry items, IClock clock) : IRequestHandler<ArchiveCompanyCommand, ItemId>
{
    public async ValueTask<Result<ItemId>> HandleAsync(ArchiveCompanyCommand command, CancellationToken ct = default)
    {
        var loaded = await CompanyCheck.LoadAsync(companies, items, command.ItemId, ct);
        if (loaded.TryGetFailure(out var failure))
            return Result.Failure<ItemId>(failure!);
        return (await items.ArchiveAsync(command.ItemId, clock.GetCurrentInstant(), ct)).Map(() => command.ItemId);
    }
}

[RequestHandler<UnarchiveCompanyCommand, ItemId>]
public sealed class UnarchiveCompanyHandler(ICompanyStore companies, IItemRegistry items) : IRequestHandler<UnarchiveCompanyCommand, ItemId>
{
    public async ValueTask<Result<ItemId>> HandleAsync(UnarchiveCompanyCommand command, CancellationToken ct = default)
    {
        var loaded = await CompanyCheck.LoadAsync(companies, items, command.ItemId, ct);
        if (loaded.TryGetFailure(out var failure))
            return Result.Failure<ItemId>(failure!);
        return (await items.UnarchiveAsync(command.ItemId, ct)).Map(() => command.ItemId);
    }
}

[RequestHandler<CompanyDeletionQuery, ItemDeletionPreview>]
public sealed class CompanyDeletionHandler(IItemDeletions deletions) : IRequestHandler<CompanyDeletionQuery, ItemDeletionPreview>
{
    public async ValueTask<Result<ItemDeletionPreview>> HandleAsync(CompanyDeletionQuery query, CancellationToken ct = default)
        => await deletions.PreviewAsync(query.ItemId, "realestate", "company", ct);
}

[RequestHandler<DeleteCompanyCommand, ItemId>]
public sealed class DeleteCompanyHandler(IItemDeletions deletions) : IRequestHandler<DeleteCompanyCommand, ItemId>
{
    public async ValueTask<Result<ItemId>> HandleAsync(DeleteCompanyCommand command, CancellationToken ct = default)
        => (await deletions.DeleteAsync(command.ItemId, "realestate", "company", command.Version, ct)).Map(() => command.ItemId);
}
