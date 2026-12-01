using System.IO.Compression;
using System.Text;
using Nid.RealEstate.Contracts;
using Nid.RealEstate.Domain;
using NodaTime;

namespace Nid.RealEstate.Tests;

public class DvfCsvTests
{
    private static string VectorPath => Path.Combine(AppContext.BaseDirectory, "vectors", "dvf", "demo.csv");
    private static string Vector => File.ReadAllText(VectorPath);
    private static string[] VectorLines => File.ReadAllLines(VectorPath);
    private static readonly Func<ValueTask<bool>> Go = () => ValueTask.FromResult(true);

    private static Task<DvfRead> Read(string text, string[] departements, Func<ValueTask<bool>>? keepGoing = null, long maxLines = DvfCsv.MaxLines, int maxKept = DvfCsv.MaxKeptSales, int checkEvery = DvfCsv.CheckEvery)
        => DvfCsv.ReadAsync(new StringReader(text), departements.ToHashSet(), keepGoing ?? Go, CancellationToken.None, maxLines, maxKept, checkEvery);

    private static string[] Ids(DvfRead read, string departement) => [.. read.Sales[departement].Select(s => s.MutationId)];

    [Fact]
    public async Task Reads_the_demo_vector()
    {
        var read = await Read(Vector, ["69"]);

        Assert.False(read.Stopped);
        Assert.Equal(["2025-D1", "2025-D2", "2025-D10"], Ids(read, "69"));
        Assert.Equal(["69"], read.Sales.Keys);
        var d1 = read.Sales["69"][0];
        Assert.Equal(Dwelling.Flat, d1.Dwelling);
        Assert.Equal(45m, d1.SurfaceM2);
        Assert.Equal(2, d1.Rooms);
        Assert.Equal(180000m, d1.Price);
        Assert.Equal(45.7640m, d1.Latitude);
        Assert.Equal(4.8357m, d1.Longitude);
        Assert.Equal("69382", d1.CommuneCode);
        Assert.Equal(new LocalDate(2025, 1, 10), d1.SoldOn);
        Assert.Equal(Dwelling.House, read.Sales["69"][1].Dwelling);
    }

    [Fact]
    public async Task Keeps_each_needed_departement_apart()
    {
        var read = await Read(Vector, ["69", "13"]);

        Assert.Equal(3, read.Sales["69"].Count);
        Assert.Equal(["2025-M1"], Ids(read, "13"));
    }

    [Fact]
    public async Task A_sale_split_in_the_file_is_kept_once()
    {
        var lines = VectorLines;
        string[] Rows(string id) => [.. lines.Where(l => l.StartsWith($"2025-{id},"))];
        var text = string.Join('\n', [lines[0], .. Rows("D1"), .. Rows("D10"), .. Rows("D1").Take(1)]);

        var read = await Read(text, ["69"]);

        Assert.Equal(["2025-D1", "2025-D10"], Ids(read, "69"));
    }

    [Fact]
    public async Task Refuses_a_file_without_the_expected_columns()
    {
        var text = Vector.Replace("code_departement", "departement");

        await Assert.ThrowsAsync<FormatException>(() => Read(text, ["69"]));
    }

    [Fact]
    public async Task Stops_past_the_line_limit() => await Assert.ThrowsAsync<FormatException>(() => Read(Vector, ["69"], maxLines: 3));

    [Fact]
    public async Task Stops_past_the_kept_sales_limit() => await Assert.ThrowsAsync<FormatException>(() => Read(Vector, ["69"], maxKept: 2));

    [Fact]
    public async Task Stops_when_told_between_checks()
    {
        var calls = 0;
        var read = await Read(Vector, ["69"], () => ValueTask.FromResult(++calls < 2), checkEvery: 2);

        Assert.True(read.Stopped);
        Assert.Empty(read.Sales);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Reads_a_generated_file_without_holding_it()
    {
        var lines = VectorLines;
        var d1 = lines.Where(l => l.StartsWith("2025-D1,")).ToArray();
        var other = d1[0].Replace(",69,", ",01,");
        var stream = new GeneratedStream(lines[0], other, d1, 300_000);

        var read = await DvfCsv.ReadAsync(new StreamReader(stream, Encoding.UTF8), new HashSet<string> { "69" }, Go, CancellationToken.None);

        Assert.Equal(["2025-D1"], Ids(read, "69"));
        Assert.True(stream.ForwardOnly);
        Assert.True(stream.Chunks > 300_000);
    }

    [Fact]
    public async Task Opens_a_gzipped_stream()
    {
        var zipped = new MemoryStream();
        await using (var gzip = new GZipStream(zipped, CompressionLevel.Fastest, leaveOpen: true))
            await gzip.WriteAsync(File.ReadAllBytes(VectorPath), TestContext.Current.CancellationToken);
        zipped.Position = 0;

        var read = await DvfCsv.ReadAsync(DvfCsv.Open(zipped), new HashSet<string> { "69" }, Go, CancellationToken.None);

        Assert.Equal(["2025-D1", "2025-D2", "2025-D10"], Ids(read, "69"));
        Assert.True(zipped.CanRead);
    }

    /// <summary>Non-seekable stream producing the header, many other-département lines, then the sale's rows, on the fly.</summary>
    private sealed class GeneratedStream(string header, string other, string[] sale, int otherLines) : Stream
    {
        private readonly IEnumerator<byte[]> _chunks = Produce(header, other, sale, otherLines).GetEnumerator();
        private byte[] _current = [];
        private int _offset;

        public long Chunks { get; private set; }
        public bool ForwardOnly => !CanSeek;

        private static IEnumerable<byte[]> Produce(string header, string other, string[] sale, int otherLines)
        {
            yield return Encoding.UTF8.GetBytes(header + "\n");
            var line = Encoding.UTF8.GetBytes(other + "\n");
            for (var i = 0; i < otherLines; i++) yield return line;
            foreach (var l in sale) yield return Encoding.UTF8.GetBytes(l + "\n");
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_offset >= _current.Length)
            {
                if (!_chunks.MoveNext()) return 0;
                _current = _chunks.Current;
                _offset = 0;
                Chunks++;
            }
            var n = Math.Min(count, _current.Length - _offset);
            Array.Copy(_current, _offset, buffer, offset, n);
            _offset += n;
            return n;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
