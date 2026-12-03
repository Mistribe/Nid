using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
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

/// <summary>#11: the weekly load of the public sales files for the located properties, one download per year, nothing half-replaced.</summary>
public class DvfCollectorTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const string Lyon = "10 rue de l'Exemple, 69002 Lyon";
    private const string Marseille = "1 place de l'Exemple, 13001 Marseille";
    private static readonly Instant Now = Instant.FromUtc(2026, 12, 1, 4, 0);
    private static readonly Instant Published = Instant.FromUtc(2026, 10, 20, 11, 47, 28);
    private static readonly Instant Republished = Published + Duration.FromDays(30);
    private static readonly GeocodeMatch InLyon = new(45.75m, 4.83m, "10 Rue de l'Exemple 69002 Lyon", 0.9m, "69382");
    private static readonly GeocodeMatch InMarseille = new(43.29m, 5.37m, "1 Place de l'Exemple 13001 Marseille", 0.9m, "13201");
    private static readonly string[] Lyonnais = ["01", "38", "42", "69", "71"];

    private sealed class FixedClock(Instant now) : IClock
    {
        public Instant GetCurrentInstant() => now;
    }

    /// <summary>DVF on, the files of 2025 and 2024 served from the vector.</summary>
    private async Task<NidApp> StartAsync(DvfOptions? options = null)
    {
        var app = await NidApp.StartAsync(fixture, services =>
        {
            services.AddSingleton<IClock>(new FixedClock(Now));
            if (options is not null)
                services.AddSingleton(options);
        });
        await SwitchAsync(app, true);
        app.Dvf.FailWith = null;
        app.Dvf.ServeVector(2025, Published);
        app.Dvf.ServeVector(2024, Published);
        return app;
    }

    private static async Task SwitchAsync(NidApp app, bool on)
        => (await app.RawAsync(app.AdultA, HttpMethod.Patch, "/api/v1/admin/household", new { dvfEnabled = on })).EnsureSuccessStatusCode();

    private static void Geocoder(NidApp app, GeocodeMatch? answer)
    {
        app.Geocoder.Unavailable = answer is null;
        app.Geocoder.Answer = answer;
    }

    /// <summary>A flat opted in at <paramref name="address"/>, located at <paramref name="at"/> (null: the geocoder is down).</summary>
    private static async Task<Guid> FlatAsync(NidApp app, string address = Lyon, GeocodeMatch? at = null, string type = "primary_residence")
    {
        Geocoder(app, at);
        var body = Home(app);
        body["type"] = type;
        body["postalAddress"] = address;
        var id = await NewPropertyAsync(app, body);
        (await app.RawAsync(app.AdultA, HttpMethod.Put, $"{Properties}/{id}/dvf", new { dwelling = "flat" })).EnsureSuccessStatusCode();
        return id;
    }

    private static async Task PatchAsync(NidApp app, Guid id, object change)
    {
        var body = JsonSerializer.SerializeToElement(change).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value);
        body["version"] = await VersionAsync(app, id);
        Assert.Equal(HttpStatusCode.OK, (await app.RawAsync(app.AdultA, HttpMethod.Patch, $"{Properties}/{id}", body)).StatusCode);
    }

    private static AsyncServiceScope Scope(NidApp app)
    {
        var scope = app.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IActorAccessor>().Current = Actor.System;
        return scope;
    }

    private static async Task<Result<DvfRunView>> TryCollectAsync(NidApp app)
    {
        await using var scope = Scope(app);
        return await scope.ServiceProvider.GetRequiredService<DvfCollector>().CollectAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<DvfRunView> CollectAsync(NidApp app) => (await TryCollectAsync(app)).Ok();

    private static async Task<IReadOnlyList<DvfLoad>> LoadsAsync(NidApp app)
    {
        await using var scope = Scope(app);
        return await scope.ServiceProvider.GetRequiredService<IDvfSaleStore>().LoadsAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>The <c>dvf_sale</c> rows by département, then year.</summary>
    private static async Task<Dictionary<string, int>> SalesAsync(NidApp app)
    {
        await using var scope = Scope(app);
        var rows = await scope.ServiceProvider.GetRequiredService<RealEstateDbContext>().DvfSales.AsNoTracking()
            .GroupBy(s => new { s.Departement, s.Year }).Select(g => new { g.Key.Departement, g.Key.Year, Count = g.Count() }).ToListAsync(TestContext.Current.CancellationToken);
        return rows.ToDictionary(r => $"{r.Departement}/{r.Year}", r => r.Count);
    }

    private static string[] Expected(IEnumerable<string> departements, params int[] years)
        => departements.SelectMany(d => years.Select(y => $"{d}/{y}")).Order(StringComparer.Ordinal).ToArray();

    private static string[] Loaded(IEnumerable<DvfLoad> loads) => loads.Select(l => $"{l.Departement}/{l.Year}").Order(StringComparer.Ordinal).ToArray();

    private static DvfLoad Load(IEnumerable<DvfLoad> loads, string departement, int year) => loads.Single(l => l.Departement == departement && l.Year == year);

    [Fact]
    public async Task Off_refuses_and_downloads_nothing()
    {
        await using var app = await StartAsync();
        await FlatAsync(app, at: InLyon);
        await SwitchAsync(app, false);

        Assert.Equal(DvfCodes.Disabled, (await TryCollectAsync(app)).FailureCode());

        Assert.Empty(app.Dvf.Opened);
        await using var scope = Scope(app);
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<IDvfRunLog>().RecentAsync(10, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Retries_a_pending_location_first()
    {
        await using var app = await StartAsync();
        await FlatAsync(app);
        Assert.Single(app.Geocoder.Calls);
        Geocoder(app, InLyon);

        var run = await CollectAsync(app);

        Assert.Equal(1, run.Located);
        Assert.Equal(2, app.Geocoder.Calls.Count);
        Assert.Contains("69/2025", Loaded(await LoadsAsync(app)));
        Assert.Equal(0, (await CollectAsync(app)).Located);
        Assert.Equal(2, app.Geocoder.Calls.Count);
    }

    [Fact]
    public async Task Loads_the_departement_and_its_neighbours_from_one_download_per_year()
    {
        await using var app = await StartAsync();
        await FlatAsync(app, at: InLyon);

        var run = await CollectAsync(app);

        Assert.Equal(("succeeded", 0, 2, 6, (string?)null), (run.Status, run.Located, run.Files, run.Sales, run.Message));
        Assert.Equal([2025, 2024], app.Dvf.Opened);
        var loads = await LoadsAsync(app);
        Assert.Equal(Expected(Lyonnais, 2024, 2025), Loaded(loads));
        Assert.All(loads, l => Assert.Equal((Published, l.Departement == "69" ? 3 : 0), (l.SourceVersion, l.Sales)));
        Assert.Equal(new Dictionary<string, int> { ["69/2024"] = 3, ["69/2025"] = 3 }, await SalesAsync(app));
    }

    [Fact]
    public async Task Downloads_again_only_when_data_gouv_publishes()
    {
        await using var app = await StartAsync();
        await FlatAsync(app, at: InLyon);
        await CollectAsync(app);

        var again = await CollectAsync(app);
        Assert.Equal(("succeeded", 0), (again.Status, again.Files));
        Assert.Equal([2025, 2024], app.Dvf.Opened);

        app.Dvf.ServeVector(2025, Republished);
        Assert.Equal(1, (await CollectAsync(app)).Files);
        Assert.Equal([2025, 2024, 2025], app.Dvf.Opened);
        Assert.Equal(new Dictionary<string, int> { ["69/2024"] = 3, ["69/2025"] = 3 }, await SalesAsync(app));
        Assert.Equal(Republished, Load(await LoadsAsync(app), "69", 2025).SourceVersion);
    }

    [Fact]
    public async Task A_new_departement_reads_each_file_again()
    {
        await using var app = await StartAsync();
        await FlatAsync(app, at: InLyon);
        await CollectAsync(app);

        await FlatAsync(app, Marseille, InMarseille, "rental");
        var run = await CollectAsync(app);

        Assert.Equal(("succeeded", 2), (run.Status, run.Files));
        Assert.Equal([2025, 2024, 2025, 2024], app.Dvf.Opened);
        Assert.Equal(Expected(Lyonnais.Concat(["13", "30", "83", "84"]), 2024, 2025), Loaded(await LoadsAsync(app)));
        Assert.Equal(new Dictionary<string, int> { ["13/2024"] = 1, ["13/2025"] = 1, ["69/2024"] = 3, ["69/2025"] = 3 }, await SalesAsync(app));
    }

    [Fact]
    public async Task A_download_cut_mid_stream_replaces_nothing_of_its_year()
    {
        await using var app = await StartAsync();
        await FlatAsync(app, at: InLyon);
        await CollectAsync(app);
        app.Dvf.ServeVector(2025, Republished);
        app.Dvf.CutAfter(2025, 100);

        var run = await CollectAsync(app);

        Assert.Equal(("failed", 0, "Failed: 2025 (cut off)."), (run.Status, run.Files, run.Message));
        Assert.Equal([2025, 2024, 2025], app.Dvf.Opened);
        Assert.Equal(Published, Load(await LoadsAsync(app), "69", 2025).SourceVersion);
        Assert.Equal(new Dictionary<string, int> { ["69/2024"] = 3, ["69/2025"] = 3 }, await SalesAsync(app));

        await CollectAsync(app);
        Assert.Equal([2025, 2024, 2025, 2025], app.Dvf.Opened);
    }

    [Fact]
    public async Task A_file_past_its_deadline_replaces_nothing_of_its_year()
    {
        await using var app = await StartAsync(new DvfOptions { FileTimeout = TimeSpan.FromSeconds(2) });
        await FlatAsync(app, at: InLyon);
        app.Dvf.Slow(2025);

        // Each read of 2025 waits until cancelled: the run returns only if the deadline reaches the stream.
        var run = await CollectAsync(app).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(("failed", 1), (run.Status, run.Files));
        Assert.StartsWith("Failed: 2025 (timed out", run.Message);
        Assert.Equal([2025, 2024], app.Dvf.Opened);
        Assert.Equal(Expected(Lyonnais, 2024), Loaded(await LoadsAsync(app)));
        Assert.Equal(new Dictionary<string, int> { ["69/2024"] = 3 }, await SalesAsync(app));
    }

    [Theory]
    [InlineData("static.data.gouv.fr answered HTTP 302 to elsewhere.example, not followed.")]
    [InlineData("static.data.gouv.fr answered HTTP 404.")]
    public async Task A_file_that_does_not_open_is_named_with_its_reason_and_the_other_years_still_load(string reason)
    {
        await using var app = await StartAsync();
        await FlatAsync(app, at: InLyon);
        await CollectAsync(app);
        app.Dvf.ServeVector(2025, Republished);
        app.Dvf.ServeVector(2024, Republished);
        app.Dvf.FailOpen(2025, DvfCodes.SourceUnavailable, reason);

        var run = await CollectAsync(app);

        Assert.Equal(("failed", 1, $"Failed: 2025 ({reason.TrimEnd('.')})."), (run.Status, run.Files, run.Message));
        Assert.Equal([2025, 2024, 2025, 2024], app.Dvf.Opened);
        var loads = await LoadsAsync(app);
        Assert.Equal((Published, Republished), (Load(loads, "69", 2025).SourceVersion, Load(loads, "69", 2024).SourceVersion));
        Assert.Equal(new Dictionary<string, int> { ["69/2024"] = 3, ["69/2025"] = 3 }, await SalesAsync(app));
    }

    [Fact]
    public async Task A_metadata_without_yearly_files_fails_the_run()
    {
        await using var app = await StartAsync();
        await FlatAsync(app, at: InLyon);
        app.Dvf.Files.Clear();

        var run = await CollectAsync(app);

        Assert.Equal(("failed", "data.gouv.fr lists no yearly file."), (run.Status, run.Message));
        Assert.Empty(app.Dvf.Opened);
    }

    [Fact]
    public async Task A_file_without_the_expected_columns_replaces_nothing()
    {
        await using var app = await StartAsync();
        await FlatAsync(app, at: InLyon);
        await CollectAsync(app);
        app.Dvf.Serve(2025, Republished, "id_mutation,date_mutation,nature_mutation", "2025-X1,2025-01-10,Vente");

        var run = await CollectAsync(app);

        Assert.Equal(("failed", "Failed: 2025 (not a readable DVF file)."), (run.Status, run.Message));
        Assert.Equal(Published, Load(await LoadsAsync(app), "69", 2025).SourceVersion);
        Assert.Equal(new Dictionary<string, int> { ["69/2024"] = 3, ["69/2025"] = 3 }, await SalesAsync(app));
    }

    [Fact]
    public async Task Turning_the_switch_off_mid_stream_replaces_nothing_of_that_year()
    {
        await using var app = await StartAsync();
        await FlatAsync(app, at: InLyon);
        await CollectAsync(app);
        app.Dvf.ServeVector(2025, Republished, fillerLines: 250_000);
        app.Dvf.ServeVector(2024, Republished);
        app.Dvf.Midway(2025, () => SwitchAsync(app, false));

        var run = await CollectAsync(app);

        Assert.Equal(("succeeded", 0, "Stopped: DVF was turned off."), (run.Status, run.Files, run.Message));
        Assert.Equal([2025, 2024, 2025], app.Dvf.Opened);
        var loads = await LoadsAsync(app);
        Assert.Equal((Published, Published), (Load(loads, "69", 2025).SourceVersion, Load(loads, "69", 2024).SourceVersion));
        Assert.Equal(new Dictionary<string, int> { ["69/2024"] = 3, ["69/2025"] = 3 }, await SalesAsync(app));
    }

    [Fact]
    public async Task A_property_moved_loads_its_new_departement_and_purges_the_old()
    {
        await using var app = await StartAsync();
        var id = await FlatAsync(app, at: InLyon);
        await CollectAsync(app);

        Geocoder(app, InMarseille);
        await PatchAsync(app, id, new { postalAddress = Marseille });
        var run = await CollectAsync(app);

        Assert.Equal(("succeeded", 2), (run.Status, run.Files));
        Assert.Equal([2025, 2024, 2025, 2024], app.Dvf.Opened);
        Assert.Equal(Expected(["13", "30", "83", "84"], 2024, 2025), Loaded(await LoadsAsync(app)));
        Assert.Equal(new Dictionary<string, int> { ["13/2024"] = 1, ["13/2025"] = 1 }, await SalesAsync(app));
    }

    [Fact]
    public async Task Stale_coordinates_neither_load_nor_purge()
    {
        await using var app = await StartAsync();
        var id = await FlatAsync(app, at: InLyon);
        await CollectAsync(app);

        Geocoder(app, null);
        await PatchAsync(app, id, new { postalAddress = Marseille });
        app.Dvf.ServeVector(2025, Republished);
        var run = await CollectAsync(app);

        Assert.Equal(("succeeded", 0, 0), (run.Status, run.Located, run.Files));
        Assert.Equal([2025, 2024], app.Dvf.Opened);
        Assert.Equal(Expected(Lyonnais, 2024, 2025), Loaded(await LoadsAsync(app)));
        Assert.Equal(new Dictionary<string, int> { ["69/2024"] = 3, ["69/2025"] = 3 }, await SalesAsync(app));
    }

    [Fact]
    public async Task A_property_in_an_uncovered_departement_downloads_nothing()
    {
        await using var app = await StartAsync();
        await FlatAsync(app, "1 rue de l'Exemple, 57000 Metz", InLyon with { Label = "1 Rue de l'Exemple 57000 Metz", CityCode = "57463" });

        var run = await CollectAsync(app);

        Assert.Equal(("succeeded", 0, "Not covered: 57."), (run.Status, run.Files, run.Message));
        Assert.Empty(app.Dvf.Opened);
        Assert.Empty(await LoadsAsync(app));
    }

    [Fact]
    public async Task A_year_missing_from_the_metadata_keeps_its_rows()
    {
        await using var app = await StartAsync();
        await FlatAsync(app, at: InLyon);
        await CollectAsync(app);
        app.Dvf.Files.RemoveAll(f => f.Year == 2024);
        app.Dvf.ServeVector(2023, Published);

        var run = await CollectAsync(app);

        Assert.Equal(("succeeded", 1, "Missing: 2024."), (run.Status, run.Files, run.Message));
        Assert.Equal([2025, 2024, 2023], app.Dvf.Opened);
        Assert.Equal(Expected(Lyonnais, 2023, 2024, 2025), Loaded(await LoadsAsync(app)));
        Assert.Equal(3, (await SalesAsync(app))["69/2024"]);
    }

    [Fact]
    public async Task A_year_no_longer_listed_inside_the_window_is_kept()
    {
        await using var app = await StartAsync();
        await FlatAsync(app, at: InLyon);
        await CollectAsync(app);
        app.Dvf.Files.RemoveAll(f => f.Year == 2024);
        app.Dvf.ServeVector(2026, Published);

        var run = await CollectAsync(app);

        Assert.Equal(("succeeded", 1, "Missing: 2024."), (run.Status, run.Files, run.Message)); // 2026 back 5 years reaches 2022
        Assert.Equal([2025, 2024, 2026], app.Dvf.Opened);
        Assert.Equal(Expected(Lyonnais, 2024, 2025, 2026), Loaded(await LoadsAsync(app)));
        Assert.Equal(new Dictionary<string, int> { ["69/2024"] = 3, ["69/2025"] = 3, ["69/2026"] = 3 }, await SalesAsync(app));
    }

    [Fact]
    public async Task Years_older_than_the_window_are_purged_and_not_read()
    {
        await using var app = await StartAsync(new DvfOptions { Years = 2 });
        await FlatAsync(app, at: InLyon);
        await CollectAsync(app);
        app.Dvf.ServeVector(2026, Published);
        app.Dvf.ServeVector(2024, Republished); // still listed, now out of the window

        var run = await CollectAsync(app);

        Assert.Equal(("succeeded", 1, (string?)null), (run.Status, run.Files, run.Message));
        Assert.Equal([2025, 2024, 2026], app.Dvf.Opened);
        Assert.Equal(Expected(Lyonnais, 2025, 2026), Loaded(await LoadsAsync(app)));
        Assert.Equal(new Dictionary<string, int> { ["69/2025"] = 3, ["69/2026"] = 3 }, await SalesAsync(app));
    }

    [Fact]
    public async Task Without_a_located_property_the_run_says_there_is_nothing_to_load()
    {
        await using var app = await StartAsync();

        var run = await CollectAsync(app);

        Assert.Equal(("succeeded", 0, "Nothing to load: no located property."), (run.Status, run.Files, run.Message));
        Assert.Empty(app.Dvf.Opened);
    }
}
