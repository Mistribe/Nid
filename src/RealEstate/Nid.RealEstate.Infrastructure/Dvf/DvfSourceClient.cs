using System.Text.Json;
using Microsoft.Extensions.Options;
using Nid.RealEstate.Application;
using Nid.RealEstate.Contracts;
using Nid.RealEstate.Domain;
using UnambitiousFx.Functional;
using UnambitiousFx.Functional.Failures;
using UnambitiousFx.Myelin;

namespace Nid.RealEstate.Infrastructure.Dvf;

/// <summary>
/// The metadata through <see cref="SafeHttpClient"/> (it reads whole bodies), each yearly file streamed through
/// <paramref name="download"/>: an <see cref="HttpClient"/> over <c>MyelinHandler.Create(null)</c> outside tests (public
/// addresses only, DNS-rebinding safe, no proxy, no redirect followed), each URL first checked against the current
/// <paramref name="outbound"/> options. Messages name the host and the status only.
/// </summary>
public sealed class DvfSourceClient(SafeHttpClient metadata, HttpClient download, IOptionsMonitor<MyelinOptions> outbound, DvfOptions options) : IDvfSource
{
    public const int MaxMetadataBytes = 1024 * 1024;

    public async Task<Result<IReadOnlyList<DvfYearFile>>> YearFilesAsync(CancellationToken ct)
    {
        if (!Uri.TryCreate(options.MetadataUrl, UriKind.Absolute, out var url))
            return Fail<IReadOnlyList<DvfYearFile>>(DvfCodes.SourceMalformed, "The metadata URL is not valid.");
        try
        {
            var response = await metadata.GetAsync(url, MaxMetadataBytes, ct);
            if ((int)response.Status is < 200 or > 299)
                return Fail<IReadOnlyList<DvfYearFile>>(DvfCodes.SourceUnavailable, $"{url.Host} answered HTTP {(int)response.Status}.");
            var files = DvfMetadata.YearFiles(response.Body, options.Years);
            return files.Count == 0
                ? Fail<IReadOnlyList<DvfYearFile>>(DvfCodes.SourceMalformed, $"{url.Host} lists no yearly file.")
                : Result.Success(files);
        }
        catch (OutboundRefusedException refused) when (refused.Reason == RefusalReasons.TooLarge)
        {
            return Fail<IReadOnlyList<DvfYearFile>>(DvfCodes.SourceMalformed, $"{url.Host} sent more than {MaxMetadataBytes} bytes.");
        }
        catch (OutboundRefusedException refused)
        {
            return Fail<IReadOnlyList<DvfYearFile>>(DvfCodes.SourceRefused, refused.Message);
        }
        catch (JsonException)
        {
            return Fail<IReadOnlyList<DvfYearFile>>(DvfCodes.SourceMalformed, $"{url.Host} sent unreadable metadata.");
        }
        catch (Exception e) when (e is HttpRequestException or IOException
                                   || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return Fail<IReadOnlyList<DvfYearFile>>(DvfCodes.SourceUnavailable, $"{url.Host} could not be reached ({e.GetType().Name}).");
        }
    }

    public async Task<Result<Stream>> OpenAsync(DvfYearFile file, CancellationToken ct)
    {
        var host = file.Url.Host;
        if (file.Size > options.MaxFileBytes)
            return Fail<Stream>(DvfCodes.SourceMalformed, $"{host} announces {file.Size} bytes, over {options.MaxFileBytes}.");
        var settings = outbound.CurrentValue;
        if (RefusalOf(file.Url, settings) is { } reason)
            return Fail<Stream>(DvfCodes.SourceRefused, $"{host} was refused ({reason}).");
        HttpResponseMessage? response = null;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, file.Url);
            if (!string.IsNullOrEmpty(settings.UserAgent))
                request.Headers.TryAddWithoutValidation("User-Agent", settings.UserAgent);
            response = await download.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            var status = (int)response.StatusCode;
            if (status is >= 300 and <= 399)
                return Fail<Stream>(DvfCodes.SourceUnavailable,
                    $"{host} answered HTTP {status} to {(response.Headers.Location is { } to ? new Uri(file.Url, to).Host : "no location")}, not followed.");
            if (status is < 200 or > 299)
                return Fail<Stream>(DvfCodes.SourceUnavailable, $"{host} answered HTTP {status}.");
            if (response.Content.Headers.ContentLength > options.MaxFileBytes)
                return Fail<Stream>(DvfCodes.SourceMalformed, $"{host} sends {response.Content.Headers.ContentLength} bytes, over {options.MaxFileBytes}.");
            var body = new Body(await response.Content.ReadAsStreamAsync(ct), response, options.MaxFileBytes);
            response = null; // the stream owns it now
            return Result.Success<Stream>(body);
        }
        catch (HttpRequestException e) when (e.InnerException is OutboundRefusedException refused)
        {
            return Fail<Stream>(DvfCodes.SourceRefused, refused.Message);
        }
        catch (Exception e) when (e is HttpRequestException or IOException
                                   || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return Fail<Stream>(DvfCodes.SourceUnavailable, $"{host} could not be reached ({e.GetType().Name}).");
        }
        finally
        {
            response?.Dispose();
        }
    }

    /// <summary>Myelin's URL checks, its reasons: HTTPS, no credentials, the allow-list (empty allows all; <c>*.x</c> matches x's subdomains).</summary>
    // ponytail: Myelin 1.2 keeps MyelinPolicyHandler internal; swap this check for it once Myelin exposes it (UnambitiousFx/Myelin issue to come).
    private static string? RefusalOf(Uri url, MyelinOptions settings)
    {
        if (!url.IsAbsoluteUri || url.Scheme != Uri.UriSchemeHttps) return RefusalReasons.NotHttps;
        if (!string.IsNullOrEmpty(url.UserInfo)) return RefusalReasons.UserInfo;
        var host = url.IdnHost;
        return settings.AllowedHosts.Length == 0 || settings.AllowedHosts.Any(allowed => allowed.StartsWith("*.", StringComparison.Ordinal)
            ? host.EndsWith(allowed[1..], StringComparison.OrdinalIgnoreCase)
            : string.Equals(host, allowed, StringComparison.OrdinalIgnoreCase))
            ? null
            : RefusalReasons.HostNotAllowed;
    }

    private static Result<T> Fail<T>(string code, string message) where T : notnull => Result.Failure<T>(new Failure(code, message, null));

    /// <summary>The response body, counted: past the cap it is <see cref="InvalidDataException"/>, short of its <c>Content-Length</c> an <see cref="IOException"/>.</summary>
    private sealed class Body(Stream inner, HttpResponseMessage response, long max) : Stream
    {
        private readonly long? announced = response.Content.Headers.ContentLength;
        private long read;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => read; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Counted(inner.Read(buffer, offset, count), count);

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => Counted(await inner.ReadAsync(buffer, cancellationToken), buffer.Length);

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        private int Counted(int n, int asked)
        {
            read += n;
            if (read > max)
                throw new InvalidDataException($"The file is over {max} bytes.");
            if (n == 0 && asked > 0 && read < announced)
                throw new IOException($"The file ended after {read} of {announced} bytes.");
            return n;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
                response.Dispose();
            }
            base.Dispose(disposing);
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
