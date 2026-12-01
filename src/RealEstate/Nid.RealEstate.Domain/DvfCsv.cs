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
    public const int MaxLineChars = 64 * 1024;
    public const int CheckEvery = 100_000;

    private static readonly string[] Columns =
        ["id_mutation", "date_mutation", "nature_mutation", "valeur_fonciere", "code_commune", "code_departement", "type_local",
            "surface_reelle_bati", "nombre_pieces_principales", "longitude", "latitude"];

    public static TextReader Open(Stream gzipped) => new StreamReader(new GZipStream(gzipped, CompressionMode.Decompress, leaveOpen: true), Encoding.UTF8);

    public static async Task<DvfRead> ReadAsync(TextReader reader, IReadOnlySet<string> departements, Func<ValueTask<bool>> keepGoing, CancellationToken ct,
        long maxLines = MaxLines, int maxKept = MaxKeptSales, int checkEvery = CheckEvery)
    {
        var lines = new LineReader(reader);
        if (!await lines.NextAsync(ct)) throw new FormatException("DVF file is empty.");
        var names = lines.Line.ToString().TrimStart('\uFEFF').Split(',');
        var col = new Dictionary<string, int>();
        foreach (var name in Columns)
            col[name] = Array.IndexOf(names, name) is var i and >= 0 ? i : throw new FormatException($"DVF file has no column {name}.");
        var depCol = col["code_departement"];
        var needed = departements.ToArray();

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

        long count = 0;
        while (await lines.NextAsync(ct))
        {
            if (++count > maxLines) throw new FormatException("DVF file has too many lines.");
            if (count % checkEvery == 0 && !await keepGoing())
                return new DvfRead(new Dictionary<string, IReadOnlyList<DvfSale>>(), true);

            if (Needed(lines.Line.Span, depCol, needed) is not { } dep) continue;
            var line = lines.Line.ToString();

            var f = line.Split(',');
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

    /// <summary>The needed département a line belongs to, without allocating; null for any other (or a line too short to say).</summary>
    private static string? Needed(ReadOnlySpan<char> line, int depCol, string[] needed)
    {
        var field = Field(line, depCol);
        foreach (var d in needed)
            if (field.SequenceEqual(d)) return d;
        return null;
    }

    /// <summary>The <paramref name="index"/>th comma-separated field, without allocating.</summary>
    private static ReadOnlySpan<char> Field(ReadOnlySpan<char> span, int index)
    {
        for (var i = 0; i < index; i++)
        {
            var comma = span.IndexOf(',');
            if (comma < 0) return default;
            span = span[(comma + 1)..];
        }
        var end = span.IndexOf(',');
        return end < 0 ? span : span[..end];
    }

    /// <summary>Reads lines through <c>ReadAsync</c> (so the token reaches the network read) and refuses a line past <see cref="MaxLineChars"/>.</summary>
    private sealed class LineReader(TextReader reader)
    {
        private readonly char[] _buf = new char[MaxLineChars + 8192];
        private int _start, _end, _scanned;

        public ReadOnlyMemory<char> Line { get; private set; }

        public async ValueTask<bool> NextAsync(CancellationToken ct)
        {
            while (true)
            {
                var nl = Array.IndexOf(_buf, '\n', _scanned, _end - _scanned);
                if (nl >= 0)
                {
                    SetLine(nl);
                    _start = _scanned = nl + 1;
                    return true;
                }
                _scanned = _end;
                if (_end - _start > MaxLineChars) throw new FormatException("DVF file has a line that is too long.");
                if (_start > 0)
                {
                    Array.Copy(_buf, _start, _buf, 0, _end - _start);
                    _scanned -= _start;
                    _end -= _start;
                    _start = 0;
                }
                var n = await reader.ReadAsync(_buf.AsMemory(_end), ct);
                if (n == 0)
                {
                    if (_end == _start) return false;
                    SetLine(_end);
                    _start = _scanned = _end;
                    return true;
                }
                _end += n;
            }
        }

        private void SetLine(int stop)
        {
            if (stop - _start > MaxLineChars) throw new FormatException("DVF file has a line that is too long.");
            if (stop > _start && _buf[stop - 1] == '\r') stop--;
            Line = _buf.AsMemory(_start, stop - _start);
        }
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

            // Rows equal on type, surface and rooms are one dwelling (coordinates are per parcel: the first row's stand); another dwelling makes the sale not single.
            var row = string.Join('|', type, F("surface_reelle_bati"), F("nombre_pieces_principales"));
            if (_sale is not null) { Bad = row != _dwellingRow; return; }

            var date = LocalDatePattern.Iso.Parse(F("date_mutation"));
            var rooms = F("nombre_pieces_principales");
            if (!date.Success || !Num(F("valeur_fonciere"), out var price) || !Num(F("surface_reelle_bati"), out var surface)
                || price <= 0 || surface <= 0 || !Num(F("latitude"), out var lat) || !Num(F("longitude"), out var lon)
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
