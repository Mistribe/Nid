using Microsoft.EntityFrameworkCore;
using Nid.RealEstate.Application;
using Nid.RealEstate.Contracts;
using NodaTime;

namespace Nid.RealEstate.Infrastructure.Persistence;

public sealed class DvfSaleStore(RealEstateDbContext db, IClock clock) : IDvfSaleStore
{
    private const int ChunkSize = 5_000;

    public async Task<IReadOnlyList<DvfLoad>> LoadsAsync(CancellationToken ct)
        => (await db.DvfLoads.AsNoTracking().OrderBy(l => l.Departement).ThenBy(l => l.Year).ToListAsync(ct))
            .Select(l => new DvfLoad(l.Departement, l.Year, l.SourceVersion, l.Sales)).ToList();

    public async Task<int> ReplaceAsync(string departement, int year, IReadOnlyList<DvfSale> sales, Instant sourceVersion, CancellationToken ct)
    {
        // ChangeTracker.Clear() below is safe in the collector's scope: the locator's writes are saved before, every other read is AsNoTracking.
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await db.DvfSales.Where(s => s.Departement == departement && s.Year == year).ExecuteDeleteAsync(ct);

        // The reader lets any positive value through: one the columns cannot hold, or a repeated mutation, would fail the whole year.
        var seen = new HashSet<string>();
        var kept = 0;
        LocalDate? newest = null;
        foreach (var chunk in sales.Where(Fits).Where(s => seen.Add(s.MutationId)).Chunk(ChunkSize))
        {
            db.DvfSales.AddRange(chunk.Select(s => new DvfSaleRow
            {
                MutationId = s.MutationId, Departement = departement, Year = (short)year, SoldOn = s.SoldOn, CommuneCode = s.CommuneCode,
                Dwelling = LoanWire.Of(s.Dwelling), SurfaceM2 = s.SurfaceM2, Rooms = (short?)s.Rooms, Price = s.Price,
                Latitude = s.Latitude, Longitude = s.Longitude,
            }));
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            kept += chunk.Length;
            newest = chunk.Select(c => c.SoldOn).Append(newest ?? LocalDate.MinIsoValue).Max();
        }

        var load = await db.DvfLoads.FirstOrDefaultAsync(l => l.Departement == departement && l.Year == year, ct);
        if (load is null)
            db.DvfLoads.Add(load = new DvfLoadRow { Departement = departement, Year = year });
        load.SourceVersion = sourceVersion;
        load.LoadedAt = clock.GetCurrentInstant();
        load.Sales = kept;
        load.NewestSale = newest;
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        if (transaction is not null) await transaction.CommitAsync(ct);
        return kept;
    }

    /// <summary>Within numeric(14,2), numeric(9,2), numeric(9,6), smallint and a smallint year.</summary>
    private static bool Fits(DvfSale s)
        => s.Price < 1e12m && s.SurfaceM2 < 1e7m && Math.Abs(s.Latitude) < 1000m && Math.Abs(s.Longitude) < 1000m && s.Rooms is null or (>= 0 and <= short.MaxValue);

    public async Task PurgeDepartementsAsync(IReadOnlySet<string> keep, CancellationToken ct)
    {
        var kept = keep.ToList();
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await db.DvfSales.Where(s => !kept.Contains(s.Departement)).ExecuteDeleteAsync(ct);
        await db.DvfLoads.Where(l => !kept.Contains(l.Departement)).ExecuteDeleteAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
    }

    public async Task PurgeYearsBeforeAsync(int oldest, CancellationToken ct)
    {
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await db.DvfSales.Where(s => s.Year < oldest).ExecuteDeleteAsync(ct);
        await db.DvfLoads.Where(l => l.Year < oldest).ExecuteDeleteAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
    }

    public async Task<IReadOnlyList<DvfDepartementView>> SummaryAsync(CancellationToken ct)
    {
        var loads = await db.DvfLoads.AsNoTracking().Select(l => new { l.Departement, l.Year, l.Sales, l.NewestSale }).ToListAsync(ct);
        return loads.GroupBy(l => l.Departement).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new DvfDepartementView(g.Key, g.Select(l => l.Year).Order().ToList(), g.Sum(l => l.Sales),
                g.Max(l => l.NewestSale))).ToList();
    }

    public async Task<IReadOnlyList<DvfSale>> NearAsync(DvfArea area, decimal centreLatitude, decimal centreLongitude, CancellationToken ct, int cap = DvfSaleCaps.Near)
    {
        var dwelling = LoanWire.Of(area.Dwelling);
        var cos = Math.Cos((double)centreLatitude * Math.PI / 180);
        var cos2 = (decimal)(cos * cos); // a degree of longitude is cos(latitude) as long as a degree of latitude
        var rows = await db.DvfSales.AsNoTracking()
            .Where(s => s.Dwelling == dwelling && s.Latitude >= area.South && s.Latitude <= area.North && s.Longitude >= area.West && s.Longitude <= area.East
                        && s.SurfaceM2 >= area.MinSurface && s.SurfaceM2 <= area.MaxSurface)
            .OrderBy(s => (s.Latitude - centreLatitude) * (s.Latitude - centreLatitude) + (s.Longitude - centreLongitude) * (s.Longitude - centreLongitude) * cos2)
            .ThenBy(s => s.MutationId).ThenBy(s => s.Departement).ThenBy(s => s.Year)
            .Take(cap)
            .ToListAsync(ct);
        return rows.Select(r => new DvfSale(r.MutationId, r.SoldOn, r.CommuneCode, area.Dwelling, r.SurfaceM2, r.Rooms, r.Price, r.Latitude, r.Longitude)).ToList();
    }
}
