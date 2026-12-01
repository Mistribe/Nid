using Nid.Core.Contracts;
using Nid.Platform.Contracts;
using Nid.RealEstate.Contracts;
using UnambitiousFx.Functional;
using UnambitiousFx.Synapse.Abstractions;

namespace Nid.RealEstate.Application.Dvf;

/// <summary>#11: « Recalculer »: submits today's suggestion as a proposal; <c>Created</c> is false when the same one was already pending.</summary>
public sealed record SuggestPropertyValuationCommand(ItemId ItemId) : ICommand<DvfSuggested>, IItemScoped
{
    public AccessKind Access => AccessKind.Write;
}

[RequestHandler<SuggestPropertyValuationCommand, DvfSuggested>]
public sealed class SuggestPropertyValuationHandler(IPropertyStore properties, IItemRegistry items, DvfSuggestions suggestions)
    : IRequestHandler<SuggestPropertyValuationCommand, DvfSuggested>
{
    public async ValueTask<Result<DvfSuggested>> HandleAsync(SuggestPropertyValuationCommand command, CancellationToken ct = default)
    {
        var loaded = await PropertyCheck.LoadAsync(properties, items, command.ItemId, ct);
        if (loaded.TryGetFailure(out var failure))
            return Result.Failure<DvfSuggested>(failure!);
        var proposed = await suggestions.ProposeAsync(command.ItemId, ct);
        if (!proposed.TryGetValue(out var created))
            return Result.Failure<DvfSuggested>(proposed.TryGetFailure(out var refusal) ? refusal! : throw new InvalidOperationException());
        return Result.Success(new DvfSuggested(created));
    }
}
