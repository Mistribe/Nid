using System.Globalization;
using System.IO.Compression;
using System.Text;
using Nid.RealEstate.Contracts;
using NodaTime;
using NodaTime.Text;

namespace Nid.RealEstate.Domain;

/// <summary>
/// Streams a national DVF yearly file (Etalab geo-dvf CSV, sorted by département then mutation) and keeps the single-dwelling
/// sales of the départements asked for. Nothing but the kept sales is held.
/// </summary>
public static class DvfCsv
{
    public const long MaxLines = 20_000_000;
    public const int MaxKeptSales = 1_000_000;
    public const int CheckEvery = 10_000;

    private static readonly string[] Columns =
        ["id_mutation", "date_mutation", "nature_mutation", "valeur_fonciere", "code_commune", "code_departement", "type_local",
            "surface_reelle_bati", "nombre_pieces_principales", "longitude", "latitude"];

    public static TextReader Open(Stream gzipped) => new StreamReader(new GZipStream(gzipped, CompressionMode.Decompress, leaveOpen: true), Encoding.UTF8);

    public static async Task<DvfRead> ReadAsync(TextReader reader, IReadOnlySet<string> departements, Func<ValueTask<bool>> keepGoing, CancellationToken ct,
        long maxLines = MaxLines, int maxKept = MaxKeptSales, int checkEvery = CheckEvery)
    {
        var header = await reader.ReadLineAsync(ct) ?? throw new FormatException("DVF file is empty.");
        var names = header.Split(',');
        var col = new Dictionary<string, int>();
        foreach (var name in Columns)
            col[name] = Array.IndexOf(names, name) is var i and >= 0 ? i : throw new FormatException($"DVF file has no column {name}.");
        var depCol = col["code_departement"];

        var sales = new Dictionary<string, List<DvfSale>>();
        var ended = new HashSet<string>();
        var kept = 0;
        Group? group = null;

        void End()
        {
            if (group is null) return;
            ended.Add(group.Key);
            if (group.ToSale() is { } sale)
            {
                if (++kept > maxKept) throw new FormatException("DVF file keeps too many sales.");
                if (!sales.TryGetValue(group.Departement, out var list)) sales[group.Departement] = list = [];
                list.Add(sale);
            }
            group = null;
        }

        long lines = 0;
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (++lines > maxLines) throw new FormatException("DVF file has too many lines.");
            if (lines % checkEvery == 0 && !await keepGoing())
                return new DvfRead(new Dictionary<string, IReadOnlyList<DvfSale>>(), true);

            var departement = Field(line, depCol);
            if (departement.IsEmpty || !departements.Contains(departement.ToString())) continue;

            var f = line.Split(',');
            var dep = f[depCol];
            var key = dep + "/" + Field(line, col["id_mutation"]).ToString();
            if (group is null || group.Key != key)
            {
                End();
                if (ended.Contains(key)) continue; // met again after its group ended: the first stands
                group = new Group(key, dep);
            }
            if (f.Length != names.Length) group.Bad = true;
            else group.Add(f, col);
        }
        End();

        return new DvfRead(sales.ToDictionary(p => p.Key, p => (IReadOnlyList<DvfSale>)p.Value), false);
    }

    /// <summary>The <paramref name="index"/>th comma-separated field, without allocating.</summary>
    private static ReadOnlySpan<char> Field(string line, int index)
    {
        var span = line.AsSpan();
        for (var i = 0; i < index; i++)
        {
            var comma = span.IndexOf(',');
            if (comma < 0) return default;
            span = span[(comma + 1)..];
        }
        var end = span.IndexOf(',');
        return end < 0 ? span : span[..end];
    }

    private sealed class Group(string key, string departement)
    {
        private const string Dependance = "Dépendance";

        private DvfSale? _sale;
        private string _dwellingRow = "";

        public string Key { get; } = key;
        public string Departement { get; } = departement;
        public bool Bad { get; set; }

        public void Add(string[] f, Dictionary<string, int> col)
        {
            if (Bad) return;
            string F(string name) => f[col[name]];
            var type = F("type_local");
            if (F("nature_mutation") != "Vente" || type is not ("" or Dependance or "Maison" or "Appartement")) { Bad = true; return; }
            if (type is "" or Dependance) return;

            // A dwelling row repeated as it is (one per parcel) counts once; another dwelling makes the sale not single.
            var row = string.Join('|', type, F("surface_reelle_bati"), F("nombre_pieces_principales"), F("longitude"), F("latitude"), F("valeur_fonciere"));
            if (_sale is not null) { Bad = row != _dwellingRow; return; }

            var date = LocalDatePattern.Iso.Parse(F("date_mutation"));
            var rooms = F("nombre_pieces_principales");
            if (!date.Success || !Num(F("valeur_fonciere"), out var price) || !Num(F("surface_reelle_bati"), out var surface)
                || !Num(F("latitude"), out var lat) || !Num(F("longitude"), out var lon)
                || (rooms != "" && !int.TryParse(rooms, NumberStyles.None, CultureInfo.InvariantCulture, out _)))
            {
                Bad = true;
                return;
            }
            _dwellingRow = row;
            _sale = new DvfSale(F("id_mutation"), date.Value, F("code_commune"), type == "Maison" ? Dwelling.House : Dwelling.Flat, surface,
                rooms == "" ? null : int.Parse(rooms, CultureInfo.InvariantCulture), price, lat, lon);
        }

        public DvfSale? ToSale() => Bad ? null : _sale;

        private static bool Num(string s, out decimal value) =>
            decimal.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);
    }
}
