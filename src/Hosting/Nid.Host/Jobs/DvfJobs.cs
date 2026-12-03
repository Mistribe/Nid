using Nid.Platform.Contracts;
using Nid.RealEstate.Application.Dvf;
using Nid.RealEstate.Application;
using Nid.RealEstate.Contracts;
using Quartz;
using UnambitiousFx.Functional;
using UnambitiousFx.Functional.Failures;
using UnambitiousFx.Synapse.Abstractions;

namespace Nid.Host.Jobs;

public static class DvfJobs
{
    public static readonly JobKey WeeklyKey = new("dvf-weekly");
}

/// <summary>
/// Sends <see cref="CollectDvfCommand"/> as the system actor, like <c>prices-daily</c>. A refusal
/// (the admin has not turned DVF on) is logged as information, not as an error. Never throws.
/// </summary>
[DisallowConcurrentExecution]
public sealed partial class DvfWeeklyJob(IServiceScopeFactory scopes, ILogger<DvfWeeklyJob> logger) : IJob
{
    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<IActorAccessor>().Current = Actor.System;
            var result = await scope.ServiceProvider.GetRequiredService<IInvoker>().InvokeAsync(new CollectDvfCommand(), cancellationToken);
            if (result.TryGetFailure(out var failure))
            {
                LogRefused(failure!.Code);
                JobRun.Skipped(context, failure.Code);
            }
            else
                await JobIncidents.SucceededAsync(scopes, context, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            LogInterrupted();
            JobRun.Interrupted(context);
        }
        catch (Exception e)
        {
            LogCrashed(e);
            await JobIncidents.CrashedAsync(scopes, context, e, cancellationToken);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "dvf-weekly was interrupted")]
    private partial void LogInterrupted();

    [LoggerMessage(Level = LogLevel.Information, Message = "dvf-weekly did not run: {Code}")]
    private partial void LogRefused(string code);

    [LoggerMessage(Level = LogLevel.Error, Message = "dvf-weekly crashed")]
    private partial void LogCrashed(Exception exception);
}

public sealed class QuartzDvfJobTrigger(ISchedulerFactory schedulers) : IDvfJobTrigger
{
    public async Task<Result> TriggerAsync(CancellationToken ct)
    {
        // A scheduler shut down (or not started) is a coded refusal, never a 500.
        try
        {
            var scheduler = await schedulers.GetScheduler(ct);
            await scheduler.TriggerJob(DvfJobs.WeeklyKey, cancellationToken: ct);
            return Result.Success();
        }
        catch (SchedulerException e)
        {
            return Result.Failure(new Failure(DvfCodes.JobsDisabled, "The job scheduler cannot take the request: " + e.Message, null));
        }
    }
}
