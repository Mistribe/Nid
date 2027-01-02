using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Nid.Tax.Application;
using Nid.Tax.Contracts;

namespace Nid.Tax.Infrastructure.Persistence;

/// <summary>A year's applied withholding rates as one camelCase JSON document, as <see cref="TaxProfileStore"/> keeps the profile.</summary>
public sealed partial class TaxWithholdingStore(TaxDbContext db) : ITaxWithholdingStore
{
    [JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
    [JsonSerializable(typeof(IReadOnlyList<WithholdingRateChange>))]
    private sealed partial class WithholdingJson : JsonSerializerContext;

    public async Task<StoredWithholding?> FindAsync(int year, CancellationToken ct)
        => await db.TaxWithholdings.AsNoTracking().FirstOrDefaultAsync(w => w.Year == year, ct) is { } row
            ? new StoredWithholding(JsonSerializer.Deserialize(row.Data, WithholdingJson.Default.IReadOnlyListWithholdingRateChange) ?? [], row.Version)
            : null;

    public async Task<bool> SaveAsync(int year, IReadOnlyList<WithholdingRateChange> changes, uint? version, CancellationToken ct)
    {
        var row = await db.TaxWithholdings.FirstOrDefaultAsync(w => w.Year == year, ct);
        if ((row is null) != (version is null))
            return false;
        if (row is null)
            db.TaxWithholdings.Add(row = new TaxWithholdingRow { Year = year });
        else
            db.Entry(row).Property(r => r.Version).OriginalValue = version!.Value;
        row.Data = JsonSerializer.Serialize(changes, WithholdingJson.Default.IReadOnlyListWithholdingRateChange);
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException e) when (e is DbUpdateConcurrencyException || e.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            return false; // a stale version, or the year's first rates saved twice at once
        }
    }
}
