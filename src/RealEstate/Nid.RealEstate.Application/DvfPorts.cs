using Nid.RealEstate.Contracts;
using NodaTime;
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

/// <summary>A département-year already stored: <c>SourceVersion</c> is the file's <c>last_modified</c> it was read at.</summary>
public sealed record DvfLoad(string Departement, int Year, Instant SourceVersion, int Sales);

public interface IDvfSaleStore
{
    Task<IReadOnlyList<DvfLoad>> LoadsAsync(CancellationToken ct);

    /// <summary>
    /// One transaction: the département's sales of <paramref name="year"/> are swapped for <paramref name="sales"/> and the load recorded,
    /// also when there is none. A sale a column cannot hold, or a repeated mutation, is left out (and not counted in the load).
    /// Answers the number of sales kept.
    /// </summary>
    Task<int> ReplaceAsync(string departement, int year, IReadOnlyList<DvfSale> sales, Instant sourceVersion, CancellationToken ct);

    /// <summary>Sales and loads of every département not in <paramref name="keep"/>.</summary>
    Task PurgeDepartementsAsync(IReadOnlySet<string> keep, CancellationToken ct);

    /// <summary>Sales and loads of the years before <paramref name="oldest"/>.</summary>
    Task PurgeYearsBeforeAsync(int oldest, CancellationToken ct);

    Task<IReadOnlyList<DvfDepartementView>> SummaryAsync(CancellationToken ct);

    /// <summary>At most <paramref name="cap"/> sales in the box, of the dwelling and the surfaces, nearest first (approximate distance to the centre), every département and year.</summary>
    Task<IReadOnlyList<DvfSale>> NearAsync(DvfArea area, decimal centreLatitude, decimal centreLongitude, CancellationToken ct, int cap = DvfSaleCaps.Near);
}

public static class DvfSaleCaps
{
    /// <summary>The nearest sales kept of a dense box: any radius the ladder picks lies inside them.</summary>
    public const int Near = 5_000;
}

/// <summary>Starts the <c>dvf-weekly</c> job now (Quartz in the host); <see cref="DvfCodes.JobsDisabled"/> when jobs are off.</summary>
public interface IDvfJobTrigger
{
    Task<Result> TriggerAsync(CancellationToken ct);
}

public interface IDvfRunLog
{
    /// <summary>Starts a run, or returns <c>null</c> when one is already running. A run still running past <c>FileTimeout × (Years + 1)</c> is closed as failed first.</summary>
    Task<DvfRunView?> TryStartAsync(CancellationToken ct);

    Task FinishAsync(DvfRunView run, CancellationToken ct);

    Task<bool> IsRunningAsync(CancellationToken ct);

    /// <summary>The most recent runs first.</summary>
    Task<IReadOnlyList<DvfRunView>> RecentAsync(int count, CancellationToken ct);

    /// <summary>One page of runs, newest first, and the total number of runs.</summary>
    Task<(IReadOnlyList<DvfRunView> Items, int Total)> PageAsync(int skip, int take, CancellationToken ct);

    /// <summary>Deletes finished runs started before <paramref name="before"/>.</summary>
    Task<int> PurgeBeforeAsync(Instant before, CancellationToken ct);
}
