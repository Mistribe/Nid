using Microsoft.Extensions.Logging;
using Nid.Core.Contracts;
using Nid.Platform;
using Nid.Platform.Contracts;
using UnambitiousFx.Functional;
using UnambitiousFx.Synapse.Abstractions;
using Nid.TestSupport;

namespace Nid.Host.IntegrationTests;

public class OutputGuardTests
{
    private sealed record LeakyResponse(IReadOnlyList<ItemId> Items) : IExposesItems
    {
        public IEnumerable<ItemId> ExposedItems() => Items;
    }

    private sealed record HarmlessResponse(string Text);

    private sealed record AnyQuery : IQuery<LeakyResponse>;

    private sealed record AnyCommand : ICommand<LeakyResponse>;

    private sealed record HarmlessQuery : IQuery<HarmlessResponse>;

    private sealed class FixedVisibleItems(params ItemId[] visible) : IVisibleItems
    {
        Task<IReadOnlySet<ItemId>> IVisibleItems.ForAsync(PersonId actor, VisibilityScope scope, CancellationToken ct)
            => ForAsync(actor, scope, includeArchived: false, ct);

        public Task<IReadOnlySet<ItemId>> ForAsync(PersonId actor, VisibilityScope scope, bool includeArchived, CancellationToken ct)
            => Task.FromResult<IReadOnlySet<ItemId>>(visible.ToHashSet());
    }

    private sealed class Accessor(PersonId person) : IActorAccessor
    {
        public Actor? Current { get; set; } = Actor.Browser(person);
    }

    private sealed class SystemAccessor : IActorAccessor
    {
        public Actor? Current { get; set; } = Actor.System;
    }

    private sealed class ThrowingVisibleItems : IVisibleItems
    {
        Task<IReadOnlySet<ItemId>> IVisibleItems.ForAsync(PersonId actor, VisibilityScope scope, CancellationToken ct)
            => ForAsync(actor, scope, includeArchived: false, ct);

        public Task<IReadOnlySet<ItemId>> ForAsync(PersonId actor, VisibilityScope scope, bool includeArchived, CancellationToken ct)
            => throw new InvalidOperationException("the database is unreachable");
    }

    /// <summary>What the database driver does when the client drops the request.</summary>
    private sealed class CancelledVisibleItems : IVisibleItems
    {
        Task<IReadOnlySet<ItemId>> IVisibleItems.ForAsync(PersonId actor, VisibilityScope scope, CancellationToken ct)
            => ForAsync(actor, scope, includeArchived: false, ct);

        public Task<IReadOnlySet<ItemId>> ForAsync(PersonId actor, VisibilityScope scope, bool includeArchived, CancellationToken ct)
            => Task.FromCanceled<IReadOnlySet<ItemId>>(ct);
    }

    [Fact]
    public async Task A_response_exposing_an_invisible_item_is_refused_and_carries_no_data()
    {
        var visible = new ItemId(Guid.CreateVersion7());
        var leaked = new ItemId(Guid.CreateVersion7());
        var guard = new OutputGuardBehavior<AnyQuery, LeakyResponse>(
            new Accessor(new PersonId(Guid.CreateVersion7())), new FixedVisibleItems(visible), Registry.Holding(everything: true), NullViolations.Instance);

        var result = await guard.HandleAsync(new AnyQuery(),
            (_, _) => ValueTask.FromResult(Result.Success(new LeakyResponse([visible, leaked]))), TestContext.Current.CancellationToken);

        Assert.True(result.IsFailure);
        Assert.Equal("core.access_violation", result.FailureCode());
        Assert.False(result.TryGetValue(out _));
    }

    private static (OutputGuardBehavior<TRequest, LeakyResponse> Guard, RecordingViolations Recorder) GuardOver<TRequest>(IItemRegistry items, params ItemId[] visible)
        where TRequest : IRequest<LeakyResponse>
    {
        var recorder = new RecordingViolations();
        return (new OutputGuardBehavior<TRequest, LeakyResponse>(new Accessor(new PersonId(Guid.CreateVersion7())), new FixedVisibleItems(visible), items, recorder), recorder);
    }

    /// <summary>The handler's successive answers, the last one repeated.</summary>
    private static RequestHandlerDelegate<TRequest, LeakyResponse> Answers<TRequest>(params LeakyResponse[] answers) where TRequest : IRequest<LeakyResponse>
    {
        var read = 0;
        return (_, _) => ValueTask.FromResult(Result.Success(answers[Math.Min(read++, answers.Length - 1)]));
    }

    [Fact]
    public async Task An_item_deleted_during_a_read_has_it_read_again_without_an_alert()
    {
        var (visible, deleted) = (new ItemId(Guid.CreateVersion7()), new ItemId(Guid.CreateVersion7()));
        var (guard, recorder) = GuardOver<AnyQuery>(Registry.Holding(everything: false, visible), visible);

        var result = await guard.HandleAsync(new AnyQuery(), Answers<AnyQuery>(new([visible, deleted]), new([visible])), TestContext.Current.CancellationToken);

        Assert.Equal([visible], result.Ok().Items);
        Assert.Empty(recorder.Recorded);
    }

    [Fact]
    public async Task An_item_that_still_exists_is_refused_even_beside_a_deleted_one()
    {
        var (hidden, deleted) = (new ItemId(Guid.CreateVersion7()), new ItemId(Guid.CreateVersion7()));
        var (guard, recorder) = GuardOver<AnyQuery>(Registry.Holding(everything: false, hidden));

        var result = await guard.HandleAsync(new AnyQuery(), Answers<AnyQuery>(new([hidden, deleted]), new([])), TestContext.Current.CancellationToken);

        Assert.Equal("core.access_violation", result.FailureCode());
        Assert.Single(recorder.Recorded);
    }

    [Fact]
    public async Task The_second_read_is_checked_like_the_first()
    {
        var (hidden, deleted) = (new ItemId(Guid.CreateVersion7()), new ItemId(Guid.CreateVersion7()));
        var (guard, recorder) = GuardOver<AnyQuery>(Registry.Holding(everything: false, hidden));

        var result = await guard.HandleAsync(new AnyQuery(), Answers<AnyQuery>(new([deleted]), new([hidden])), TestContext.Current.CancellationToken);

        Assert.Equal("core.access_violation", result.FailureCode());
        Assert.Single(recorder.Recorded);
    }

    [Fact]
    public async Task A_read_that_keeps_exposing_an_unknown_item_ends_refused()
    {
        var (guard, recorder) = GuardOver<AnyQuery>(Registry.Holding(everything: false));

        var result = await guard.HandleAsync(new AnyQuery(), Answers<AnyQuery>(new LeakyResponse([new ItemId(Guid.CreateVersion7())])), TestContext.Current.CancellationToken);

        Assert.Equal("core.access_violation", result.FailureCode());
        Assert.Single(recorder.Recorded);
    }

    [Fact]
    public async Task A_command_is_never_run_twice()
    {
        var (guard, recorder) = GuardOver<AnyCommand>(Registry.Holding(everything: false));

        var result = await guard.HandleAsync(new AnyCommand(), Answers<AnyCommand>(new([new ItemId(Guid.CreateVersion7())]), new([])), TestContext.Current.CancellationToken);

        Assert.Equal("core.access_violation", result.FailureCode());
        Assert.Single(recorder.Recorded);
    }

    [Fact]
    public async Task A_response_within_the_visible_set_passes_untouched()
    {
        var visible = new ItemId(Guid.CreateVersion7());
        var guard = new OutputGuardBehavior<AnyQuery, LeakyResponse>(
            new Accessor(new PersonId(Guid.CreateVersion7())), new FixedVisibleItems(visible), Registry.Holding(everything: true), NullViolations.Instance);

        var result = await guard.HandleAsync(new AnyQuery(),
            (_, _) => ValueTask.FromResult(Result.Success(new LeakyResponse([visible]))), TestContext.Current.CancellationToken);

        Assert.Equal([visible], result.Ok().Items);
    }

    [Fact]
    public async Task A_response_exposing_no_items_is_not_inspected()
    {
        var guard = new OutputGuardBehavior<HarmlessQuery, HarmlessResponse>(
            new Accessor(new PersonId(Guid.CreateVersion7())), new ThrowingVisibleItems(), Registry.Holding(everything: true), NullViolations.Instance);

        var result = await guard.HandleAsync(new HarmlessQuery(),
            (_, _) => ValueTask.FromResult(Result.Success(new HarmlessResponse("nothing item-scoped"))), TestContext.Current.CancellationToken);

        Assert.Equal("nothing item-scoped", result.Ok().Text);
    }

    [Fact]
    public async Task The_guard_fails_closed_when_it_cannot_determine_what_is_visible()
    {
        var guard = new OutputGuardBehavior<AnyQuery, LeakyResponse>(
            new Accessor(new PersonId(Guid.CreateVersion7())), new ThrowingVisibleItems(), Registry.Holding(everything: true), NullViolations.Instance);

        var result = await guard.HandleAsync(new AnyQuery(),
            (_, _) => ValueTask.FromResult(Result.Success(new LeakyResponse([new ItemId(Guid.CreateVersion7())]))), TestContext.Current.CancellationToken);

        // An exception inside the guard is a refusal, never a pass.
        Assert.Equal("core.access_violation", result.FailureCode());
    }

    [Fact]
    public async Task A_violation_is_recorded()
    {
        var recorder = new RecordingViolations();
        var guard = new OutputGuardBehavior<AnyQuery, LeakyResponse>(
            new Accessor(new PersonId(Guid.CreateVersion7())), new FixedVisibleItems(), Registry.Holding(everything: true), recorder);

        await guard.HandleAsync(new AnyQuery(),
            (_, _) => ValueTask.FromResult(Result.Success(new LeakyResponse([new ItemId(Guid.CreateVersion7())]))), TestContext.Current.CancellationToken);

        Assert.Equal(AccessViolationReasons.OutsideVisibleSet, Assert.Single(recorder.Recorded).Reason);
    }

    [Fact]
    public async Task A_refusal_without_an_actor_says_so()
    {
        var recorder = new RecordingViolations();
        var guard = new OutputGuardBehavior<AnyQuery, LeakyResponse>(new SystemAccessor(), new FixedVisibleItems(), Registry.Holding(everything: true), recorder);

        await guard.HandleAsync(new AnyQuery(),
            (_, _) => ValueTask.FromResult(Result.Success(new LeakyResponse([new ItemId(Guid.CreateVersion7())]))), TestContext.Current.CancellationToken);

        Assert.Equal(AccessViolationReasons.NoActor, Assert.Single(recorder.Recorded).Reason);
    }

    [Fact]
    public async Task A_failed_lookup_says_so_and_keeps_its_exception()
    {
        var recorder = new RecordingViolations();
        var guard = new OutputGuardBehavior<AnyQuery, LeakyResponse>(
            new Accessor(new PersonId(Guid.CreateVersion7())), new ThrowingVisibleItems(), Registry.Holding(everything: true), recorder);

        await guard.HandleAsync(new AnyQuery(),
            (_, _) => ValueTask.FromResult(Result.Success(new LeakyResponse([new ItemId(Guid.CreateVersion7())]))), TestContext.Current.CancellationToken);

        var cause = Assert.Single(recorder.Recorded);
        Assert.Equal(AccessViolationReasons.VisibilityLookupFailed, cause.Reason);
        Assert.IsType<InvalidOperationException>(cause.Error);
    }

    [Fact]
    public async Task A_cancelled_request_is_cancelled_not_recorded_as_a_violation()
    {
        var recorder = new RecordingViolations();
        var guard = new OutputGuardBehavior<AnyQuery, LeakyResponse>(
            new Accessor(new PersonId(Guid.CreateVersion7())), new CancelledVisibleItems(), Registry.Holding(everything: true), recorder);
        using var aborted = new CancellationTokenSource();
        await aborted.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await guard.HandleAsync(new AnyQuery(),
            (_, _) => ValueTask.FromResult(Result.Success(new LeakyResponse([new ItemId(Guid.CreateVersion7())]))), aborted.Token));

        Assert.Empty(recorder.Recorded);
    }

    [Fact]
    public async Task The_log_carries_the_reason_and_the_lookup_exception()
    {
        var logger = new CapturingLogger();
        var error = new TimeoutException();

        await new LoggingAccessViolations(logger).RecordAsync("ProbeQuery", default, [],
            new AccessViolationCause(AccessViolationReasons.VisibilityLookupFailed, error), TestContext.Current.CancellationToken);

        Assert.Same(error, Assert.Single(logger.Entries, e => e.Level == LogLevel.Error).Error);
        Assert.Contains(AccessViolationReasons.VisibilityLookupFailed, Assert.Single(logger.Entries, e => e.Level == LogLevel.Critical).Message);
    }

    [Fact]
    public async Task A_system_actor_response_exposing_an_item_is_refused_and_carries_no_data()
    {
        var guard = new OutputGuardBehavior<AnyQuery, LeakyResponse>(
            new SystemAccessor(), new ThrowingVisibleItems(), Registry.Holding(everything: true), NullViolations.Instance);

        var result = await guard.HandleAsync(new AnyQuery(),
            (_, _) => ValueTask.FromResult(Result.Success(new LeakyResponse([new ItemId(Guid.CreateVersion7())]))), TestContext.Current.CancellationToken);

        // A system actor has no PersonId and so no visible-item set to prove the response legitimate:
        // uncertainty is a refusal here too, never a silent pass.
        Assert.Equal("core.access_violation", result.FailureCode());
        Assert.False(result.TryGetValue(out _));
    }

    [Fact]
    public async Task A_system_actor_response_exposing_nothing_passes_untouched()
    {
        var guard = new OutputGuardBehavior<HarmlessQuery, HarmlessResponse>(
            new SystemAccessor(), new ThrowingVisibleItems(), Registry.Holding(everything: true), NullViolations.Instance);

        var result = await guard.HandleAsync(new HarmlessQuery(),
            (_, _) => ValueTask.FromResult(Result.Success(new HarmlessResponse("nothing item-scoped"))), TestContext.Current.CancellationToken);

        Assert.Equal("nothing item-scoped", result.Ok().Text);
    }

    /// <summary>The one registry read the guard makes: which ids still exist.</summary>
    public class Registry : System.Reflection.DispatchProxy
    {
        private Func<ItemId, bool> exists = _ => false;

        public static IItemRegistry Holding(bool everything, params ItemId[] items)
        {
            var registry = Create<IItemRegistry, Registry>();
            ((Registry)(object)registry).exists = id => everything || items.Contains(id);
            return registry;
        }

        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args)
            => method!.Name == nameof(IItemRegistry.FindManyAsync)
                ? Task.FromResult<IReadOnlyDictionary<ItemId, ItemAccess>>(((IReadOnlyCollection<ItemId>)args![0]!).Where(exists).ToDictionary(id => id, _ => (ItemAccess)null!))
                : throw new NotSupportedException(method.Name);
    }

    private sealed class RecordingViolations : IAccessViolations
    {
        public List<AccessViolationCause> Recorded { get; } = [];

        public ValueTask RecordAsync(string request, PersonId actor, IReadOnlyCollection<ItemId> leaked, AccessViolationCause cause, CancellationToken ct)
        {
            Recorded.Add(cause);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class CapturingLogger : ILogger<LoggingAccessViolations>
    {
        public List<(LogLevel Level, string Message, Exception? Error)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception), exception));
    }

    private sealed class NullViolations : IAccessViolations
    {
        public static NullViolations Instance { get; } = new();

        public ValueTask RecordAsync(string request, PersonId actor, IReadOnlyCollection<ItemId> leaked, AccessViolationCause cause, CancellationToken ct)
            => ValueTask.CompletedTask;
    }
}
