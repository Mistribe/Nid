using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Nid.Platform.Contracts;
using Nid.RealEstate.Application;
using Nid.RealEstate.Application.Dvf;
using Nid.RealEstate.Contracts;
using Nid.RealEstate.Infrastructure.Persistence;
using Nid.TestSupport;
using NodaTime;
using UnambitiousFx.Functional;
using static Nid.TestSupport.PropertyApi;

namespace Nid.RealEstate.IntegrationTests;

/// <summary>#11: the admin routes of the public sales load, and the weekly job in the scheduler.</summary>
public class DvfEndpointTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string Sync = "/api/v1/realestate/dvf/sync", Runs = "/api/v1/realestate/dvf/runs", Departements = "/api/v1/realestate/dvf/departements";
    private static readonly Instant Published = Instant.FromUtc(2026, 10, 20, 11, 47, 28);

    private sealed class AcceptingTrigger : IDvfJobTrigger
    {
        public Task<Result> TriggerAsync(CancellationToken ct) => Task.FromResult(Result.Success());
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response)
        => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("code").GetString();

    private static Task EnableAsync(NidApp app)
        => app.RawAsync(app.AdultA, HttpMethod.Patch, "/api/v1/admin/household", new { dvfEnabled = true });

    [Fact]
    public async Task A_sync_request_is_accepted_when_dvf_is_on_and_refused_while_off_or_running()
    {
        await using var app = await NidApp.StartAsync(fixture, s => s.AddSingleton<IDvfJobTrigger>(new AcceptingTrigger()));

        var off = await app.RawAsync(app.AdultA, HttpMethod.Post, Sync);
        Assert.Equal((HttpStatusCode.Conflict, "realestate.dvf_disabled"), (off.StatusCode, await CodeAsync(off)));

        await EnableAsync(app);
        var accepted = await app.RawAsync(app.AdultA, HttpMethod.Post, Sync);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        Assert.True(JsonDocument.Parse(await accepted.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement.GetProperty("requested").GetBoolean());

        await using (var scope = app.Services.CreateAsyncScope())
            Assert.NotNull(await scope.ServiceProvider.GetRequiredService<IDvfRunLog>().TryStartAsync(CancellationToken.None));
        var running = await app.RawAsync(app.AdultA, HttpMethod.Post, Sync);
        Assert.Equal((HttpStatusCode.Conflict, "realestate.dvf_sync_running"), (running.StatusCode, await CodeAsync(running)));
    }

    [Fact]
    public async Task Without_jobs_a_sync_request_is_refused_with_its_code()
    {
        await using var app = await NidApp.StartAsync(fixture);
        await EnableAsync(app);

        var response = await app.RawAsync(app.AdultA, HttpMethod.Post, Sync);

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "realestate.dvf_jobs_disabled"), (response.StatusCode, await CodeAsync(response)));
    }

    [Fact]
    public async Task The_admin_routes_are_admin_only()
    {
        await using var app = await NidApp.StartAsync(fixture);

        Assert.Equal(HttpStatusCode.Forbidden, (await app.RawAsync(app.AdultB, HttpMethod.Get, Runs)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.RawAsync(app.AdultB, HttpMethod.Get, Departements)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.RawAsync(app.AdultB, HttpMethod.Post, Sync)).StatusCode);
    }

    public sealed record RunPageResponse(List<RunResponse> Items, int Total, int Page);
    public sealed record RunResponse(Guid Id);
    public sealed record DepartementListResponse(List<DepartementResponse> Items);
    public sealed record DepartementResponse(string Code, List<int> Years, int Sales, string? NewestSale);

    /// <summary>51 finished runs a minute apart, the oldest (index 0) first; the last two share a start to pin the tie-break.</summary>
    private static async Task<List<Guid>> SeedRunsAsync(NidApp app)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RealEstateDbContext>();
        var start = Instant.FromUtc(2026, 1, 1, 0, 0);
        var ids = new List<Guid>();
        for (var i = 0; i < 51; i++)
        {
            var id = Guid.CreateVersion7();
            ids.Add(id);
            db.DvfRuns.Add(new DvfRunRow { Id = id, StartedAt = start.Plus(Duration.FromMinutes(Math.Min(i, 49))), Status = "succeeded" });
        }
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return ids;
    }

    [Fact]
    public async Task Runs_answer_one_page_and_the_total()
    {
        await using var app = await NidApp.StartAsync(fixture);
        var ids = await SeedRunsAsync(app);

        var first = await app.GetAsync<RunPageResponse>(app.AdultA, Runs);
        var second = await app.GetAsync<RunPageResponse>(app.AdultA, Runs + "?page=2");

        Assert.Equal((50, 51, 1), (first.Items.Count, first.Total, first.Page));
        Assert.Equal(ids.Skip(49).OrderDescending(), first.Items.Take(2).Select(r => r.Id));
        Assert.Equal((1, 51, 2), (second.Items.Count, second.Total, second.Page));
        Assert.Equal(ids[0], Assert.Single(second.Items).Id);
    }

    [Fact]
    public async Task Runs_page_is_clamped()
    {
        await using var app = await NidApp.StartAsync(fixture);
        await SeedRunsAsync(app);

        Assert.Equal(1, (await app.GetAsync<RunPageResponse>(app.AdultA, Runs + "?page=0")).Page);
        Assert.Equal(1, (await app.GetAsync<RunPageResponse>(app.AdultA, Runs + "?page=-5")).Page);
        var past = await app.GetAsync<RunPageResponse>(app.AdultA, $"{Runs}?page={int.MaxValue}");
        Assert.Equal((0, 51), (past.Items.Count, past.Total));
    }

    [Fact]
    public async Task Departements_list_years_sales_and_newest_sale()
    {
        await using var app = await NidApp.StartAsync(fixture, s => s.AddSingleton<IClock>(new FixedClock(Instant.FromUtc(2026, 12, 1, 4, 0))));
        await EnableAsync(app);
        app.Dvf.FailWith = null;
        app.Dvf.ServeVector(2025, Published);
        app.Dvf.ServeVector(2024, Published);
        app.Geocoder.Unavailable = false;
        app.Geocoder.Answer = new GeocodeMatch(45.75m, 4.83m, "10 Rue de l'Exemple 69002 Lyon", 0.9m, "69382");
        var body = Home(app);
        body["type"] = "primary_residence";
        body["postalAddress"] = "10 rue de l'Exemple, 69002 Lyon";
        var id = await NewPropertyAsync(app, body);
        (await app.RawAsync(app.AdultA, HttpMethod.Put, $"{Properties}/{id}/dvf", new { dwelling = "flat" })).EnsureSuccessStatusCode();
        await using (var scope = app.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<IActorAccessor>().Current = Actor.System;
            (await scope.ServiceProvider.GetRequiredService<DvfCollector>().CollectAsync(TestContext.Current.CancellationToken)).Ok();
        }

        var list = await app.GetAsync<DepartementListResponse>(app.AdultA, Departements);

        var lyon = Assert.Single(list.Items, d => d.Code == "69");
        Assert.Equal([2024, 2025], lyon.Years);
        Assert.Equal((6, "2025-04-01"), (lyon.Sales, lyon.NewestSale));
    }

    [Fact]
    public async Task With_jobs_enabled_the_weekly_load_fires_on_monday_at_04_UTC()
    {
        await using var app = await NidApp.StartAsync(fixture, settings: new Dictionary<string, string>
        {
            ["Jobs:Enabled"] = "true",
            ["Jobs:SchedulerName"] = "nid-test-" + Guid.NewGuid().ToString("N"),
        });

        var jobs = await app.GetAsync<List<Job>>(app.AdultA, "/api/v1/admin/jobs");

        var next = jobs.Single(j => j.Key == "dvf-weekly").NextRunAt!.Value.UtcDateTime;
        Assert.Equal((4, 0, DayOfWeek.Monday), (next.Hour, next.Minute, next.DayOfWeek));
    }

    private sealed class FixedClock(Instant now) : IClock
    {
        public Instant GetCurrentInstant() => now;
    }

    private sealed record Job(string Key, DateTimeOffset? LastRunAt, DateTimeOffset? NextRunAt, string State);
}
