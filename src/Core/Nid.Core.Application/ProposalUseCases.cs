using System.Text.Json;
using Microsoft.Extensions.Logging;
using Nid.Core.Contracts;
using Nid.Platform.Contracts;
using UnambitiousFx.Functional;
using UnambitiousFx.Functional.Failures;
using UnambitiousFx.Synapse.Abstractions;
using NodaTime;

namespace Nid.Core.Application;

/// <summary>Spec 4C1 D3: one handler per kind, found by its kind.</summary>
public sealed class ProposalHandlers(IEnumerable<IProposalHandler> handlers)
{
    private readonly Dictionary<string, IProposalHandler> byKind = handlers.ToDictionary(h => h.Kind, StringComparer.Ordinal);

    public IProposalHandler? Find(string? kind) => kind is null ? null : byKind.GetValueOrDefault(kind);
}

public sealed record ProposalView(
    Guid Id, string Kind, Guid? TargetItemId, string Status, JsonElement Payload, JsonElement? EditedPayload, int PayloadVersion,
    IReadOnlyList<ProposalWarning> Warnings, string? SubjectKey, string? SourceLabel, string CreatedVia, Instant CreatedAt,
    Guid CreatedByPersonId, Guid? SupersededById, Instant? DecidedAt, Guid? DecidedByPersonId, string? DecisionNote,
    IReadOnlyList<Guid> AppliedRefs, uint Version, string? TargetName, Guid? DocumentId) : IExposesDocuments
{
    /// <summary>Tranche 3 design §4.1: the source document's id leaves (REST and MCP) for a reader of that document only (#516: the pipeline's mask).</summary>
    public IEnumerable<Guid> ExposedDocuments() => DocumentId is { } d ? [d] : [];

    public object WithReadableDocuments(IReadOnlySet<Guid> readable) => Masked(readable);

    internal ProposalView Masked(IReadOnlySet<Guid> readable) => this with { DocumentId = readable.Keep(DocumentId) };

    public static ProposalView From(StoredProposal p, string? targetName, IReadOnlyList<ProposalWarning>? extra = null) => new(
        p.Id, p.Kind, p.Target?.Value, p.Status.ToString().ToLowerInvariant(), p.Payload, p.EditedPayload, p.PayloadVersion,
        extra is null ? p.Warnings : [.. p.Warnings, .. extra], p.SubjectKey, p.SourceLabel, p.CreatedVia,
        p.CreatedAt, p.CreatedBy.Value, p.SupersededById, p.DecidedAt, p.DecidedBy?.Value,
        p.DecisionNote, p.AppliedRefs, p.Version, targetName, p.DocumentId);
}

/// <summary>
/// <see cref="Proposal"/> is null when the document matches what Nid expects (<see cref="Conforme"/>, spec 4D1 D3): nothing was stored.
/// <see cref="Summary"/> is the kind's own addition to the assistant's answer (spec 4D2 §2), or null.
/// </summary>
public sealed record SubmittedProposal(ProposalView? Proposal, bool Created, JsonElement? Conforme = null, JsonElement? Summary = null)
    : IExposesItems, IExposesDocuments
{
    public IEnumerable<ItemId> ExposedItems() => Proposal?.TargetItemId is { } target ? [new ItemId(target)] : [];

    public IEnumerable<Guid> ExposedDocuments() => Proposal?.ExposedDocuments() ?? [];

    public object WithReadableDocuments(IReadOnlySet<Guid> readable) => this with { Proposal = Proposal?.Masked(readable) };
}

/// <summary><see cref="Total"/>: the proposals the query matches, on every page (#774).</summary>
public sealed record ProposalList(IReadOnlyList<ProposalView> Items, int Total) : IExposesItems, IExposesDocuments
{
    public IEnumerable<ItemId> ExposedItems() => Items.Where(p => p.TargetItemId is not null).Select(p => new ItemId(p.TargetItemId!.Value)).Distinct();

    public IEnumerable<Guid> ExposedDocuments() => Items.SelectMany(p => p.ExposedDocuments());

    public object WithReadableDocuments(IReadOnlySet<Guid> readable) => this with { Items = [.. Items.Select(p => p.Masked(readable))] };
}

/// <summary><paramref name="Overlaps"/> (#855): for who can decide it, the other adults' proposals on the same resource.</summary>
public sealed record ProposalDetail(ProposalView Proposal, JsonElement? Preview, bool CanDecide, IReadOnlyList<ProposalOverlap> Overlaps)
    : IExposesItems, IExposesDocuments
{
    public IEnumerable<ItemId> ExposedItems() => Proposal.TargetItemId is { } target ? [new ItemId(target)] : [];

    public IEnumerable<Guid> ExposedDocuments() => Proposal.ExposedDocuments();

    public object WithReadableDocuments(IReadOnlySet<Guid> readable) => this with { Proposal = Proposal.Masked(readable) };
}

/// <summary>
/// <paramref name="ItemId"/> is null for a kind that does not need a target (<see cref="IProposalHandler.NeedsTarget"/>).
/// <paramref name="DocumentId"/>: the source document, which the caller has checked the actor can read.
/// </summary>
public sealed record SubmitProposalCommand(string Kind, ItemId? ItemId, JsonElement Payload, string? SourceLabel, Guid? DocumentId = null)
    : ICommand<SubmittedProposal>, IOptionalItemScoped, IRequiresScope
{
    public AccessKind Access => AccessKind.Write;
    public string RequiredScope => ScopeNames.Write;
}

/// <summary>
/// Issue #373: <paramref name="Target"/> narrows the list to the proposals on that item, when the actor can read it.
/// #774: <paramref name="Search"/> is part of the source label or of the target's name, whatever the case;
/// <paramref name="Page"/> (from 1) answers <see cref="PageSize"/> proposals, null answers them all.
/// </summary>
public sealed record ListProposalsQuery(string? Status, ItemId? Target = null, string? Search = null, int? Page = null,
    int PageSize = ListProposalsQuery.DefaultPageSize) : IQuery<ProposalList>
{
    public const int DefaultPageSize = 50;
}

public sealed record GetProposalQuery(Guid Id) : IQuery<ProposalDetail>, IProposalScoped
{
    Guid IProposalScoped.ProposalId => Id;

    public AccessKind Access => AccessKind.Read;
}

/// <summary><paramref name="Acknowledged"/> (#855): the approved overlaps the decider saw; one missing refuses the approval.</summary>
public sealed record ApproveProposalCommand(Guid Id, uint Version, JsonElement? EditedPayload, IReadOnlyList<Guid>? Acknowledged = null)
    : ICommand<ProposalView>, IBrowserOnly, IProposalScoped
{
    Guid IProposalScoped.ProposalId => Id;

    public AccessKind Access => AccessKind.Write;
}

public sealed record RejectProposalCommand(Guid Id, uint Version, string? Note) : ICommand<ProposalView>, IBrowserOnly, IProposalScoped
{
    Guid IProposalScoped.ProposalId => Id;

    public AccessKind Access => AccessKind.Write;
}

/// <summary>
/// A token takes back what a token of its person submitted, while it waits: no decision, and nothing of another person's, of the
/// browser's or of a job's. The answer is the deleted id.
/// </summary>
public sealed record DeleteProposalCommand(Guid Id, uint Version) : ICommand<Guid>, IRequiresScope, IProposalScoped
{
    Guid IProposalScoped.ProposalId => Id;

    public AccessKind Access => AccessKind.Read;

    public string RequiredScope => ScopeNames.Write;
}

/// <summary>
/// Spec 4D1 §5: a document written directly — the kind's validation then its application in one unit of work, as the
/// token's actor; no proposal row (the write log records the module's rows). <paramref name="DocumentId"/> as <see cref="SubmitProposalCommand"/>'s.
/// </summary>
public sealed record ApplyDirectCommand(string Kind, ItemId? ItemId, JsonElement Payload, Guid? DocumentId = null) : ICommand<DirectWrite>, IOptionalItemScoped, IDirectWrite
{
    public AccessKind Access => AccessKind.Write;
}

/// <summary>`applied` with what was written and what was left out as already recorded, or `conforme` with nothing written; <c>Summary</c> as <see cref="SubmittedProposal"/>'s.</summary>
public sealed record DirectWrite(
    string Outcome, IReadOnlyList<Guid> AppliedRefs, IReadOnlyList<ProposalWarning> Skipped, JsonElement? Conforme, JsonElement? Summary = null);

internal static class ProposalAccess
{
    /// <summary>Spec 4C2 D2: the targets' names, in one registry read whatever the list's length.</summary>
    public static async Task<Func<ItemId?, string?>> NamesAsync(IItemRegistry items, IEnumerable<ItemId?> targets, CancellationToken ct)
    {
        var found = await items.FindManyAsync(targets.OfType<ItemId>().Distinct().ToList(), ct);
        return id => id is { } target && found.TryGetValue(target, out var item) ? item.DisplayName : null;
    }

    public static string NoticeKey(Guid proposal) => ProposalNotices.Key(proposal);

    /// <summary>
    /// #384: a kind that asks the other adults' consent (<see cref="PrivateRequestProposal"/>) is decided by those who read its target,
    /// never by whoever asked; every other kind by those who write it.
    /// </summary>
    public static bool ByConsent(string kind) => kind == PrivateRequestProposal.KindName;

    /// <summary>Whether <paramref name="person"/> may decide a proposal on <paramref name="target"/> (as <see cref="LoadAsync"/>, <c>canDecide</c> and the notice).</summary>
    private static async Task<bool> DecidesAsync(IAccessPolicy policy, PersonId person, string kind, ItemId target, PersonId submitter, CancellationToken ct)
        => ByConsent(kind)
            ? person != submitter && (await policy.CheckAsync(person, target, AccessKind.Read, ct)).IsSuccess
            : (await policy.CheckAsync(person, target, AccessKind.Write, ct)).IsSuccess;

    /// <summary>Who can decide it: the person it is for without a target, else every active adult <see cref="DecidesAsync"/> lets decide.</summary>
    public static async Task<IReadOnlyList<PersonId>> DecidersAsync(
        IPersonRegistry persons, IAccessPolicy policy, string kind, ItemId? target, PersonId forPerson, CancellationToken ct)
    {
        if (target is null)
            return [forPerson];
        var deciders = new List<PersonId>();
        foreach (var adult in (await persons.ListAsync(ct)).Where(p => p is { Kind: PersonKind.Adult, IsPending: false }))
            if (await DecidesAsync(policy, adult.Id, kind, target.Value, forPerson, ct))
                deciders.Add(adult.Id);
        return deciders;
    }

    /// <summary>The <c>canDecide</c> of a proposal's detail: pending, and <see cref="DecidesAsync"/> (without a target, its submitter).</summary>
    public static async Task<bool> CanDecideAsync(IAccessPolicy policy, StoredProposal proposal, PersonId me, CancellationToken ct)
        => proposal.Status == ProposalStatus.Pending
           && (proposal.Target is not { } target || await DecidesAsync(policy, me, proposal.Kind, target, proposal.CreatedBy, ct));

    /// <summary>A kind that needs a target refuses a proposal without one, at <c>targetItemId</c>.</summary>
    public static Result Target(IProposalHandler handler, ItemId? target)
        => handler.NeedsTarget && target is null
            ? Result.Failure(FieldErrors.At(new Failure(ProposalCodes.TargetRequired, "This kind needs a target item.", null), "targetItemId"))
            : Result.Success();

    /// <summary>
    /// The proposal, if the actor may <paramref name="access"/> its target: unreadable answers not found (authorization.md §6).
    /// A refusal by the target's rights is recorded as `access_denied` (spec 4D1 D9); an unknown id is not.
    /// </summary>
    public static async Task<Result<(StoredProposal Proposal, PersonId Me)>> LoadAsync(
        IProposalStore store, IAccessPolicy policy, IActorAccessor accessor, IAccessDenials denials, Guid id, AccessKind access, CancellationToken ct)
    {
        if (accessor.Current?.PersonId is not { } me)
            return Result.Failure<(StoredProposal, PersonId)>(new UnauthorizedFailure("A person decides proposals.", null));
        var proposal = await store.FindAsync(id, ct);
        // #498, decision N: another adult's pending assistant proposal does not exist for me.
        if (proposal is null || AssistantProposals.HiddenFrom(proposal, me))
            return Result.Failure<(StoredProposal, PersonId)>(new NotFoundFailure("proposal", id.ToString()));
        // Without a target, the submitter alone reads and decides it; what it creates is checked when it is applied.
        if (proposal.Target is not { } target)
            return proposal.ForPerson == me
                ? Result.Success((proposal, me))
                : Result.Failure<(StoredProposal, PersonId)>(new NotFoundFailure("proposal", id.ToString()));
        if ((await policy.CheckAsync(me, target, AccessKind.Read, ct)).TryGetFailure(out _))
        {
            await denials.RecordAsync(me, target, "read", ct);
            return Result.Failure<(StoredProposal, PersonId)>(new NotFoundFailure("proposal", id.ToString()));
        }
        // #384: the other adult consents by reading the item, the owner who asked never decides.
        if (access == AccessKind.Write && ByConsent(proposal.Kind))
            return proposal.CreatedBy != me
                ? Result.Success((proposal, me))
                : Result.Failure<(StoredProposal, PersonId)>(new UnauthorizedFailure("The other adult decides this request.", null));
        if (access == AccessKind.Write && (await policy.CheckAsync(me, target, AccessKind.Write, ct)).TryGetFailure(out var denied))
        {
            await denials.RecordAsync(me, target, "write", ct);
            return Result.Failure<(StoredProposal, PersonId)>(denied!);
        }
        return Result.Success((proposal, me));
    }

    /// <summary>A handler reads an object; anything else (absent, null, array, scalar) is refused before it runs.</summary>
    public static Result Payload(JsonElement payload, string path)
        => payload.ValueKind == JsonValueKind.Object
            ? Result.Success()
            : Result.Failure(FieldErrors.At(new Failure(FieldErrors.ShapeCode, "A JSON object is required.", null), path));

    public static Result Text(string? value, int max, string path)
        => value is not null && (value.Trim().Length == 0 || value.Trim().Length > max)
            ? Result.Failure(FieldErrors.At(new Failure("request.invalid", $"1 to {max} characters.", null), path))
            : Result.Success();
}

public sealed class ProposalSubmitter(IInvoker invoker, IProposalStore store) : IProposalSubmitter
{
    public async Task<Result<bool>> SubmitAsync(string kind, ItemId? item, JsonElement payload, string? sourceLabel, CancellationToken ct)
        => (await invoker.InvokeAsync(new SubmitProposalCommand(kind, item, payload, sourceLabel), ct)).Map(submitted => submitted.Created);

    public async Task<IReadOnlyList<JsonElement>> PendingAsync(string kind, ItemId item, CancellationToken ct)
        => [.. (await store.ListAsync(new HashSet<ItemId> { item }, null, ProposalStatus.Pending, ct)).Where(p => p.Kind == kind).Select(p => p.Payload)];
}

[RequestHandler<SubmitProposalCommand, SubmittedProposal>]
public sealed class SubmitProposalHandler(
    ProposalHandlers handlers, IProposalStore store, IActorAccessor accessor, IItemRegistry items, IPersonRegistry persons, IAccessPolicy policy, INotifier notifier)
    : IRequestHandler<SubmitProposalCommand, SubmittedProposal>
{
    public async ValueTask<Result<SubmittedProposal>> HandleAsync(SubmitProposalCommand command, CancellationToken ct = default)
    {
        var actor = accessor.Current!;
        if (actor.PersonId is not { } me)
            return Result.Failure<SubmittedProposal>(new UnauthorizedFailure("A person submits proposals.", null));
        if (ProposalAccess.Text(command.SourceLabel, 200, "sourceLabel").TryGetFailure(out var invalid))
            return Result.Failure<SubmittedProposal>(invalid!);
        if (handlers.Find(command.Kind) is not { } handler)
            return Result.Failure<SubmittedProposal>(new Failure(ProposalCodes.KindUnknown, $"'{command.Kind}' is not a proposal kind.", null));
        if (ProposalAccess.Payload(command.Payload, "payload").TryGetFailure(out var notObject))
            return Result.Failure<SubmittedProposal>(notObject!);
        if (ProposalAccess.Target(handler, command.ItemId).TryGetFailure(out var noTarget))
            return Result.Failure<SubmittedProposal>(noTarget!);

        var checkedPayload = await handler.ValidateAsync(command.ItemId ?? default, command.Payload, edited: false, ct);
        if (!checkedPayload.TryGetValue(out var check))
            return Result.Failure<SubmittedProposal>(checkedPayload.TryGetFailure(out var failure) ? failure! : throw new InvalidOperationException());

        if (check!.Conforme is { } conforme)
            return Result.Success(new SubmittedProposal(null, false, conforme));

        // Before the submit commits: a lookup that fails then fails the request with nothing stored, so a retry is not deduplicated
        // into a proposal whose notice was never published.
        // Decision N: an assistant proposal is told to its author alone, who decides it or not.
        IReadOnlyList<PersonId> deciders = actor.Via == ActorOrigin.Assistant
            ? [me]
            : await ProposalAccess.DecidersAsync(persons, policy, handler.Kind, command.ItemId, me, ct);
        var outcome = await store.SubmitAsync(new NewProposal(handler.Module, handler.Kind, command.ItemId, me, check.SubjectKey,
            check.Payload, handler.PayloadVersion, check.Warnings, actor.Via.ToWire(), actor.TokenId, command.SourceLabel?.Trim(), command.DocumentId), ct);
        if (outcome.Created)
        {
            foreach (var older in outcome.Superseded ?? [])
                await notifier.ResolveAsync(ProposalAccess.NoticeKey(older), ct);
            await notifier.PublishAsync(new Notice(ProposalNotices.Pending, new Recipients.People(deciders),
                ProposalAccess.NoticeKey(outcome.Proposal.Id), outcome.Proposal.Target is { } t ? [t] : [], new Dictionary<string, string>()), ct);
        }
        var names = await ProposalAccess.NamesAsync(items, [outcome.Proposal.Target], ct);
        return Result.Success(new SubmittedProposal(ProposalView.From(outcome.Proposal, names(outcome.Proposal.Target)), outcome.Created, null, check.Summary));
    }
}

[RequestHandler<ListProposalsQuery, ProposalList>]
public sealed class ListProposalsHandler(IProposalStore store, IVisibleItems visible, IActorAccessor accessor, IItemRegistry items, IAccessPolicy policy)
    : IRequestHandler<ListProposalsQuery, ProposalList>
{
    public async ValueTask<Result<ProposalList>> HandleAsync(ListProposalsQuery query, CancellationToken ct = default)
    {
        if (accessor.Current?.PersonId is not { } me)
            return Result.Failure<ProposalList>(new UnauthorizedFailure("A person reads proposals.", null));
        if (!Enum.TryParse<ProposalStatus>(query.Status ?? "pending", ignoreCase: true, out var status) || !Enum.IsDefined(status))
            return Result.Failure<ProposalList>(FieldErrors.At(new Failure("request.invalid", "pending, approved, rejected or superseded.", null), "status"));
        var targets = await visible.ForAsync(me, VisibilityScope.Me, includeArchived: true, ct);
        var size = Math.Max(query.PageSize, 1);
        var skip = query.Page is { } page ? (Math.Max(page, 1) - 1) * size : 0;
        var take = query.Page is null ? (int?)null : size;
        var search = string.IsNullOrWhiteSpace(query.Search) ? null : query.Search;
        // The browser's « À valider » shows only what its reader can decide (as canDecide); a token still lists every pending one it reads.
        var writable = status == ProposalStatus.Pending && accessor.Current!.TokenId is null
            ? await policy.CheckManyAsync(me, targets.ToList(), AccessKind.Write, ct) : null;
        var stored = query.Target is { } target
            ? await store.PageAsync(targets.Contains(target) ? new HashSet<ItemId> { target } : new HashSet<ItemId>(), null, status, me, search, skip, take, ct, writable)
            : await store.PageAsync(targets, me, status, me, search, skip, take, ct, writable);
        var names = await ProposalAccess.NamesAsync(items, stored.Items.Select(p => p.Target), ct);
        return Result.Success(new ProposalList(stored.Items.Select(p => ProposalView.From(p, names(p.Target))).ToList(), stored.Total));
    }
}

[RequestHandler<GetProposalQuery, ProposalDetail>]
public sealed class GetProposalHandler(
    IContextAccessor context, IProposalStore store, IAccessPolicy policy, IActorAccessor accessor, ProposalHandlers handlers, IItemRegistry items)
    : IRequestHandler<GetProposalQuery, ProposalDetail>
{
    public async ValueTask<Result<ProposalDetail>> HandleAsync(GetProposalQuery query, CancellationToken ct = default)
    {
        var (proposal, me) = (CheckedResources.Of<StoredProposal>(context, query), accessor.Current!.PersonId!.Value);
        var canDecide = await ProposalAccess.CanDecideAsync(policy, proposal, me, ct)
            && accessor.Current?.TokenId is null; // deciding is browser-only
        var names = await ProposalAccess.NamesAsync(items, [proposal.Target], ct);
        var handler = handlers.Find(proposal.Kind);
        if (handler is null || handler.PayloadVersion != proposal.PayloadVersion)
            return Result.Success(new ProposalDetail(ProposalView.From(proposal, names(proposal.Target), proposal.Status == ProposalStatus.Pending
                ? [new ProposalWarning(ProposalCodes.PayloadVersionUnsupported, "error", "This proposal can only be rejected.")] : null), null, canDecide, []));
        var preview = proposal.Status == ProposalStatus.Pending
            ? await handler.PreviewAsync(proposal.Target ?? default, proposal.EditedPayload ?? proposal.Payload, ct) : (JsonElement?)null;
        var overlaps = canDecide ? await OverlapsAsync(handler, proposal, me, ct) : [];
        return Result.Success(new ProposalDetail(ProposalView.From(proposal, names(proposal.Target)), preview, canDecide, overlaps));
    }

    /// <summary>Without a target no item rights cover the resource: its overlaps show only to who could still apply the proposal.</summary>
    private async Task<IReadOnlyList<ProposalOverlap>> OverlapsAsync(IProposalHandler handler, StoredProposal proposal, PersonId me, CancellationToken ct)
    {
        var overlaps = await store.OverlapsAsync(proposal, me, ct);
        return overlaps.Count == 0 || proposal.Target is not null
               || (await handler.ValidateAsync(default, proposal.EditedPayload ?? proposal.Payload, edited: false, ct)).IsSuccess
            ? overlaps
            : [];
    }
}

[RequestHandler<ApproveProposalCommand, ProposalView>]
public sealed partial class ApproveProposalHandler(
    IProposalStore store, IContextAccessor context, IActorAccessor accessor, ProposalHandlers handlers, IUnitOfWork unitOfWork,
    IItemRegistry items, INotifier notifier, IApprovingProposal approving, ILogger<ApproveProposalHandler> logger)
    : IRequestHandler<ApproveProposalCommand, ProposalView>
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not add apply_failed to proposal {ProposalId}")]
    private partial void LogWarnFailed(Guid proposalId, Exception exception);

    public async ValueTask<Result<ProposalView>> HandleAsync(ApproveProposalCommand command, CancellationToken ct = default)
    {
        var (proposal, me) = (CheckedResources.Of<StoredProposal>(context, command), accessor.Current!.PersonId!.Value);
        if (proposal.Status != ProposalStatus.Pending)
            return Result.Failure<ProposalView>(new ConflictFailure("This proposal was already decided or replaced.") { Code = ProposalCodes.Decided });
        if (proposal.Version != command.Version)
            return Result.Failure<ProposalView>(new ConflictFailure("This proposal changed meanwhile: reload it.") { Code = ProposalCodes.Conflict });
        if (handlers.Find(proposal.Kind) is not { } handler || handler.PayloadVersion != proposal.PayloadVersion)
            return Fail(ProposalCodes.VersionUnsupported, "This proposal's payload is no longer read: reject it.");

        // Read before anything is written: a failing read then leaves no decision behind.
        var names = await ProposalAccess.NamesAsync(items, [proposal.Target], ct);
        var payload = command.EditedPayload ?? proposal.Payload;
        if (ProposalAccess.Payload(payload, "editedPayload").TryGetFailure(out var notObject))
            return Result.Failure<ProposalView>(notObject!);
        Failure? refused = null;
        // Set before the validation too: a kind tells an approval's check from a submission's by it.
        approving.Id = proposal.Id;
        try
        {
            await using var transaction = await unitOfWork.BeginAsync(ct);
            await store.LockResourceAsync(proposal, ct);
            var check = command.EditedPayload is not null && handler.RefuseEdit(proposal.Payload, payload) is { } notEditable
                ? Result.Failure<ProposalCheck>(notEditable)
                : await handler.ValidateAsync(proposal.Target ?? default, payload, edited: command.EditedPayload is not null, ct);
            if (check.TryGetValue(out var valid))
            {
                // #855: after the validation, which refuses who lost the resource's rights without telling what happened to it.
                var seen = command.Acknowledged ?? [];
                if ((await store.OverlapsAsync(proposal, me, ct)).Any(o => o.DecidedAt is not null && !seen.Contains(o.Id)))
                    return Result.Failure<ProposalView>(new ConflictFailure(
                        "Another adult's proposal on this resource was approved since: reload it, then confirm.") { Code = ProposalCodes.Overlap });
                // Applied and kept normalized, as a submission is.
                // A payload that now matches what Nid expects (« conforme ») has nothing to apply: approved, nothing written.
                // #23: an item delete applied here supersedes the item's other pending proposals, not this one (approving.Id, set above).
                var applied = valid!.Conforme is not null
                    ? Result.Success<IReadOnlyList<Guid>>([])
                    : await handler.ApplyAsync(proposal.Target ?? default, valid.Payload, ct);
                if (applied.TryGetValue(out var refs))
                {
                    if (proposal.DocumentId is { } document)
                        await store.StampAsync(document, refs!, ct);
                    var decided = await store.DecideAsync(proposal.Id, command.Version, ProposalStatus.Approved, me,
                        command.EditedPayload is null ? null : valid.Payload, null, refs!, ct);
                    if (!decided.TryGetValue(out var stored))
                        return Result.Failure<ProposalView>(decided.TryGetFailure(out var lost) ? lost! : throw new InvalidOperationException());
                    await transaction.CommitAsync(ct);
                    await notifier.ResolveAsync(ProposalAccess.NoticeKey(proposal.Id), ct);
                    return Result.Success(ProposalView.From(stored!, names(stored!.Target)));
                }
                applied.TryGetFailure(out refused);
            }
            else
                check.TryGetFailure(out refused);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Rolled back (the scope was disposed on the way out): the type only, the text may carry internals; the 500 stays.
            try
            {
                await WarnAsync(proposal, e.GetType().Name, "The application threw.", ct);
            }
            catch (Exception warnFailed) when (warnFailed is not OperationCanceledException)
            {
                // The original exception is the one to surface.
                LogWarnFailed(proposal.Id, warnFailed);
            }
            throw;
        }

        // Rolled back above (the scope was disposed without a commit): the warning is the only trace, in its own write.
        await WarnAsync(proposal, refused!.Code, refused.Message, ct);
        return Result.Failure<ProposalView>(refused);
    }

    /// <summary>Once per reason: a retry that fails the same way adds nothing to read.</summary>
    private Task WarnAsync(StoredProposal proposal, string code, string message, CancellationToken ct)
    {
        var warning = new ProposalWarning(ProposalCodes.ApplyFailed, "error", $"{code}: {message}");
        return proposal.Warnings.Contains(warning) ? Task.CompletedTask : store.AddWarningAsync(proposal.Id, warning, ct);
    }

    private static Result<ProposalView> Fail(string code, string message) => Result.Failure<ProposalView>(new Failure(code, message, null));
}

[RequestHandler<RejectProposalCommand, ProposalView>]
public sealed class RejectProposalHandler(
    IProposalStore store, IContextAccessor context, IActorAccessor accessor, IItemRegistry items, INotifier notifier)
    : IRequestHandler<RejectProposalCommand, ProposalView>
{
    public async ValueTask<Result<ProposalView>> HandleAsync(RejectProposalCommand command, CancellationToken ct = default)
    {
        var note = string.IsNullOrWhiteSpace(command.Note) ? null : command.Note.Trim();
        if (ProposalAccess.Text(note, 500, "note").TryGetFailure(out var invalid))
            return Result.Failure<ProposalView>(invalid!);
        var found = (Proposal: CheckedResources.Of<StoredProposal>(context, command), Me: accessor.Current!.PersonId!.Value);
        // Read before the decision is written: a failing read then leaves no decision behind.
        var names = await ProposalAccess.NamesAsync(items, [found.Proposal.Target], ct);
        var decided = await store.DecideAsync(found.Proposal.Id, command.Version, ProposalStatus.Rejected, found.Me, null, note, [], ct);
        if (!decided.TryGetValue(out var stored))
            return Result.Failure<ProposalView>(decided.TryGetFailure(out var lost) ? lost! : throw new InvalidOperationException());
        await notifier.ResolveAsync(ProposalAccess.NoticeKey(stored.Id), ct);
        // #384: the owner who asked is told the other adult refused; the item stays shared.
        if (ProposalAccess.ByConsent(stored.Kind))
            await notifier.PublishAsync(new Notice(PrivateRequestProposal.RefusedNotice, new Recipients.People([stored.CreatedBy]),
                $"{PrivateRequestProposal.RefusedNotice}:{stored.Id}", stored.Target is { } t ? [t] : [], new Dictionary<string, string>()), ct);
        return Result.Success(ProposalView.From(stored, names(stored.Target)));
    }
}

[RequestHandler<DeleteProposalCommand, Guid>]
public sealed class DeleteProposalHandler(IProposalStore store, IContextAccessor context, IActorAccessor accessor, INotifier notifier)
    : IRequestHandler<DeleteProposalCommand, Guid>
{
    public async ValueTask<Result<Guid>> HandleAsync(DeleteProposalCommand command, CancellationToken ct = default)
    {
        var proposal = CheckedResources.Of<StoredProposal>(context, command);
        if (proposal.CreatedBy != accessor.Current!.PersonId!.Value || proposal.TokenId is null)
            return Result.Failure<Guid>(new Failure(ProposalCodes.NotSubmitter, "Only a proposal your own token submitted can be deleted.", null));
        var deleted = await store.DeleteAsync(command.Id, command.Version, ct);
        if (deleted.IsSuccess)
            await notifier.ResolveAsync(ProposalAccess.NoticeKey(command.Id), ct);
        return deleted;
    }
}

[RequestHandler<ApplyDirectCommand, DirectWrite>]
public sealed class ApplyDirectHandler(ProposalHandlers handlers, IProposalStore store, IUnitOfWork unitOfWork) : IRequestHandler<ApplyDirectCommand, DirectWrite>
{
    public async ValueTask<Result<DirectWrite>> HandleAsync(ApplyDirectCommand command, CancellationToken ct = default)
    {
        if (handlers.Find(command.Kind) is not { } handler)
            return Result.Failure<DirectWrite>(new Failure(ProposalCodes.KindUnknown, $"'{command.Kind}' is not a proposal kind.", null));
        if (ProposalAccess.Payload(command.Payload, "payload").TryGetFailure(out var notObject))
            return Result.Failure<DirectWrite>(notObject!);
        if (ProposalAccess.Target(handler, command.ItemId).TryGetFailure(out var noTarget))
            return Result.Failure<DirectWrite>(noTarget!);
        // #384: a consent is never written directly.
        if (ProposalAccess.ByConsent(handler.Kind))
            return Result.Failure<DirectWrite>(new Failure(ProposalCodes.KindUnknown, $"'{command.Kind}' is only proposed.", null));

        // Every early return skips the commit and so rolls back whatever the application wrote: never commit after a refusal.
        await using var transaction = await unitOfWork.BeginAsync(ct);
        var check = await handler.ValidateAsync(command.ItemId ?? default, command.Payload, edited: false, ct);
        if (!check.TryGetValue(out var valid))
            return Result.Failure<DirectWrite>(check.TryGetFailure(out var refused) ? refused! : throw new InvalidOperationException());
        if (valid!.Conforme is { } conforme)
            return Result.Success(new DirectWrite("conforme", [], [], conforme));
        var applied = await handler.ApplyAsync(command.ItemId ?? default, valid.Payload, ct);
        if (!applied.TryGetValue(out var refs))
            return Result.Failure<DirectWrite>(applied.TryGetFailure(out var failed) ? failed! : throw new InvalidOperationException());
        if (command.DocumentId is { } document)
            await store.StampAsync(document, refs!, ct);
        await transaction.CommitAsync(ct);
        return Result.Success(new DirectWrite("applied", refs!,
            valid.Warnings.Where(w => w.Code == ProposalCodes.AlreadyRecorded).ToList(), null, valid.Summary));
    }
}
