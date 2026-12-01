using Nid.RealEstate.Contracts;
using UnambitiousFx.Functional;

namespace Nid.RealEstate.Application;

/// <summary>Turns a postal address into coordinates through the outbound client; never throws, an empty <c>Maybe</c> is no match (<c>Result</c> does not take a nullable), a failure is <see cref="DvfCodes.GeocoderUnavailable"/>.</summary>
public interface IGeocoder
{
    Task<Result<Maybe<GeocodeMatch>>> LocateAsync(string address, CancellationToken ct);
}

/// <summary>The public sales files on data.gouv.fr; throws only when <c>ct</c> is cancelled, a failure carries a source code of <see cref="DvfCodes"/>.</summary>
public interface IDvfSource
{
    /// <summary>The newest <see cref="DvfOptions.Years"/> yearly files, newest first; none is <see cref="DvfCodes.SourceMalformed"/>.</summary>
    Task<Result<IReadOnlyList<DvfYearFile>>> YearFilesAsync(CancellationToken ct);

    /// <summary>
    /// The file's compressed body as a forward stream that owns the response. Reading it throws <see cref="InvalidDataException"/>
    /// past <see cref="DvfOptions.MaxFileBytes"/> and <see cref="IOException"/> when it ends before its <c>Content-Length</c>.
    /// </summary>
    Task<Result<Stream>> OpenAsync(DvfYearFile file, CancellationToken ct);
}
