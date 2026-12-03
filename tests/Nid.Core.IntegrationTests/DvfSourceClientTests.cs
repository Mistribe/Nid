using Nid.Platform;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using UnambitiousFx.Myelin;
using Nid.RealEstate.Contracts;
using Nid.RealEstate.Infrastructure.Dvf;
using NodaTime;

namespace Nid.Core.IntegrationTests;

/// <summary>The client behind stub handlers, or the host's guarded client over a fake resolver: no network, Nid's default hosts are the allowed ones.</summary>
public class DvfSourceClientTests
{
    private static readonly Uri FileUrl = new("https://static.data.gouv.fr/resources/dvf-exemple/full-2025.csv.gz");

    private sealed class StubHandler(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Requested { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requested.Add(request.RequestUri!);
            return Task.FromResult(respond());
        }
    }

    /// <summary>Answers loopback, which the connection handler refuses: no test ever connects.</summary>
    private sealed class LoopbackResolver : IHostResolver
    {
        public List<string> Asked { get; } = [];

        public Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct)
        {
            Asked.Add(host);
            return Task.FromResult(new[] { IPAddress.Loopback });
        }
    }

    private static StubHandler Serving(HttpStatusCode status, byte[]? body = null)
        => new(() => new HttpResponseMessage(status) { Content = new ByteArrayContent(body ?? []) });

    /// <summary>Nid's outbound options as the host registers them; <paramref name="operator"/> plays Program's <c>Outbound</c> section.</summary>
    private static IOptionsMonitor<MyelinOptions> Outbound(Action<MyelinOptions>? @operator = null)
    {
        var services = new ServiceCollection().AddMyelin(NidOutbound.Apply);
        if (@operator is not null) services.PostConfigure(@operator);
        return services.BuildServiceProvider().GetRequiredService<IOptionsMonitor<MyelinOptions>>();
    }

    private static DvfSourceClient Client(HttpMessageHandler metadata, HttpMessageHandler download, long maxFileBytes = 512L * 1024 * 1024)
        => Client(metadata, new HttpClient(download), maxFileBytes);

    private static DvfSourceClient Client(HttpMessageHandler metadata, HttpClient download, long maxFileBytes = 512L * 1024 * 1024)
        => new(new SafeHttpClient(new HttpMessageInvoker(metadata), NidOutbound.Options(), NullLogger<SafeHttpClient>.Instance),
            download, new DvfOptions { MaxFileBytes = maxFileBytes });

    private static DvfSourceClient Downloading(HttpMessageHandler download, long maxFileBytes = 512L * 1024 * 1024)
        => Client(Serving(HttpStatusCode.NotFound), download, maxFileBytes);

    /// <summary>The client the host builds, over Myelin's guarded handler, resolving through <paramref name="resolver"/>.</summary>
    private static DvfSourceClient Guarded(IHostResolver resolver, IOptionsMonitor<MyelinOptions>? outbound = null)
        => Client(Serving(HttpStatusCode.NotFound), DvfSourceClient.CreateDownloadClient(outbound ?? Outbound(), new DvfOptions(), resolver));

    private static DvfYearFile File(Uri? url = null, long? size = 1000) => new(2025, url ?? FileUrl, Instant.FromUtc(2026, 10, 1, 10, 0), size);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string FailureCode<T>(UnambitiousFx.Functional.Result<T> result) where T : notnull
    {
        Assert.True(result.TryGetFailure(out var failure));
        return failure!.Code;
    }

    [Fact]
    public async Task It_reads_the_year_files_from_the_metadata()
    {
        var metadata = Serving(HttpStatusCode.OK, System.IO.File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "vectors", "dvf", "metadata.json")));

        var result = await Client(metadata, Serving(HttpStatusCode.NotFound)).YearFilesAsync(Ct);

        Assert.True(result.TryGetValue(out var files));
        Assert.Equal([2026, 2025, 2024, 2023, 2022], files!.Select(f => f.Year));
        Assert.Equal(new DvfOptions().MetadataUrl, Assert.Single(metadata.Requested).AbsoluteUri);
    }

    [Fact]
    public async Task An_unreadable_metadata_is_malformed()
    {
        foreach (var body in new[] { "not json"u8.ToArray(), """{"resources":[]}"""u8.ToArray() })
            Assert.Equal(DvfCodes.SourceMalformed, FailureCode(await Client(Serving(HttpStatusCode.OK, body), Serving(HttpStatusCode.NotFound)).YearFilesAsync(Ct)));
    }

    [Fact]
    public async Task It_streams_the_file()
    {
        var bytes = new byte[3 * 1024 * 1024];
        Random.Shared.NextBytes(bytes);
        var source = new MemoryStream(bytes);
        var download = new StubHandler(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(source) });

        var result = await Downloading(download).OpenAsync(File(), Ct);

        Assert.True(result.TryGetValue(out var stream));
        Assert.Equal(0, source.Position); // headers only: the body was not buffered (ResponseHeadersRead)
        await using (stream)
        {
            var copy = new MemoryStream();
            await stream!.CopyToAsync(copy, Ct);
            Assert.Equal(bytes, copy.ToArray());
        }
        Assert.Equal(FileUrl, Assert.Single(download.Requested));
    }

    [Fact]
    public async Task A_host_off_the_list_is_refused_before_any_lookup()
    {
        var resolver = new LoopbackResolver();

        var result = await Guarded(resolver).OpenAsync(File(new Uri("https://files.data.gouv.fr/dvf-exemple/full-2025.csv.gz")), Ct);

        Assert.Equal(DvfCodes.SourceRefused, FailureCode(result));
        Assert.Empty(resolver.Asked);
    }

    [Fact]
    public async Task A_non_https_url_is_refused_before_any_lookup()
    {
        var resolver = new LoopbackResolver();

        foreach (var url in new[] { "http://static.data.gouv.fr/dvf-exemple/full-2025.csv.gz", "https://user:secret@static.data.gouv.fr/dvf-exemple/full-2025.csv.gz" })
            Assert.Equal(DvfCodes.SourceRefused, FailureCode(await Guarded(resolver).OpenAsync(File(new Uri(url)), Ct)));
        Assert.Empty(resolver.Asked);
    }

    [Fact]
    public async Task An_operator_allow_list_override_is_honoured()
    {
        var resolver = new LoopbackResolver();
        var client = Guarded(resolver, Outbound(o => o.AllowedHosts = ["*.mirror.example"]));

        var refused = await client.OpenAsync(File(), Ct);
        var mirrored = await client.OpenAsync(File(new Uri("https://dvf.mirror.example/full-2025.csv.gz")), Ct);

        Assert.Equal(DvfCodes.SourceRefused, FailureCode(refused)); // static.data.gouv.fr is no longer on the list
        Assert.Equal(DvfCodes.SourceRefused, FailureCode(mirrored)); // past the URL check, refused on its loopback address
        Assert.Equal("dvf.mirror.example", Assert.Single(resolver.Asked));
    }

    [Fact]
    public async Task A_bare_refusal_from_the_handler_is_refused()
    {
        var download = new StubHandler(() => throw new OutboundRefusedException(RefusalReasons.AddressRefused, FileUrl.Host));

        Assert.Equal(DvfCodes.SourceRefused, FailureCode(await Downloading(download).OpenAsync(File(), Ct)));
    }

    [Fact]
    public async Task A_redirect_is_not_followed()
    {
        // Myelin's handler returns a 3xx as it is (its own suite pins it); this pins what the client does with one.
        var download = new StubHandler(() => new HttpResponseMessage(HttpStatusCode.Found)
        {
            Headers = { Location = new Uri("https://elsewhere.example/full-2025.csv.gz") },
        });

        var result = await Downloading(download).OpenAsync(File(), Ct);

        Assert.True(result.TryGetFailure(out var failure));
        Assert.Equal(DvfCodes.SourceUnavailable, failure!.Code);
        Assert.Contains("elsewhere.example", failure.Message);
        Assert.Single(download.Requested);
    }

    [Fact]
    public async Task A_file_announced_over_the_cap_is_not_requested()
    {
        var download = Serving(HttpStatusCode.OK);

        var result = await Downloading(download, maxFileBytes: 1024).OpenAsync(File(size: 1025), Ct);

        Assert.Equal(DvfCodes.SourceMalformed, FailureCode(result));
        Assert.Empty(download.Requested);
    }

    [Fact]
    public async Task A_body_announced_over_the_cap_is_malformed()
    {
        var result = await Downloading(Serving(HttpStatusCode.OK, new byte[2048]), maxFileBytes: 1024).OpenAsync(File(size: null), Ct);

        Assert.Equal(DvfCodes.SourceMalformed, FailureCode(result));
    }

    [Fact]
    public async Task A_body_over_the_cap_is_malformed()
    {
        var download = new StubHandler(() =>
        {
            var content = new ByteArrayContent(new byte[2048]);
            content.Headers.ContentLength = null;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        });

        var result = await Downloading(download, maxFileBytes: 1024).OpenAsync(File(size: null), Ct);

        Assert.True(result.TryGetValue(out var stream));
        await using (stream)
            await Assert.ThrowsAsync<InvalidDataException>(() => stream!.CopyToAsync(Stream.Null, Ct));
    }

    [Fact]
    public async Task A_body_shorter_than_announced_is_an_io_error()
    {
        var download = new StubHandler(() =>
        {
            var content = new ByteArrayContent(new byte[500]);
            content.Headers.ContentLength = 1000;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        });

        var result = await Downloading(download).OpenAsync(File(), Ct);

        Assert.True(result.TryGetValue(out var stream));
        await using (stream)
            await Assert.ThrowsAsync<IOException>(() => stream!.CopyToAsync(Stream.Null, Ct));
    }

    [Fact]
    public async Task A_500_is_unavailable()
    {
        Assert.Equal(DvfCodes.SourceUnavailable, FailureCode(await Downloading(Serving(HttpStatusCode.InternalServerError)).OpenAsync(File(), Ct)));
        Assert.Equal(DvfCodes.SourceUnavailable, FailureCode(await Client(Serving(HttpStatusCode.InternalServerError), Serving(HttpStatusCode.NotFound)).YearFilesAsync(Ct)));
    }
}
