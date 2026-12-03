using System.Text.Json;
using System.Text.Json.Serialization;
using Nid.RealEstate.Application;
using Nid.RealEstate.Contracts;
using UnambitiousFx.Functional;
using UnambitiousFx.Functional.Failures;
using UnambitiousFx.Myelin;

namespace Nid.RealEstate.Infrastructure.Dvf;

public sealed partial class GeoplateformeGeocoder(SafeHttpClient http, DvfOptions options) : IGeocoder
{
    public const int MaxBytes = 64 * 1024;

    public async Task<Result<Maybe<GeocodeMatch>>> LocateAsync(string address, CancellationToken ct)
    {
        if (!Uri.TryCreate($"{options.GeocoderUrl}?q={Uri.EscapeDataString(address)}&index=address&limit=1", UriKind.Absolute, out var url))
            return Fail("The geocoder URL is not valid.");
        try
        {
            var response = await http.GetAsync(url, MaxBytes, ct);
            if ((int)response.Status is < 200 or > 299)
                return Fail($"{url.Host} answered HTTP {(int)response.Status}.");
            var feature = JsonSerializer.Deserialize(response.Body, GeocoderJson.Default.Answer)?.Features?.FirstOrDefault();
            return Result.Success(feature is { Geometry.Coordinates: [var lon, var lat], Properties: { Label: { } label, Score: { } score, CityCode: { } city } }
                ? Maybe.Some(new GeocodeMatch(lat, lon, label, score, city))
                : Maybe.None<GeocodeMatch>());
        }
        catch (OutboundRefusedException refused)
        {
            return Fail($"{url.Host} was refused ({refused.Reason}).");
        }
        catch (Exception e) when (e is HttpRequestException or IOException or JsonException
                                   || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return Fail($"{url.Host} could not be reached or understood ({e.GetType().Name}).");
        }
    }

    private static Result<Maybe<GeocodeMatch>> Fail(string message)
        => Result.Failure<Maybe<GeocodeMatch>>(new Failure(DvfCodes.GeocoderUnavailable, message, null));

    internal sealed record Answer(List<Feature>? Features);
    internal sealed record Feature(Geometry? Geometry, Props? Properties);
    internal sealed record Geometry(List<decimal>? Coordinates);
    internal sealed record Props(
        string? Label, decimal? Score,
        [property: JsonPropertyName("citycode")] string? CityCode);

    [JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
    [JsonSerializable(typeof(Answer))]
    internal sealed partial class GeocoderJson : JsonSerializerContext;
}
