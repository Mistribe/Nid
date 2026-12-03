using Microsoft.Extensions.DependencyInjection.Extensions;
using Nid.Core.Application;
using Nid.Core.Application.Fx;
using Nid.Core.Contracts;
using Nid.Investments.Application;
using Nid.Investments.Contracts;
using Nid.Host.Admin;
using Nid.Platform.Admin;
using Nid.Platform.Contracts;
using Nid.Platform.Notifications;
using Nid.RealEstate.Application;
using Nid.RealEstate.Contracts;
using Nid.Subscriptions.Application;
using Nid.Subscriptions.Contracts;
using Npgsql;
using Quartz;
using UnambitiousFx.Functional;
using UnambitiousFx.Synapse.Abstractions;

namespace Nid.Host.Jobs;

public static class FxJobs
{
    public static readonly JobKey DailyKey = new("fx-daily");
    public static readonly JobKey BackfillKey = new("fx-backfill");
}

/// <summary>
/// A job only sends a Synapse command as the system actor (design §6.2), so audit and context go through the
/// pipeline like any other entry point. It never throws: the collector journals every failure, and a shutdown's
/// cancellation (the scheduler interrupts running jobs, <see cref="JobsSetup"/>) closes the run as interrupted.
/// </summary>
public abstract partial class FxJob(IServiceScopeFactory scopes, ILogger logger) : IJob
{
    protected abstract IRequest<FxSyncRunView> Command { get; }

    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<IActorAccessor>().Current = Actor.System;
            var invoker = scope.ServiceProvider.GetRequiredService<IInvoker>();
            var result = await invoker.InvokeAsync(Command, cancellationToken);
            if (result.TryGetFailure(out var failure))
            {
                LogRefused(GetType().Name, failure!.Code);
                JobRun.Skipped(context, failure.Code);
            }
            else
                await JobIncidents.SucceededAsync(scopes, context, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            LogInterrupted(GetType().Name);
            JobRun.Interrupted(context);
        }
        catch (Exception e)
        {
            LogCrashed(GetType().Name, e);
            await JobIncidents.CrashedAsync(scopes, context, e, cancellationToken);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Job} was interrupted")]
    private partial void LogInterrupted(string job);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Job} did not run: {Code}")]
    private partial void LogRefused(string job, string code);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Job} crashed")]
    private partial void LogCrashed(string job, Exception exception);
}

[DisallowConcurrentExecution]
public sealed class FxDailyJob(IServiceScopeFactory scopes, ILogger<FxDailyJob> logger) : FxJob(scopes, logger)
{
    protected override IRequest<FxSyncRunView> Command => new CollectDailyFxRatesCommand();
}

[DisallowConcurrentExecution]
public sealed class FxBackfillJob(IServiceScopeFactory scopes, ILogger<FxBackfillJob> logger) : FxJob(scopes, logger)
{
    protected override IRequest<FxSyncRunView> Command => new BackfillFxRatesCommand();
}

public sealed class QuartzFxJobTrigger(ISchedulerFactory schedulers) : IFxJobTrigger
{
    public async Task<Result> TriggerBackfillAsync(CancellationToken ct)
    {
        var scheduler = await schedulers.GetScheduler(ct);
        await scheduler.TriggerJob(FxJobs.BackfillKey, cancellationToken: ct);
        return Result.Success();
    }
}

/// <summary>
/// Design §6.2: at startup, the backfill runs until one has succeeded. Not "while the rate table is empty": a failed
/// or interrupted ECB fetch leaves the daily job to fill SubTracker, and the history would never be fetched again.
/// Runs after the migrations (Program).
/// </summary>
public sealed class FxStartupBackfill(IServiceScopeFactory scopes, IFxJobTrigger trigger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        if (!await scope.ServiceProvider.GetRequiredService<IFxRunLog>().HasSucceededAsync(FxRunKind.Backfill, cancellationToken))
            await trigger.TriggerBackfillAsync(cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

public static class JobsSetup
{
    /// <summary>
    /// Quartz in the process (D8) on a persistent PostgreSQL store in the platform schema. The tables come from the
    /// Platform migration; Quartz only validates them. No clustering: one nid instance runs (architecture §10),
    /// and a second instance would be the moment to turn it on, with its own test.
    /// </summary>
    public static IServiceCollection AddNidJobs(this IServiceCollection services, string connectionString, FxOptions options, PriceOptions prices, IrlOptions irl, DvfOptions dvf, InflationOptions inflation, Nid.Banking.Contracts.BankingOptions banking,
        string schedulerName)
    {
        services.AddQuartz(schedulerName, q =>
        {
            q.UsePersistentStore(store =>
            {
                store.UsePostgres(NpgsqlFactory.Instance, connectionString);
                store.UseSystemTextJsonSerializer();
                store.ConfigureStore(o =>
                {
                    o.TablePrefix = "platform.qrtz_";
                    o.SchemaProvisioning = SchemaProvisioning.Validate;
                });
            });

            q.AddJob<FxDailyJob>(job => job.WithIdentity(FxJobs.DailyKey));
            q.AddTrigger(t => t
                .ForJob(FxJobs.DailyKey)
                .WithIdentity("fx-daily")
                .WithCronSchedule(options.DailyCron, cron => cron.InTimeZone(TimeZoneInfo.Utc)));

            q.AddJob<PriceDailyJob>(job => job.WithIdentity(PriceJobs.DailyKey));
            q.AddTrigger(t => t
                .ForJob(PriceJobs.DailyKey)
                .WithIdentity("prices-daily")
                .WithCronSchedule(prices.DailyCron, cron => cron.InTimeZone(TimeZoneInfo.Utc)));

            q.AddJob<BankSyncNightlyJob>(job => job.WithIdentity(BankingJobs.NightlyKey));
            q.AddTrigger(t => t
                .ForJob(BankingJobs.NightlyKey)
                .WithIdentity("bank-sync-nightly")
                .WithCronSchedule(banking.NightlyCron, cron => cron.InTimeZone(TimeZoneInfo.Utc)));

            q.AddJob<IrlWeeklyJob>(job => job.WithIdentity(IrlJobs.WeeklyKey));
            q.AddTrigger(t => t
                .ForJob(IrlJobs.WeeklyKey)
                .WithIdentity("irl-weekly")
                .WithCronSchedule(irl.WeeklyCron, cron => cron.InTimeZone(TimeZoneInfo.Utc)));

            q.AddJob<DvfWeeklyJob>(job => job.WithIdentity(DvfJobs.WeeklyKey));
            q.AddTrigger(t => t
                .ForJob(DvfJobs.WeeklyKey)
                .WithIdentity("dvf-weekly")
                .WithCronSchedule(dvf.Cron, cron => cron.InTimeZone(TimeZoneInfo.Utc)));

            q.AddJob<CpiWeeklyJob>(job => job.WithIdentity(InflationJobs.WeeklyKey));
            q.AddTrigger(t => t
                .ForJob(InflationJobs.WeeklyKey)
                .WithIdentity("cpi-weekly")
                .WithCronSchedule(inflation.WeeklyCron, cron => cron.InTimeZone(TimeZoneInfo.Utc)));

            // Hourly: each adult is evaluated once a day, from 06:00 on the household's clock (notifications design §3.3).
            q.AddJob<NotificationsEvaluateJob>(job => job.WithIdentity(NotificationJobs.EvaluateKey));
            q.AddTrigger(t => t
                .ForJob(NotificationJobs.EvaluateKey)
                .WithIdentity("notifications-evaluate")
                .WithCronSchedule("0 0 * * * ?", cron => cron.InTimeZone(TimeZoneInfo.Utc)));

            // Every minute: the outbox sends what is due (notifications design §5.1).
            q.AddJob<NotificationsDispatchJob>(job => job.WithIdentity(NotificationJobs.DispatchKey));
            q.AddTrigger(t => t
                .ForJob(NotificationJobs.DispatchKey)
                .WithIdentity("notifications-dispatch")
                .WithCronSchedule("0 * * * * ?", cron => cron.InTimeZone(TimeZoneInfo.Utc)));

            // Hourly: each adult whose day it is gets one digest, from 08:00 on the household's clock (notifications design §5.2).
            q.AddJob<NotificationsDigestJob>(job => job.WithIdentity(NotificationJobs.DigestKey));
            q.AddTrigger(t => t
                .ForJob(NotificationJobs.DigestKey)
                .WithIdentity("notifications-digest")
                .WithCronSchedule("0 0 * * * ?", cron => cron.InTimeZone(TimeZoneInfo.Utc)));

            // Durable: it has no trigger of its own, it is fired on demand and at startup.
            q.AddJob<FxBackfillJob>(job => job.WithIdentity(FxJobs.BackfillKey).StoreDurably());

            // Durable, no trigger of its own: fired at startup until a sync succeeded, and on demand (design §4).
            q.AddJob<CatalogSyncJob>(job => job.WithIdentity(CatalogJobs.SyncKey).StoreDurably());

            // A shutdown cancels a running collection, then waits for it: the collector closes the run as
            // interrupted instead of leaving it "running" for an hour.
            q.AddJobListener<JobRunListener>();

            q.ConfigureScheduler(o => o.ShutdownJobInterruption = ShutdownJobInterruption.WhenWaitingForJobs);
        });
        // Before the scheduler's own hosted service: the stale runs are closed before a new one can start.
        services.AddHostedService<JobRunStaleClose>();
        services.AddQuartzHostedService(schedulerName, o => o.WaitForJobsToComplete = true);

        // A named scheduler's parts are keyed services: there is no unkeyed ISchedulerFactory to inject.
        services.Replace(ServiceDescriptor.Singleton<IFxJobTrigger>(sp =>
            new QuartzFxJobTrigger(sp.GetRequiredKeyedService<ISchedulerFactory>(schedulerName))));
        services.Replace(ServiceDescriptor.Singleton<IPriceJobTrigger>(sp =>
            new QuartzPriceJobTrigger(sp.GetRequiredKeyedService<ISchedulerFactory>(schedulerName))));
        services.Replace(ServiceDescriptor.Singleton<IIrlJobTrigger>(sp =>
            new QuartzIrlJobTrigger(sp.GetRequiredKeyedService<ISchedulerFactory>(schedulerName))));
        services.Replace(ServiceDescriptor.Singleton<IDvfJobTrigger>(sp =>
            new QuartzDvfJobTrigger(sp.GetRequiredKeyedService<ISchedulerFactory>(schedulerName))));
        services.Replace(ServiceDescriptor.Singleton<ICpiJobTrigger>(sp =>
            new QuartzCpiJobTrigger(sp.GetRequiredKeyedService<ISchedulerFactory>(schedulerName))));
        services.Replace(ServiceDescriptor.Singleton<ICatalogJobTrigger>(sp =>
            new QuartzCatalogJobTrigger(sp.GetRequiredKeyedService<ISchedulerFactory>(schedulerName))));
        services.Replace(ServiceDescriptor.Singleton<IJobStatusReader>(sp =>
            new QuartzJobStatusReader(sp.GetRequiredKeyedService<ISchedulerFactory>(schedulerName))));
        // Only here, where jobs run: elsewhere INotificationRefresh stays the no-op, so nothing evaluates in the background.
        var refresh = new NotificationRefreshQueue();
        services.Replace(ServiceDescriptor.Singleton<INotificationRefresh>(refresh));
        services.AddSingleton(refresh);
        services.AddHostedService<NotificationRefreshWorker>();
        services.AddHostedService<FxStartupBackfill>();
        services.AddHostedService<CatalogStartupSync>();
        services.AddHostedService<CpiStartupCollect>();
        return services;
    }
}
