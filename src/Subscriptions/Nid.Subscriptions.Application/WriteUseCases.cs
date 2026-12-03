using Nid.Core.Contracts;
using Nid.Platform.Contracts;
using Nid.Subscriptions.Application.Catalog;
using Nid.Subscriptions.Contracts;
using Nid.Subscriptions.Domain;
using NodaTime;
using UnambitiousFx.Functional;
using UnambitiousFx.Functional.Failures;
using UnambitiousFx.Synapse.Abstractions;

namespace Nid.Subscriptions.Application;

// Create / OpenPhase / AddPurchase were started early (Task 4): its own acceptance test reaches through the
// real HTTP API to create subscriptions, open phases and record purchases (see NidApp.NewSubscriptionAsync /
// NewMonthlyAsync / NewSpotifyGoldenCaseAsync / NewSharedBundleAsync in
// tests/Nid.Subscriptions.IntegrationTests/NidApp.cs), so that slice of writing could not be deferred.
// EditSubscriptionCommand, ClosePhaseCommand and DeletePurchaseCommand complete the write side (Task 5).

public sealed record CreateSubscriptionCommand(
    string DisplayName,
    Visibility Visibility,
    IReadOnlyList<OwnerShare> Owners,
    string? ProviderKey,
    bool AutoRenew,
    IReadOnlyList<PersonId> Users,
    string? Note,
    IReadOnlyList<BillingPhase>? Phases = null,
    IReadOnlyList<PurchaseDraft>? Purchases = null,
    ShareLevel ShareLevel = ShareLevel.View,
    ItemId? AssetId = null) : ICommand<ItemId>, ICreatesItem, ITransactional;

public sealed record EditSubscriptionCommand(
    ItemId ItemId, bool? AutoRenew, LocalDate? CancelledAt, bool ClearCancelledAt, string? Note,
    string? ProviderKey = null, bool ClearProviderKey = false, ContractTermsChange? Terms = null, string? DisplayName = null)
    : ICommand<ItemId>, IItemScoped, ITransactional
{
    public AccessKind Access => AccessKind.Write;
}

public sealed record OpenPhaseCommand(ItemId ItemId, BillingPhase Phase) : ICommand<BillingPhaseId>, IItemScoped, ITransactional
{
    public AccessKind Access => AccessKind.Write;
}

public sealed record ClosePhaseCommand(ItemId ItemId, BillingPhaseId PhaseId, LocalDate EndsOn)
    : ICommand<BillingPhaseId>, IItemScoped, ITransactional
{
    public AccessKind Access => AccessKind.Write;
}

public sealed record AddPurchaseCommand(ItemId ItemId, PurchaseDraft Purchase) : ICommand<PurchaseId>, IItemScoped
{
    public AccessKind Access => AccessKind.Write;
}

public sealed record DeletePurchaseCommand(ItemId ItemId, PurchaseId PurchaseId) : ICommand<PurchaseId>, IItemScoped
{
    public AccessKind Access => AccessKind.Write;
}

/// <summary>#24: the rule of an envelope's or a source's name, 1 to 100 characters, not only whitespace; stored as sent.</summary>
public static class SubscriptionName
{
    public const int Max = 100;

    public static Failure? Refusal(string? name)
        => name is null || name.Trim().Length is < 1 or > Max
            ? FieldErrors.At(new Failure("subscriptions.invalid_name", $"A name is 1 to {Max} characters, and not only whitespace.", null), "displayName")
            : null;
}

[RequestHandler<CreateSubscriptionCommand, ItemId>]
public sealed class CreateSubscriptionHandler(
    IItemRegistry items, ISubscriptionStore store, ProviderAccess providers, IAccessPolicy policy,
    IActorAccessor actor, AssetLinks assetLinks)
    : IRequestHandler<CreateSubscriptionCommand, ItemId>
{
    public async ValueTask<Result<ItemId>> HandleAsync(CreateSubscriptionCommand command, CancellationToken ct = default)
    {
        if (SubscriptionName.Refusal(command.DisplayName) is { } badName)
            return Result.Failure<ItemId>(badName);

        var phases = command.Phases ?? [];
        var drafts = command.Purchases ?? [];

        // Design §5: the key names a provider the actor can see and that is not archived. Checked before anything is
        // written, so a refused key leaves no Core item behind.
        if (command.ProviderKey is { } key
            && (await providers.EnsureLinkableAsync(actor.Current?.PersonId, key, ct)).TryGetFailure(out var unknown))
            return Result.Failure<ItemId>(FieldErrors.At(unknown!, "providerKey"));

        // #648: the asset it relates to, checked before anything is written.
        if (command.AssetId is { } asset && await assetLinks.RefusalAsync(asset, ct) is { } badAsset)
            return Result.Failure<ItemId>(badAsset);

        // 1E2b1 design §3.1 step 2: every other subscription a grant names, before anything is written.
        for (var i = 0; i < drafts.Count; i++)
            if (await GrantTargets.RefusedAsync(policy, actor.Current!, drafts[i], null, $"purchases[{i}]", ct) is { } refused)
                return Result.Failure<ItemId>(refused);

        // The Core item and the subscription rows are two contexts: one transaction, or an orphan item when a later
        // write fails. A failure rolls everything back.

        var created = await items.CreateAsync(
            new NewItem("subscriptions", "subscription", command.DisplayName, command.Visibility, null, command.Owners, command.ShareLevel), ct);
        if (!created.TryGetValue(out var id))
            return created.TryGetFailure(out var refusedOwners) ? Result.Failure<ItemId>(FieldErrors.At(refusedOwners!, "owners")) : created;

        var stored = await store.CreateAsync(
            id, new NewSubscription(command.ProviderKey, command.AutoRenew, command.Users, command.Note, AssetId: command.AssetId), ct);
        if (stored.TryGetFailure(out var failure))
            return Result.Failure<ItemId>(failure!);

        var purchases = drafts.Select(d => d.ToPurchase(id)).ToList();
        for (var i = 0; i < purchases.Count; i++)
            if (PurchaseRules.Unanchored(id, purchases[i], $"purchases[{i}]") is { } unanchored)
                return Result.Failure<ItemId>(unanchored);
        if (phases.Count > 0 || purchases.Count > 0)
        {
            // The engine's rules on the whole new subscription, before any of it is written; each refusal located.
            var from = phases.Select(p => p.StartsOn).Concat(purchases.Select(p => p.Date)).Min();
            var input = new SubscriptionInput(new SubscriptionHeader(id, command.AutoRenew, null), phases, purchases);
            if (SubscriptionTimeline.Build(input, from, from).TryGetFailure(out var broken))
                return Result.Failure<ItemId>(Locate(broken!, phases, purchases));
        }

        foreach (var phase in phases)
            if ((await store.AddPhaseAsync(id, phase, RowOrigin.None, ct)).TryGetFailure(out var notAdded))
                return Result.Failure<ItemId>(notAdded!);
        for (var i = 0; i < purchases.Count; i++)
            if ((await store.AddPurchaseAsync(purchases[i], new RowOrigin(Note: drafts[i].Note), ct)).TryGetFailure(out var notBought))
                return Result.Failure<ItemId>(notBought!);

        return Result.Success(id);
    }

    /// <summary>An engine refusal names a phase or a purchase by id: its path is that entry's in the request.</summary>
    private static Failure Locate(Failure failure, IReadOnlyList<BillingPhase> phases, IReadOnlyList<Purchase> purchases)
    {
        var reference = failure.Metadata is { } metadata && metadata.TryGetValue("reference", out var r) ? r as string : null;
        for (var i = 0; i < phases.Count; i++)
            if (phases[i].Id.ToString() == reference)
                return FieldErrors.At(failure, PhasePaths.Of(failure.Code, $"phases[{i}]"));
        for (var i = 0; i < purchases.Count; i++)
            if (purchases[i].Id.ToString() == reference)
                return PurchasePaths.Locate(failure, $"purchases[{i}]");
        return failure;
    }
}

[RequestHandler<EditSubscriptionCommand, ItemId>]
public sealed class EditSubscriptionHandler(
    IItemRegistry items, ISubscriptionStore store, ProviderAccess providers, IActorAccessor actor)
    : IRequestHandler<EditSubscriptionCommand, ItemId>
{
    public async ValueTask<Result<ItemId>> HandleAsync(EditSubscriptionCommand command, CancellationToken ct = default)
    {
        if (command.DisplayName is not null && SubscriptionName.Refusal(command.DisplayName) is { } badName)
            return Result.Failure<ItemId>(badName);

        if (command.ProviderKey is { } key && !command.ClearProviderKey)
        {
            // Keeping the provider it already has is not a new link, even an archived one (design §5).
            var current = (await store.ProviderKeysAsync([command.ItemId], ct)).GetValueOrDefault(command.ItemId);
            if (current != key && (await providers.EnsureLinkableAsync(actor.Current?.PersonId, key, ct)).TryGetFailure(out var unknown))
                return Result.Failure<ItemId>(unknown!);
        }

        // The Core item and the subscription row are two contexts: one transaction, both or neither.
        if (command.DisplayName is { } renamed && await items.FindAsync(command.ItemId, ct) is { } item
            && (await OwnershipEdit.ReplaceAsync(items, item, renamed, OwnershipEdit.Of(item, null, null, null), ct)).TryGetFailure(out var notRenamed))
            return Result.Failure<ItemId>(notRenamed!);

        var result = await store.EditAsync(command.ItemId, new SubscriptionEdit(
            command.AutoRenew, command.CancelledAt, command.ClearCancelledAt, command.Note, command.ProviderKey, command.ClearProviderKey,
            command.Terms), ct);
        if (result.TryGetFailure(out var failure))
            return Result.Failure<ItemId>(failure!);
        return Result.Success(command.ItemId);
    }
}

[RequestHandler<OpenPhaseCommand, BillingPhaseId>]
public sealed class OpenPhaseHandler(ISubscriptionStore store) : IRequestHandler<OpenPhaseCommand, BillingPhaseId>
{
    public async ValueTask<Result<BillingPhaseId>> HandleAsync(OpenPhaseCommand command, CancellationToken ct = default)
    {
        // #628: a phase the timeline cannot hold would hide the whole subscription once written, so the engine checks it first.
        await store.LockAsync(command.ItemId, ct);
        var input = await store.LoadAsync(command.ItemId, ct);
        if (input is null)
            return Result.Failure<BillingPhaseId>(new NotFoundFailure("subscription", command.ItemId.ToString()));
        var after = input with { Phases = [.. input.Phases, command.Phase] };
        if (PhaseTimeline.Refusal(after, command.Phase.StartsOn) is { } refused)
            return Result.Failure<BillingPhaseId>(refused);
        return await store.AddPhaseAsync(command.ItemId, command.Phase, RowOrigin.None, ct);
    }
}

/// <summary>#628: the engine's refusal of a subscription's phases after a write, at the phase field it names.</summary>
internal static class PhaseTimeline
{
    public static Failure? Refusal(SubscriptionInput after, LocalDate on, string? field = null)
        => SubscriptionTimeline.Build(after, on, on).TryGetFailure(out var refused)
            ? FieldErrors.At(refused!, field ?? PhasePaths.Field(refused!.Code) ?? "startsOn")
            : null;
}

[RequestHandler<ClosePhaseCommand, BillingPhaseId>]
public sealed class ClosePhaseHandler(ISubscriptionStore store) : IRequestHandler<ClosePhaseCommand, BillingPhaseId>
{
    public async ValueTask<Result<BillingPhaseId>> HandleAsync(ClosePhaseCommand command, CancellationToken ct = default)
    {
        // #628: a later end can overlap the next phase. Refused only when the end breaks a timeline that held, so a repair still goes through.
        await store.LockAsync(command.ItemId, ct);
        if (await store.LoadAsync(command.ItemId, ct) is { } input && input.Phases.Any(p => p.Id == command.PhaseId)
            && SubscriptionTimeline.Build(input, command.EndsOn, command.EndsOn).IsSuccess
            && PhaseTimeline.Refusal(
                input with { Phases = input.Phases.Select(p => p.Id == command.PhaseId ? p with { EndsOn = command.EndsOn } : p).ToList() },
                command.EndsOn, "endsOn") is { } refused)
            return Result.Failure<BillingPhaseId>(refused);

        var result = await store.ClosePhaseAsync(command.ItemId, command.PhaseId, command.EndsOn, null, ct);
        return result.TryGetFailure(out var failure) ? Result.Failure<BillingPhaseId>(failure!) : Result.Success(command.PhaseId);
    }
}

[RequestHandler<AddPurchaseCommand, PurchaseId>]
public sealed class AddPurchaseHandler(ISubscriptionStore store, IAccessPolicy policy, IActorAccessor actor)
    : IRequestHandler<AddPurchaseCommand, PurchaseId>
{
    public async ValueTask<Result<PurchaseId>> HandleAsync(AddPurchaseCommand command, CancellationToken ct = default)
    {
        // The route's item is the only one the item access check saw; the grants may name any other (1E2b1 design §3.2).
        if (await GrantTargets.RefusedAsync(policy, actor.Current!, command.Purchase, command.ItemId, "", ct) is { } refused)
            return Result.Failure<PurchaseId>(refused);

        var purchase = command.Purchase.ToPurchase(command.ItemId);
        if (PurchaseRules.Check(command.ItemId, purchase, "") is { } broken)
            return Result.Failure<PurchaseId>(broken);

        return await store.AddPurchaseAsync(purchase, new RowOrigin(Note: command.Purchase.Note), ct);
    }
}

[RequestHandler<DeletePurchaseCommand, PurchaseId>]
public sealed class DeletePurchaseHandler(ISubscriptionStore store, IAccessPolicy policy, IActorAccessor actor)
    : IRequestHandler<DeletePurchaseCommand, PurchaseId>
{
    public async ValueTask<Result<PurchaseId>> HandleAsync(DeletePurchaseCommand command, CancellationToken ct = default)
    {
        // Removing the purchase cascades into every grant it carries, including grants to items the actor
        // cannot even read: the whole cascade is checked before any of it happens.
        var guard = await ItemWriteGuard.EnsureWritableAsync(
            policy, actor.Current!, await store.GrantedItemsAsync(command.PurchaseId, ct),
            _ => new NotFoundFailure("purchase", command.PurchaseId.ToString()), ct);
        if (guard.TryGetFailure(out var refused))
            return Result.Failure<PurchaseId>(refused!);

        var result = await store.DeletePurchaseAsync(command.ItemId, command.PurchaseId, ct);
        return result.TryGetFailure(out var failure) ? Result.Failure<PurchaseId>(failure!) : Result.Success(command.PurchaseId);
    }
}

/// <summary>
/// A purchase's grants are the only place in this module where one write touches a second item: the route
/// names one subscription, the grants may name any other. the item access check (<c>ItemAccessPolicy</c>) checks the route and
/// nothing else, so the items the payload names — and the ones a delete would cascade into — are checked
/// here, at the handler boundary, before the store is asked to write anything. The check is the same
/// <see cref="IAccessPolicy"/> the pipeline uses, so <c>authorization.md</c> §5's <c>Writers</c> stays the
/// single source of truth. Its refusal is always reported as <em>not found</em>, never as forbidden: §6 does
/// not disclose the existence of an item, and a 403 on a second item the actor never named would.
/// </summary>
internal static class ItemWriteGuard
{
    public static async Task<Result> EnsureWritableAsync(
        IAccessPolicy policy,
        Actor actor,
        IEnumerable<ItemId> items,
        Func<ItemId, Failure> refusal,
        CancellationToken ct)
    {
        // A system actor is not bound to a person and so has no rights to check, exactly as
        // the item access check treats it; it never reaches here from an HTTP request.
        if (actor.PersonId is not { } person)
            return Result.Success();

        foreach (var item in items.Distinct())
        {
            var check = await policy.CheckAsync(person, item, AccessKind.Write, ct);
            if (check.TryGetFailure(out _))
                return Result.Failure(refusal(item));
        }

        return Result.Success();
    }
}

public sealed record ChangePriceCommand(
    ItemId ItemId, LocalDate StartsOn, Money Price, Core.Contracts.Duration? Every, Core.Contracts.Duration? Covers, int? MaxCycles, Payer? Payer)
    : ICommand<BillingPhaseId>, IItemScoped, ITransactional
{
    public AccessKind Access => AccessKind.Write;
}

/// <summary>
/// 1E2a design §2.3: the phase open on <see cref="ChangePriceCommand.StartsOn"/> ends there and the next one starts there,
/// in one transaction; what the change leaves out is taken from the phase it replaces.
/// </summary>
[RequestHandler<ChangePriceCommand, BillingPhaseId>]
public sealed class ChangePriceHandler(ISubscriptionStore store) : IRequestHandler<ChangePriceCommand, BillingPhaseId>
{
    /// <summary>
    /// The phase open on <paramref name="on"/> with the cycles it charged before then (null without a limit); none when no phase
    /// covers the date or the phase charged all its cycles. A cycle limit is shared out, never dropped (final review): the closed
    /// phase keeps the cycles it charged before the change, the new one the rest.
    /// </summary>
    public static (BillingPhase Open, int? Spent)? OpenPhase(SubscriptionInput input, LocalDate on)
    {
        var open = input.Phases.FirstOrDefault(p => p.StartsOn <= on && (p.EndsOn is null || p.EndsOn > on));
        if (open is null)
            return null;
        int? spent = null;
        if (open.MaxCycles is { } limit)
        {
            var before = SubscriptionTimeline.Build(input, on, on);
            spent = before.TryGetValue(out var walked)
                ? walked!.Charges.Count(c => c.Origin is ChargeOrigin.FromPhase f && f.PhaseId == open.Id && c.Date < on)
                : 0;
            if (spent >= limit)
                return null;
        }
        return (open, spent);
    }

    public async ValueTask<Result<BillingPhaseId>> HandleAsync(ChangePriceCommand command, CancellationToken ct = default)
    {
        // #628: two changes at once would both close the same phase and leave two open ones.
        await store.LockAsync(command.ItemId, ct);
        var input = await store.LoadAsync(command.ItemId, ct);
        if (input is null)
            return Result.Failure<BillingPhaseId>(new NotFoundFailure("subscription", command.ItemId.ToString()));

        if (OpenPhase(input, command.StartsOn) is not { } found)
            return Refuse("subscriptions.no_open_phase", "No phase is open on this date: add a phase instead.");
        var (open, spent) = found;
        if (command.StartsOn <= open.StartsOn)
            return Refuse("subscriptions.phase_range", "A price change starts after the phase it replaces.");

        var every = command.Every ?? open.Every;
        var next = new BillingPhase(
            BillingPhaseId.New(), command.StartsOn, open.EndsOn, command.Price, every,
            command.Covers ?? (command.Every is null ? open.Covers : null),
            command.MaxCycles ?? (open.MaxCycles - spent), command.Payer ?? open.Payer);

        var after = input with { Phases = input.Phases.Select(p => p.Id == open.Id ? p with { EndsOn = command.StartsOn, MaxCycles = spent is 0 ? null : spent ?? p.MaxCycles } : p).Append(next).ToList() };
        // The change's own fields: an overlap or anything about the phase as a whole is its start date.
        if (PhaseTimeline.Refusal(after, command.StartsOn) is { } refused)
            return Result.Failure<BillingPhaseId>(refused);

        var closed = await store.ClosePhaseAsync(command.ItemId, open.Id, command.StartsOn, spent, ct);
        if (closed.TryGetFailure(out var notClosed))
            return Result.Failure<BillingPhaseId>(notClosed!);
        var added = await store.AddPhaseAsync(command.ItemId, next, RowOrigin.None, ct);
        if (added.TryGetFailure(out var notAdded))
            return Result.Failure<BillingPhaseId>(notAdded!);
        return Result.Success(next.Id);

        static Result<BillingPhaseId> Refuse(string code, string message)
            => Result.Failure<BillingPhaseId>(FieldErrors.At(new Failure(code, message, null), "startsOn"));
    }
}

/// <summary>#896: undoes a price change, the subscription's last phase when it starts the day the previous one ends.</summary>
public sealed record UndoPriceChangeCommand(ItemId ItemId, BillingPhaseId PhaseId) : ICommand<BillingPhaseId>, IItemScoped, ITransactional
{
    public AccessKind Access => AccessKind.Write;
}

/// <summary>
/// #896: the undone phase is deleted and the previous one runs again until its end. A cycle limit a price change split goes back
/// to the previous phase (both capped: their sum; the previous one uncapped because it charged nothing before: the undone one's).
/// </summary>
[RequestHandler<UndoPriceChangeCommand, BillingPhaseId>]
public sealed class UndoPriceChangeHandler(ISubscriptionStore store) : IRequestHandler<UndoPriceChangeCommand, BillingPhaseId>
{
    public async ValueTask<Result<BillingPhaseId>> HandleAsync(UndoPriceChangeCommand command, CancellationToken ct = default)
    {
        await store.LockAsync(command.ItemId, ct);
        var input = await store.LoadAsync(command.ItemId, ct);
        if (input is null)
            return Result.Failure<BillingPhaseId>(new NotFoundFailure("subscription", command.ItemId.ToString()));
        if (input.Phases.FirstOrDefault(p => p.Id == command.PhaseId) is not { } undone)
            return Result.Failure<BillingPhaseId>(new NotFoundFailure("phase", command.PhaseId.ToString()));

        var previous = input.Phases.FirstOrDefault(p => p.EndsOn == undone.StartsOn);
        if (previous is null || input.Phases.Any(p => p.StartsOn > undone.StartsOn))
            return Result.Failure<BillingPhaseId>(new Failure("subscriptions.undo_refused",
                "Only the last phase is undone, when it starts the day the previous one ends.", null));

        var restored = previous with
        {
            EndsOn = undone.EndsOn,
            MaxCycles = undone.MaxCycles is null ? null : previous.MaxCycles + undone.MaxCycles ?? undone.MaxCycles,
        };
        return await store.UndoPhaseAsync(command.ItemId, undone.Id, restored, ct) is var result && result.TryGetFailure(out var failure)
            ? Result.Failure<BillingPhaseId>(failure!)
            : Result.Success(previous.Id);
    }
}

/// <summary>#23: a subscription created by mistake, deleted with its phases, insurance and grants. <paramref name="Version"/>: the one the preview read.</summary>
public sealed record DeleteSubscriptionCommand(ItemId ItemId, uint Version) : ICommand<ItemId>, IItemScoped, IConfirmedInBrowser
{
    public AccessKind Access => AccessKind.Write;
}

/// <summary>#23: what deleting a subscription removes, read before the delete.</summary>
public sealed record SubscriptionDeletionQuery(ItemId ItemId) : IQuery<ItemDeletionPreview>, IItemScoped
{
    public AccessKind Access => AccessKind.Write;
}

[RequestHandler<DeleteSubscriptionCommand, ItemId>]
public sealed class DeleteSubscriptionHandler(IItemDeletions deletions) : IRequestHandler<DeleteSubscriptionCommand, ItemId>
{
    public async ValueTask<Result<ItemId>> HandleAsync(DeleteSubscriptionCommand command, CancellationToken ct = default)
        => (await deletions.DeleteAsync(command.ItemId, "subscriptions", "subscription", command.Version, ct)).Map(() => command.ItemId);
}

[RequestHandler<SubscriptionDeletionQuery, ItemDeletionPreview>]
public sealed class SubscriptionDeletionHandler(IItemDeletions deletions) : IRequestHandler<SubscriptionDeletionQuery, ItemDeletionPreview>
{
    public async ValueTask<Result<ItemDeletionPreview>> HandleAsync(SubscriptionDeletionQuery query, CancellationToken ct = default)
        => await deletions.PreviewAsync(query.ItemId, "subscriptions", "subscription", ct);
}
