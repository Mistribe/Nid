using Nid.Core.Contracts;
using Nid.RealEstate.Application;
using Nid.RealEstate.Contracts;
using Nid.RealEstate.Infrastructure.Persistence;
using Nid.TestSupport;
using NodaTime;

namespace Nid.RealEstate.IntegrationTests;

/// <summary>#11: the public sales stored by département and year, what was loaded of each, and the opted-in properties.</summary>
public class DvfSaleStoreTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private sealed class FixedClock(Instant now) : IClock
    {
        public Instant GetCurrentInstant() => now;
    }

    private static readonly Instant V1 = Instant.FromUtc(2026, 10, 1, 6, 0);
    private static readonly Instant V2 = Instant.FromUtc(2026, 11, 1, 6, 0);

    private static DvfSale Sale(string id, int year, int month = 3, decimal price = 250_000m, int? rooms = 3)
        => new(id, new LocalDate(year, month, 14), "69382", Dwelling.Flat, 62.5m, rooms, price, 45.75m, 4.83m);

    private async Task<DvfSaleStore> StoreAsync()
        => new(PostgresFixture.NewRealEstateContext(await fixture.NewConnectionStringAsync()), new FixedClock(Instant.FromUtc(2026, 12, 1, 8, 0)));

    private static IEnumerable<(string, string, int, LocalDate?)> Shape(IEnumerable<DvfDepartementView> views)
        => views.Select(v => (v.Code, string.Join(",", v.Years), v.Sales, v.NewestSale));

    private static async Task SeedAsync(DvfSaleStore store, CancellationToken ct)
    {
        await store.ReplaceAsync("69", 2024, [Sale("a", 2024), Sale("b", 2024, 5)], V1, ct);
        await store.ReplaceAsync("69", 2025, [Sale("c", 2025, 9)], V1, ct);
        await store.ReplaceAsync("01", 2024, [Sale("d", 2024)], V1, ct);
    }

    [Fact]
    public async Task Replace_swaps_one_departement_year()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = await StoreAsync();
        await SeedAsync(store, ct);

        await store.ReplaceAsync("69", 2024, [Sale("z", 2024, 7, 300_000m, null)], V2, ct);

        Assert.Equal([new DvfLoad("01", 2024, V1, 1), new DvfLoad("69", 2024, V2, 1), new DvfLoad("69", 2025, V1, 1)], await store.LoadsAsync(ct));
        var summary = (await store.SummaryAsync(ct)).Single(d => d.Code == "69");
        Assert.Equal((2, new LocalDate(2025, 9, 14)), (summary.Sales, summary.NewestSale!.Value));
    }

    [Fact]
    public async Task An_empty_year_is_recorded()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = await StoreAsync();
        await store.ReplaceAsync("01", 2025, [], V1, ct);
        Assert.Equal([new DvfLoad("01", 2025, V1, 0)], await store.LoadsAsync(ct));
        Assert.Equal([("01", "2025", 0, (LocalDate?)null)], Shape(await store.SummaryAsync(ct)));
    }

    [Fact]
    public async Task A_sale_a_column_cannot_hold_or_a_repeat_is_left_out()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = await StoreAsync();
        Assert.Equal(1, await store.ReplaceAsync("69", 2024, [Sale("a", 2024), Sale("a", 2024, 6), Sale("big", 2024, price: 2e12m), Sale("rooms", 2024, rooms: 40_000)], V1, ct));
        Assert.Equal(1, Assert.Single(await store.LoadsAsync(ct)).Sales);
    }

    [Fact]
    public async Task One_mutation_id_in_two_years_is_kept_in_both()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = await StoreAsync();
        await store.ReplaceAsync("69", 2024, [Sale("a", 2024)], V1, ct);
        Assert.Equal(1, await store.ReplaceAsync("69", 2025, [Sale("a", 2025)], V1, ct));
        Assert.Equal(2, Assert.Single(await store.SummaryAsync(ct)).Sales);
    }

    [Fact]
    public async Task A_year_of_more_than_one_chunk_is_stored_whole()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = await StoreAsync();
        Assert.Equal(5_001, await store.ReplaceAsync("69", 2024, Enumerable.Range(0, 5_001).Select(i => Sale($"m{i}", 2024)).ToList(), V1, ct));
        Assert.Equal(5_001, Assert.Single(await store.LoadsAsync(ct)).Sales);
        Assert.Equal(5_001, Assert.Single(await store.SummaryAsync(ct)).Sales);
    }

    [Fact]
    public async Task Purges_departements_and_years_no_longer_needed()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = await StoreAsync();
        await SeedAsync(store, ct);

        await store.PurgeDepartementsAsync(new HashSet<string> { "69" }, ct);
        Assert.Equal(["69"], (await store.LoadsAsync(ct)).Select(l => l.Departement).Distinct());
        Assert.Equal(["69"], (await store.SummaryAsync(ct)).Select(d => d.Code));

        await store.PurgeYearsBeforeAsync(2025, ct);
        Assert.Equal([new DvfLoad("69", 2025, V1, 1)], await store.LoadsAsync(ct));
        Assert.Equal(new LocalDate(2025, 9, 14), Assert.Single(await store.SummaryAsync(ct)).NewestSale);
    }

    [Fact]
    public async Task Summary_lists_years_sales_and_newest_sale()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = await StoreAsync();
        await SeedAsync(store, ct);

        Assert.Equal([("01", "2024", 1, (LocalDate?)new LocalDate(2024, 3, 14)), ("69", "2024,2025", 3, new LocalDate(2025, 9, 14))], Shape(await store.SummaryAsync(ct)));
    }

    private static DvfSale At(string id, Dwelling dwelling, decimal surface, decimal lat, decimal lon, int year = 2025)
        => new(id, new LocalDate(year, 6, 2), "69382", dwelling, surface, 3, 250_000m, lat, lon);

    private static readonly DvfArea Box = new(Dwelling.Flat, 40m, 60m, 45.70m, 45.80m, 4.78m, 4.88m);

    [Fact]
    public async Task Near_reads_the_box_the_dwelling_and_the_surface()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = await StoreAsync();
        await store.ReplaceAsync("69", 2025, [At("in69", Dwelling.Flat, 50m, 45.75m, 4.83m), At("out", Dwelling.Flat, 50m, 45.90m, 4.83m),
            At("house", Dwelling.House, 50m, 45.75m, 4.83m), At("big", Dwelling.Flat, 80m, 45.75m, 4.83m)], V1, ct);
        await store.ReplaceAsync("01", 2024, [At("in01", Dwelling.Flat, 50m, 45.76m, 4.84m, 2024)], V1, ct);

        var near = await store.NearAsync(Box, 45.75m, 4.83m, ct);

        Assert.Equal(["in01", "in69"], near.Select(s => s.MutationId).Order(StringComparer.Ordinal));
        Assert.Equal(At("in69", Dwelling.Flat, 50m, 45.75m, 4.83m), near.Single(s => s.MutationId == "in69"));
    }

    [Fact]
    public async Task Returns_the_nearest_first_within_the_cap()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = await StoreAsync();
        await store.ReplaceAsync("69", 2025, [At("far", Dwelling.Flat, 50m, 45.79m, 4.87m), At("mid", Dwelling.Flat, 50m, 45.77m, 4.83m),
            At("near", Dwelling.Flat, 50m, 45.751m, 4.831m), At("east", Dwelling.Flat, 50m, 45.75m, 4.85m)], V1, ct);

        // 0.02 deg of longitude is shorter than 0.02 deg of latitude: "east" is nearer than "mid".
        Assert.Equal(["near", "east", "mid"], (await store.NearAsync(Box, 45.75m, 4.83m, ct, cap: 3)).Select(s => s.MutationId));
        Assert.Equal(4, (await store.NearAsync(Box, 45.75m, 4.83m, ct)).Count);
    }

    [Fact]
    public async Task Ties_are_ordered_by_mutation_id()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = await StoreAsync();
        await store.ReplaceAsync("69", 2025, [At("c", Dwelling.Flat, 50m, 45.76m, 4.83m), At("a", Dwelling.Flat, 50m, 45.76m, 4.83m), At("b", Dwelling.Flat, 50m, 45.76m, 4.83m)], V1, ct);

        Assert.Equal(["a", "b"], (await store.NearAsync(Box, 45.75m, 4.83m, ct, cap: 2)).Select(s => s.MutationId));
    }

    [Fact]
    public async Task Surface_bounds_are_inclusive()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = await StoreAsync();
        await store.ReplaceAsync("69", 2025, [At("low", Dwelling.Flat, 40m, 45.75m, 4.83m), At("high", Dwelling.Flat, 60m, 45.75m, 4.83m),
            At("under", Dwelling.Flat, 39.99m, 45.75m, 4.83m), At("over", Dwelling.Flat, 60.01m, 45.75m, 4.83m)], V1, ct);

        Assert.Equal(["high", "low"], (await store.NearAsync(Box, 45.75m, 4.83m, ct)).Select(s => s.MutationId).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Lists_the_opted_in_properties()
    {
        var ct = TestContext.Current.CancellationToken;
        var properties = new PropertyStore(PostgresFixture.NewRealEstateContext(await fixture.NewConnectionStringAsync()));
        var details = new PropertyDetails(PropertyType.PrimaryResidence, new LocalDate(2020, 6, 15), 250_000m, 19_000m, 0m, 0m,
            62.5m, null, PropertyCadence.Manual, null, null, null, null, "10 rue de l'Exemple, 69002 Lyon");
        ItemId opted = ItemId.New(), other = ItemId.New();
        await properties.CreateAsync(opted, details, ct);
        await properties.CreateAsync(other, details, ct);
        var dvf = new PropertyDvf(true, PersonId.New(), Dwelling.Flat,
            new PropertyLocation(45.75m, 4.83m, "10 Rue de l'Exemple 69002 Lyon", 0.9m, "69382", "10 rue de l'Exemple, 69002 Lyon", Instant.FromUtc(2026, 12, 1, 8, 0)), null);
        await properties.SaveDvfAsync(opted, dvf, ct);

        var candidate = Assert.Single(await properties.ListDvfOptedInAsync(ct));
        Assert.Equal(new DvfCandidate(opted, PropertyType.PrimaryResidence, "10 rue de l'Exemple, 69002 Lyon", dvf), candidate);
    }
}
