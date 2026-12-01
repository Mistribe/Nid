using Nid.RealEstate.Contracts;
using UnambitiousFx.Functional;

namespace Nid.RealEstate.Application;

/// <summary>Turns a postal address into coordinates through the outbound client; never throws, an empty <c>Maybe</c> is no match (<c>Result</c> does not take a nullable), a failure is <see cref="DvfCodes.GeocoderUnavailable"/>.</summary>
public interface IGeocoder
{
    Task<Result<Maybe<GeocodeMatch>>> LocateAsync(string address, CancellationToken ct);
}
