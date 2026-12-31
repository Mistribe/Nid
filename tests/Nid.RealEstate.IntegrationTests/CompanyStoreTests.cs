using Microsoft.EntityFrameworkCore;
using Nid.Core.Contracts;
using Nid.RealEstate.Contracts;
using Nid.RealEstate.Infrastructure.Persistence;
using Nid.TestSupport;
using NodaTime;
using Npgsql;

namespace Nid.RealEstate.IntegrationTests;

/// <summary>SCI spec, « Tables »: an SCI, its partners in their order and its statements by date, under one version.</summary>
public class CompanyStoreTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly CompanyPartner Alice = new(Guid.NewGuid(), PersonId.New(), null, 400);
    private static readonly CompanyPartner Bob = new(Guid.NewGuid(), PersonId.New(), null, 400);
    private static readonly CompanyPartner Paul = new(Guid.NewGuid(), null, "Paul", 200);

    private static CompanyStatement Statement(LocalDate on, params (CompanyPartner Partner, decimal Amount)[] owed)
        => new(Guid.NewGuid(), on, 300_000.5m, 100_000.25m, owed.ToDictionary(o => o.Partner.Id, o => o.Amount), "relevé");

    private async Task<(CompanyStore Store, ItemId Id, StoredCompany Stored)> NewAsync(CompanyStatement first)
    {
        var ct = TestContext.Current.CancellationToken;
        var store = new CompanyStore(PostgresFixture.NewRealEstateContext(await fixture.NewConnectionStringAsync()));
        var id = ItemId.New();
        await store.CreateAsync(id, "Maison", "note", [Paul, Alice, Bob], first, ct);
        return (store, id, (await store.FindAsync(id, ct))!);
    }

    private static void AssertSame(CompanyStatement expected, CompanyStatement actual)
    {
        Assert.Equal(expected with { Owed = actual.Owed }, actual);
        Assert.Equal(expected.Owed.OrderBy(o => o.Key), actual.Owed.OrderBy(o => o.Key));
    }

    [Fact]
    public async Task A_company_reads_back_whole_with_its_partners_in_order()
    {
        var ct = TestContext.Current.CancellationToken;
        var first = Statement(new LocalDate(2026, 6, 1), (Alice, 10_000.01m));
        var (store, id, stored) = await NewAsync(first);

        Assert.Equal((id, "Maison", "note"), (stored.ItemId, stored.HouseLabel, stored.Note));
        Assert.Equal([Paul, Alice, Bob], stored.Partners);
        AssertSame(first, Assert.Single(stored.Statements));
        Assert.NotEqual(0u, stored.Version);
        Assert.Null(await store.FindAsync(ItemId.New(), ct));
        Assert.Equal([id], (await store.FindManyAsync([id, ItemId.New()], ct)).Select(c => c.ItemId));
        await store.LockAsync(id, ct); // outside a transaction the lock is released at once: it must simply not fail
    }

    [Fact]
    public async Task An_update_matches_partners_by_id_and_a_removed_one_takes_their_sums_along()
    {
        var ct = TestContext.Current.CancellationToken;
        var (store, id, _) = await NewAsync(Statement(new LocalDate(2026, 6, 1), (Alice, 10_000m), (Paul, 500m)));
        await store.SaveStatementAsync(id, Statement(new LocalDate(2025, 6, 1), (Paul, 700m)), ct);
        var jeanne = new CompanyPartner(Guid.NewGuid(), null, "Jeanne", 1);

        await store.UpdateAsync(id, "Chalet", null, [Bob, Alice with { Shares = 500 }, jeanne], ct);

        var changed = (await store.FindAsync(id, ct))!;
        Assert.Equal(("Chalet", null), (changed.HouseLabel, changed.Note));
        Assert.Equal([Bob, Alice with { Shares = 500 }, jeanne], changed.Partners);
        Assert.Equal([new LocalDate(2025, 6, 1), new LocalDate(2026, 6, 1)], changed.Statements.Select(s => s.AsOf));
        Assert.Empty(changed.Statements[0].Owed);
        Assert.Equal([Alice.Id], changed.Statements[1].Owed.Keys);
    }

    [Fact]
    public async Task A_statement_is_added_replaced_and_deleted()
    {
        var ct = TestContext.Current.CancellationToken;
        var (store, id, _) = await NewAsync(Statement(new LocalDate(2026, 6, 1)));
        var second = Statement(new LocalDate(2025, 6, 1), (Alice, 1m), (Bob, 2m));
        await store.SaveStatementAsync(id, second, ct);

        var replaced = second with { HouseValue = 250_000m, Note = null, Owed = new Dictionary<Guid, decimal> { [Bob.Id] = 3m, [Paul.Id] = 4m } };
        await store.SaveStatementAsync(id, replaced, ct);
        AssertSame(replaced, (await store.FindAsync(id, ct))!.Statements[0]);

        await store.DeleteStatementAsync(id, second.Id, ct);
        Assert.Equal(new LocalDate(2026, 6, 1), Assert.Single((await store.FindAsync(id, ct))!.Statements).AsOf);
    }

    [Fact]
    public async Task Every_write_moves_the_version()
    {
        var ct = TestContext.Current.CancellationToken;
        var (store, id, stored) = await NewAsync(Statement(new LocalDate(2026, 6, 1)));
        var versions = new List<uint> { stored.Version };
        async Task SeenAsync() => versions.Add((await store.FindAsync(id, ct))!.Version);

        await store.UpdateAsync(id, stored.HouseLabel, stored.Note, [Paul, Alice, Bob with { Shares = 401 }], ct);
        await SeenAsync();
        var second = Statement(new LocalDate(2025, 6, 1));
        await store.SaveStatementAsync(id, second, ct);
        await SeenAsync();
        await store.DeleteStatementAsync(id, second.Id, ct);
        await SeenAsync();

        Assert.Equal(4, versions.Distinct().Count());
    }

    [Fact]
    public async Task Two_statements_never_share_a_date()
    {
        var (store, id, _) = await NewAsync(Statement(new LocalDate(2026, 6, 1)));

        var refused = await Assert.ThrowsAsync<DbUpdateException>(
            () => store.SaveStatementAsync(id, Statement(new LocalDate(2026, 6, 1)), TestContext.Current.CancellationToken));

        Assert.Equal(PostgresErrorCodes.UniqueViolation, ((PostgresException)refused.InnerException!).SqlState);
    }
}
