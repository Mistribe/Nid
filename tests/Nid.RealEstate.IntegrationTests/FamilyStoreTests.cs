using Microsoft.EntityFrameworkCore;
using Nid.Core.Contracts;
using Nid.RealEstate.Contracts;
using Nid.RealEstate.Infrastructure.Persistence;
using Nid.TestSupport;
using NodaTime;

namespace Nid.RealEstate.IntegrationTests;

/// <summary>Succession spec, « Access and privacy »: a partner's family situation, under the SCI's version, gone with the partner.</summary>
public class FamilyStoreTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly CompanyPartner Alice = new(Guid.NewGuid(), PersonId.New(), null, 400);
    private static readonly CompanyPartner Paul = new(Guid.NewGuid(), null, "Paul", 200);
    private static readonly CompanyPartner Jeanne = new(Guid.NewGuid(), null, "Jeanne", 200);

    private static readonly FamilySituation OfPaul = new(FamilyUnion.Married, MarriageRegime.Community, true, false, true,
    [
        new(Guid.NewGuid(), FamilyLink.Partner, null, Jeanne.Id, null, new LocalDate(1960, 2, 29), false, [], null),
        new(Guid.NewGuid(), FamilyLink.Child, Alice.Person, null, null, null, true, [new(new LocalDate(2020, 1, 1), 1_000.01m, true), new(new LocalDate(2019, 1, 1), 2m, false)], null),
        new(Guid.NewGuid(), FamilyLink.NephewNiece, null, null, "Marc", null, false, [], 33.33m),
    ], 150_000.5m);

    private static readonly FamilySituation OfAlice = new(FamilyUnion.None, null, false, false, false,
        [new(Guid.NewGuid(), FamilyLink.Parent, null, Paul.Id, null, null, false, [], null)], null);

    private async Task<(RealEstateDbContext Db, CompanyStore Store, ItemId Id)> NewAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var db = PostgresFixture.NewRealEstateContext(await fixture.NewConnectionStringAsync());
        var store = new CompanyStore(db);
        var id = ItemId.New();
        await store.CreateAsync(id, "Maison", null, [Alice, Paul, Jeanne],
            new CompanyStatement(Guid.NewGuid(), new LocalDate(2026, 6, 1), 300_000m, 0m, new Dictionary<Guid, decimal>(), null), ct);
        return (db, store, id);
    }

    private static void AssertSame(FamilySituation expected, FamilySituation? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected with { Relatives = [] }, actual with { Relatives = expected.Relatives is [] ? actual.Relatives : [] });
        Assert.Equal(expected.Relatives.Count, actual.Relatives.Count);
        Assert.All(expected.Relatives.Zip(actual.Relatives), x =>
        {
            Assert.Equal(x.First with { Gifts = x.Second.Gifts }, x.Second);
            Assert.Equal(x.First.Gifts, x.Second.Gifts);
        });
    }

    private static async Task<int> RowsAsync(RealEstateDbContext db)
        => await db.PartnerFamilies.CountAsync() + await db.PartnerRelatives.CountAsync() + await db.PartnerGifts.CountAsync();

    [Fact]
    public async Task A_situation_reads_back_whole_and_is_replaced_then_deleted()
    {
        var ct = TestContext.Current.CancellationToken;
        var (db, store, id) = await NewAsync();
        var versions = new List<uint>();
        async Task SeenAsync() => versions.Add((await store.FindAsync(id, ct))!.Version);
        await SeenAsync();
        Assert.Null(await store.FindFamilyAsync(id, Paul.Id, ct));

        await store.SaveFamilyAsync(id, Paul.Id, OfPaul, ct);
        await SeenAsync();
        AssertSame(OfPaul, await store.FindFamilyAsync(id, Paul.Id, ct));
        Assert.Null(await store.FindFamilyAsync(id, Alice.Id, ct));
        Assert.Null(await store.FindFamilyAsync(ItemId.New(), Paul.Id, ct)); // another SCI's

        var single = OfPaul with { Union = FamilyUnion.None, Regime = null, Relatives = [OfPaul.Relatives[1] with { Id = Guid.NewGuid() }], OtherAssets = null };
        await store.SaveFamilyAsync(id, Paul.Id, single, ct);
        await SeenAsync();
        AssertSame(single, await store.FindFamilyAsync(id, Paul.Id, ct));

        await store.DeleteFamilyAsync(id, Paul.Id, ct);
        await SeenAsync();
        Assert.Null(await store.FindFamilyAsync(id, Paul.Id, ct));
        Assert.Equal(0, await RowsAsync(db));
        Assert.Equal(4, versions.Distinct().Count());
    }

    [Fact]
    public async Task A_partner_who_leaves_takes_their_situation_and_stays_a_name_in_the_others()
    {
        var ct = TestContext.Current.CancellationToken;
        var (db, store, id) = await NewAsync();
        await store.SaveFamilyAsync(id, Paul.Id, OfPaul, ct);
        await store.SaveFamilyAsync(id, Alice.Id, OfAlice, ct);

        await store.UpdateAsync(id, "Maison", null, [Alice, Jeanne], ct);

        Assert.Equal((1, 1, 0), (await db.PartnerFamilies.CountAsync(ct), await db.PartnerRelatives.CountAsync(ct), await db.PartnerGifts.CountAsync(ct)));
        var father = Assert.Single((await store.FindFamilyAsync(id, Alice.Id, ct))!.Relatives);
        Assert.Equal((null, "Paul"), (father.Partner, father.Name));
    }

    [Fact]
    public async Task A_child_named_in_a_situation_is_in_use()
    {
        var ct = TestContext.Current.CancellationToken;
        var (db, store, id) = await NewAsync();
        await store.SaveFamilyAsync(id, Paul.Id, OfPaul, ct);
        var part = new RealEstatePersonUsePart(db);

        Assert.Equal([new DeletionCount("family_situations", 1)], await part.UsesAsync(Alice.Person!.Value, ct));
        Assert.Equal([new DeletionCount("family_situations", 0)], await part.UsesAsync(PersonId.New(), ct));
    }
}
