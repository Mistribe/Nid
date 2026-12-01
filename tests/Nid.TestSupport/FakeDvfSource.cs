using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;
using Nid.RealEstate.Application;
using Nid.RealEstate.Contracts;
using NodaTime;
using UnambitiousFx.Functional;
using UnambitiousFx.Functional.Failures;

namespace Nid.TestSupport;

/// <summary>Serves gzipped yearly files from memory (a test sets them from <c>tests/vectors/dvf/</c>); never touches the network.</summary>
public sealed class FakeDvfSource : IDvfSource
{
    // A row of the vector's shape in département 01 (a neighbour of 69) that keeps nothing: an exchange, not a sale.
    private const string Filler = "F{0},{1}-01-02,000001,Echange,1000.00,1,,RUE DU TEST,,01000,01053,Ville,01,,,01053000A0001,,,,,,,,,,,,,0,,Maison,90,4,,,,,,5.2250,46.2050";

    private readonly ConcurrentDictionary<int, byte[]> bodies = new();
    private readonly ConcurrentDictionary<int, (string Code, string Message)> failOpen = new();
    private readonly ConcurrentDictionary<int, int> cutAfter = new();
    private readonly ConcurrentDictionary<int, bool> slow = new();
    private readonly ConcurrentDictionary<int, Func<Task>> midway = new();

    /// <summary>What <see cref="YearFilesAsync"/> lists, newest first once served; a test may remove a year to drop it from the metadata.</summary>
    public List<DvfYearFile> Files { get; } = [];

    /// <summary>When set, listing the yearly files fails with this code.</summary>
    public string? FailWith { get; set; }

    /// <summary>Every year opened, in order.</summary>
    public ConcurrentQueue<int> Opened { get; } = new();

    /// <summary>What every test host uses unless a test serves files: nothing is listed nor served.</summary>
    public static FakeDvfSource Offline() => new() { FailWith = DvfCodes.SourceUnavailable };

    /// <summary>Serves <paramref name="csvLines"/> (header included) as the year's file, published at <paramref name="lastModified"/>.</summary>
    public void Serve(int year, Instant lastModified, params string[] csvLines) => Put(year, lastModified, string.Join('\n', csvLines) + "\n");

    /// <summary>Serves <c>tests/vectors/dvf/demo.csv</c> as <paramref name="year"/>'s file, with <paramref name="fillerLines"/> rows of département 01 first.</summary>
    public void ServeVector(int year, Instant lastModified, int fillerLines = 0)
    {
        var lines = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "vectors", "dvf", "demo.csv")).Select(l => l.Replace("2025-", $"{year}-"));
        var filler = Enumerable.Range(0, fillerLines).Select(i => string.Format(Filler, i, year));
        Put(year, lastModified, string.Join('\n', lines.Take(1).Concat(filler).Concat(lines.Skip(1))) + "\n");
    }

    /// <summary>Opening the year's file fails with <paramref name="code"/> and <paramref name="message"/>, as the client words it.</summary>
    public void FailOpen(int year, string code, string message = "Fake source failure.") => failOpen[year] = (code, message);

    /// <summary>The year's body throws <see cref="IOException"/> after <paramref name="bytes"/> bytes, as a connection cut mid-stream.</summary>
    public void CutAfter(int year, int bytes) => cutAfter[year] = bytes;

    /// <summary>Every read of the year's body waits until its token is cancelled.</summary>
    public void Slow(int year) => slow[year] = true;

    /// <summary>Runs <paramref name="action"/> once, when half the year's body has been read.</summary>
    public void Midway(int year, Func<Task> action) => midway[year] = action;

    public Task<Result<IReadOnlyList<DvfYearFile>>> YearFilesAsync(CancellationToken ct)
    {
        if (FailWith is { } code)
            return Task.FromResult(Result.Failure<IReadOnlyList<DvfYearFile>>(new Failure(code, "Fake source failure.", null)));
        lock (Files)
            return Task.FromResult(Result.Success<IReadOnlyList<DvfYearFile>>(Files.OrderByDescending(f => f.Year).ToList()));
    }

    public Task<Result<Stream>> OpenAsync(DvfYearFile file, CancellationToken ct)
    {
        Opened.Enqueue(file.Year);
        if (failOpen.TryGetValue(file.Year, out var failure))
            return Task.FromResult(Result.Failure<Stream>(new Failure(failure.Code, failure.Message, null)));
        if (!bodies.TryGetValue(file.Year, out var body))
            return Task.FromResult(Result.Failure<Stream>(new Failure(DvfCodes.SourceUnavailable, "Fake source failure.", null)));
        return Task.FromResult(Result.Success<Stream>(new Served(body, cutAfter.TryGetValue(file.Year, out var cut) ? cut : null,
            slow.ContainsKey(file.Year), midway.TryRemove(file.Year, out var action) ? action : null)));
    }

    /// <summary>Serving a year again clears what was set on it before (cut, slow, failure, midway).</summary>
    private void Put(int year, Instant lastModified, string csv)
    {
        using var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionLevel.Fastest))
            gzip.Write(Encoding.UTF8.GetBytes(csv));
        var body = compressed.ToArray();
        bodies[year] = body;
        failOpen.TryRemove(year, out _);
        cutAfter.TryRemove(year, out _);
        slow.TryRemove(year, out _);
        midway.TryRemove(year, out _);
        lock (Files)
        {
            Files.RemoveAll(f => f.Year == year);
            Files.Add(new DvfYearFile(year, new Uri($"https://static.data.gouv.fr/test/full-{year}.csv.gz"), lastModified, body.Length));
            Files.Sort((a, b) => b.Year.CompareTo(a.Year));
        }
    }

    private sealed class Served(byte[] body, int? cutAfter, bool slow, Func<Task>? midway) : Stream
    {
        private readonly MemoryStream inner = new(body, writable: false);
        private Func<Task>? midway = midway;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => inner.Position; set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (slow)
                await Task.Delay(Timeout.Infinite, cancellationToken);
            if (midway is { } action && inner.Position >= body.Length / 2)
            {
                midway = null;
                await action();
            }
            var room = cutAfter is { } cut ? (int)Math.Min(buffer.Length, cut - inner.Position) : buffer.Length;
            if (room <= 0 && buffer.Length > 0)
                throw new IOException("Fake connection cut.");
            return inner.Read(buffer.Span[..room]);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
