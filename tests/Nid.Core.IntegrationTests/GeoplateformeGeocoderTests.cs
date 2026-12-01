using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Nid.Platform;
using Nid.RealEstate.Contracts;
using Nid.RealEstate.Infrastructure.Dvf;
using UnambitiousFx.Myelin;

namespace Nid.Core.IntegrationTests;

/// <summary>The geocoder behind a stub handler: no network.</summary>
public class GeoplateformeGeocoderTests
{
    private const string Address = "10 rue de l'Exemple, 69002 Lyon";

    private sealed class StubHandler(HttpStatusCode status, string body = "{\"features\":[]}") : HttpMessageHandler
    {
        public List<Uri> Requested { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requested.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new HttpRequestException("down");
    }

    private static GeoplateformeGeocoder Client(HttpMessageHandler handler, MyelinOptions? outbound = null)
        => new(new SafeHttpClient(new HttpMessageInvoker(handler), outbound ?? NidOutbound.Options(), NullLogger<SafeHttpClient>.Instance),
            new DvfOptions());

    [Fact]
    public async Task It_asks_one_address_match()
    {
        var handler = new StubHandler(HttpStatusCode.OK);

        await Client(handler).LocateAsync(Address, TestContext.Current.CancellationToken);

        var uri = Assert.Single(handler.Requested);
        Assert.Equal("data.geopf.fr", uri.Host);
        Assert.Equal("/geocodage/search", uri.AbsolutePath);
        // Uri normalisation may leave ' unescaped, so the query is compared decoded.
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        Assert.Equal(Address, query["q"]);
        Assert.Equal("address", query["index"]);
        Assert.Equal("1", query["limit"]);
    }

    [Fact]
    public async Task It_reads_the_first_feature()
    {
        const string body = """{"features":[{"geometry":{"coordinates":[4.832,45.758]},"properties":{"label":"10 Rue de l'Exemple 69002 Lyon","score":0.93,"citycode":"69382"}}]}""";

        var result = await Client(new StubHandler(HttpStatusCode.OK, body)).LocateAsync(Address, TestContext.Current.CancellationToken);

        Assert.True(result.TryGetValue(out var maybe));
        Assert.True(maybe.Some(out var match));
        Assert.Equal(new GeocodeMatch(45.758m, 4.832m, "10 Rue de l'Exemple 69002 Lyon", 0.93m, "69382"), match);
    }

    [Fact]
    public async Task No_feature_is_none()
    {
        var result = await Client(new StubHandler(HttpStatusCode.OK)).LocateAsync(Address, TestContext.Current.CancellationToken);

        Assert.True(result.TryGetValue(out var maybe));
        Assert.True(maybe.IsNone);
    }

    [Theory]
    [InlineData("""{"features":[{"geometry":{"coordinates":[4.832,45.758]},"properties":{"label":"x","score":0.9}}]}""")]
    [InlineData("""{"features":[{"geometry":{"coordinates":[4.832,45.758]},"properties":{"label":"x","citycode":"69382"}}]}""")]
    [InlineData("""{"features":[{"geometry":{"coordinates":[4.832,45.758]},"properties":{"score":0.9,"citycode":"69382"}}]}""")]
    [InlineData("""{"features":[{"geometry":{},"properties":{"label":"x","score":0.9,"citycode":"69382"}}]}""")]
    [InlineData("""{"features":[{"geometry":{"coordinates":[4.832]},"properties":{"label":"x","score":0.9,"citycode":"69382"}}]}""")]
    public async Task A_feature_missing_a_field_is_none(string body)
    {
        var result = await Client(new StubHandler(HttpStatusCode.OK, body)).LocateAsync(Address, TestContext.Current.CancellationToken);

        Assert.True(result.TryGetValue(out var maybe));
        Assert.True(maybe.IsNone);
    }

    [Fact]
    public async Task Malformed_json_is_unavailable_without_the_address()
    {
        var result = await Client(new StubHandler(HttpStatusCode.OK, "{not json")).LocateAsync(Address, TestContext.Current.CancellationToken);

        Assert.True(result.TryGetFailure(out var failure));
        Assert.Equal(DvfCodes.GeocoderUnavailable, failure!.Code);
        Assert.DoesNotContain("Exemple", failure.Message);
        Assert.DoesNotContain("rue", failure.Message);
    }

    [Fact]
    public async Task An_oversized_body_is_unavailable()
    {
        // A valid match, read whole, would succeed: only the cap refuses it.
        var label = new string('x', GeoplateformeGeocoder.MaxBytes);
        var body = $$$"""{"features":[{"geometry":{"coordinates":[4.832,45.758]},"properties":{"label":"{{{label}}}","score":0.93,"citycode":"69382"}}]}""";

        var result = await Client(new StubHandler(HttpStatusCode.OK, body)).LocateAsync(Address, TestContext.Current.CancellationToken);

        Assert.True(result.TryGetFailure(out var failure));
        Assert.Equal(DvfCodes.GeocoderUnavailable, failure!.Code);
        Assert.DoesNotContain("Exemple", failure.Message);
    }

    [Fact]
    public async Task Http_500_is_unavailable()
    {
        var result = await Client(new StubHandler(HttpStatusCode.InternalServerError)).LocateAsync(Address, TestContext.Current.CancellationToken);

        Assert.True(result.TryGetFailure(out var failure));
        Assert.Equal(DvfCodes.GeocoderUnavailable, failure!.Code);
        Assert.DoesNotContain("Exemple", failure.Message);
    }

    [Fact]
    public async Task Network_error_is_unavailable()
    {
        var result = await Client(new ThrowingHandler()).LocateAsync(Address, TestContext.Current.CancellationToken);

        Assert.True(result.TryGetFailure(out var failure));
        Assert.Equal(DvfCodes.GeocoderUnavailable, failure!.Code);
    }

    [Fact]
    public async Task A_host_off_the_list_is_unavailable()
    {
        var handler = new StubHandler(HttpStatusCode.OK);
        var result = await Client(handler, new MyelinOptions { AllowedHosts = ["www.ecb.europa.eu"] }).LocateAsync(Address, TestContext.Current.CancellationToken);

        Assert.True(result.TryGetFailure(out var failure));
        Assert.Equal(DvfCodes.GeocoderUnavailable, failure!.Code);
        Assert.DoesNotContain("Exemple", failure.Message);
        Assert.DoesNotContain("rue", failure.Message);
        Assert.Empty(handler.Requested);
    }
}
