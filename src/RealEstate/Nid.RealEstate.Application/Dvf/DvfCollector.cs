using System.Globalization;
using Nid.Core.Contracts;
using Nid.RealEstate.Contracts;
using Nid.RealEstate.Domain;
using NodaTime;
using UnambitiousFx.Functional;
using UnambitiousFx.Functional.Failures;
using Duration = NodaTime.Duration;

namespace Nid.RealEstate.Application.Dvf;

/// <summary>
/// #11: one load of the public sales files for the located properties, journaled as <c>IrlCollector</c> journals its runs. Each yearly
/// file is read once for every département needed, and only when data.gouv.fr published it again or a département is new; a year is
/// replaced only once its whole file was read. The collector never calls the geocoder itself: <see cref="PropertyLocator"/> does.
/// The départements whose sales changed then refresh their properties' suggestions (<see cref="DvfRefresh"/>).
/// </summary>
public sealed class DvfCollector(
    IDvfSource source, IDvfSaleStore sales, IDvfRunLog runs, IPropertyStore properties, PropertyLocator locator, IHouseholdSettings settings,
    DvfRefresh refresh, DvfOptions options, IClock clock)
{
    public const int RetentionDays = 400;

    public async Task<Result<DvfRunView>> CollectAsync(CancellationToken ct)
    {
        if (!(await settings.ReadAsync(ct)).DvfEnabled)
            return Result.Failure<DvfRunView>(new ConflictFailure("Public sales data is turned off for the household.") { Code = DvfCodes.Disabled });
        var run = await runs.TryStartAsync(ct);
        if (run is null)
            return Result.Failure<DvfRunView>(new ConflictFailure("A public sales load is already running.") { Code = DvfCodes.SyncRunning });

        int located = 0, files = 0, kept = 0;
        string? message = null;
        var failed = false;
        var interrupted = false;
        try
        {
            var pending = (await properties.ListDvfOptedInAsync(ct)).Where(Pending).Select(c => c.Item).ToList();
            foreach (var item in pending)
                await locator.LocateAsync(item, ct);
            var candidates = await properties.ListDvfOptedInAsync(ct);
            located = candidates.Count(c => pending.Contains(c.Item) && Current(c) is not null);

            var plan = DvfDepartements.Plan(candidates.Select(c => DvfDepartements.Of(Current(c)?.CityCode)).OfType<string>().Distinct());
            // A property still waiting for its location may be in a département loaded now: keep everything until it is settled.
            if (!candidates.Any(Pending))
                await sales.PurgeDepartementsAsync(plan.Load, ct);

            var listed = await source.YearFilesAsync(ct);
            if (listed.TryGetFailure(out var failure) || !listed.TryGetValue(out var yearFiles))
                (failed, message) = (true, failure?.Message);
            else if (yearFiles.Count == 0)
                (failed, message) = (true, "data.gouv.fr lists no yearly file.");
            else
            {
                // The window runs from the newest listed year back Years years: a year inside it that is not listed keeps its rows.
                var oldest = yearFiles.Max(f => f.Year) - options.Years + 1;
                await sales.PurgeYearsBeforeAsync(oldest, ct);
                var loads = await sales.LoadsAsync(ct);
                var missing = loads.Select(l => l.Year).Where(y => y >= oldest && yearFiles.All(f => f.Year != y)).Distinct().Order().ToList();
                List<string> failures = [];
                HashSet<string> refreshed = [];
                var stopped = false;

                foreach (var file in yearFiles.Where(f => f.Year >= oldest).OrderByDescending(f => f.Year))
                {
                    if (plan.Load.All(d => loads.Any(l => l.Departement == d && l.Year == file.Year && l.SourceVersion >= file.LastModified)))
                        continue;
                    if (!(await settings.ReadAsync(ct)).DvfEnabled)
                    {
                        stopped = true;
                        break;
                    }
                    var (read, reason) = await ReadAsync(file, plan.Load, ct);
                    if (reason is not null)
                    {
                        failures.Add($"{file.Year} ({reason})");
                        continue;
                    }
                    if (read!.Stopped)
                    {
                        stopped = true;
                        break;
                    }
                    foreach (var departement in plan.Load)
                    {
                        // Read again only for another département: this one's sales are the same.
                        if (!loads.Any(l => l.Departement == departement && l.Year == file.Year && l.SourceVersion >= file.LastModified))
                            refreshed.Add(departement);
                        kept += await sales.ReplaceAsync(departement, file.Year, read.Sales.GetValueOrDefault(departement) ?? [], file.LastModified, ct);
                    }
                    files++;
                }

                failed = !stopped && failures.Count > 0;
                List<string> parts = [];
                if (stopped) parts.Add("Stopped: DVF was turned off.");
                if (failures.Count > 0) parts.Add("Failed: " + string.Join(", ", failures) + ".");
                if (missing.Count > 0) parts.Add("Missing: " + string.Join(", ", missing) + ".");
                if (plan.NotCovered.Count > 0) parts.Add("Not covered: " + string.Join(", ", plan.NotCovered.Order(StringComparer.Ordinal)) + ".");
                else if (plan.Load.Count == 0) parts.Add("Nothing to load: no located property.");
                if (!stopped && refreshed.Count > 0)
                {
                    var done = await refresh.RunAsync(candidates, refreshed, ct);
                    if (done.Suggested > 0) parts.Add($"Suggested: {done.Suggested}.");
                    if (done.Unreviewable > 0) parts.Add($"No one can review: {done.Unreviewable}.");
                }
                message = parts.Count == 0 ? null : string.Join(" ", parts);
            }
        }
        catch (Exception) when (ct.IsCancellationRequested) // a shutdown may surface as an IOException of a cut read
        {
            (failed, interrupted, message) = (true, true, "The run was interrupted before it finished (host shutting down).");
        }
        catch (Exception e)
        {
            (failed, message) = (true, $"The run stopped on {e.GetType().Name}.");
        }

        var finished = run with
        {
            FinishedAt = clock.GetCurrentInstant(),
            Status = failed ? "failed" : "succeeded",
            Located = located,
            Files = files,
            Sales = kept,
            Message = message,
        };
        await runs.FinishAsync(finished, CancellationToken.None); // a cancelled run is still closed
        if (interrupted)
            ct.ThrowIfCancellationRequested();
        await runs.PurgeBeforeAsync(clock.GetCurrentInstant() - Duration.FromDays(RetentionDays), CancellationToken.None);
        return Result.Success(finished);
    }

    private static bool Pending(DvfCandidate c) => DvfRules.Eligible(c.Type) && DvfRules.NeedsGeocoding(c.Dvf, c.PostalAddress);

    private static PropertyLocation? Current(DvfCandidate c) => DvfRules.CurrentLocation(c.Type, c.Dvf, c.PostalAddress);

    /// <summary>
    /// One yearly file, download and reading under one deadline (<see cref="DvfOptions.FileTimeout"/>), its token down to every stream
    /// read. A failure is the short reason the run names; a cancellation of <paramref name="ct"/> goes up as it is.
    /// </summary>
    private async Task<(DvfRead? Read, string? Failure)> ReadAsync(DvfYearFile file, IReadOnlySet<string> departements, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(options.FileTimeout);
        Stream? stream = null;
        try
        {
            var opened = await source.OpenAsync(file, deadline.Token);
            if (opened.TryGetFailure(out var failure) || !opened.TryGetValue(out stream))
            {
                ct.ThrowIfCancellationRequested();
                // The source's own reason (an HTTP status, a redirect and its host), but the size cap in short.
                return (null, deadline.IsCancellationRequested ? TimedOut()
                    : failure?.Code == DvfCodes.SourceMalformed ? OverCap()
                    : failure?.Message.TrimEnd('.') ?? "unreachable");
            }
            using var reader = DvfCsv.Open(stream);
            return (await DvfCsv.ReadAsync(reader, departements, async () => (await settings.ReadAsync(deadline.Token)).DvfEnabled, deadline.Token), null);
        }
        catch (Exception e) when (e is (OperationCanceledException or IOException or HttpRequestException or InvalidDataException or FormatException)
                                  && !ct.IsCancellationRequested)
        {
            return (null, deadline.IsCancellationRequested ? TimedOut() : e switch
            {
                // GZipStream throws it too on a corrupt body: only past the cap is it the size.
                InvalidDataException when Position(stream) > options.MaxFileBytes => OverCap(),
                InvalidDataException or FormatException => "not a readable DVF file",
                _ => "cut off",
            });
        }
        finally
        {
            if (stream is not null)
                await stream.DisposeAsync();
        }
    }

    private string TimedOut() => options.FileTimeout >= TimeSpan.FromMinutes(1)
        ? string.Create(CultureInfo.InvariantCulture, $"timed out after {options.FileTimeout.TotalMinutes:0.#} min")
        : string.Create(CultureInfo.InvariantCulture, $"timed out after {options.FileTimeout.TotalSeconds:0.#} s");

    private string OverCap() => string.Create(CultureInfo.InvariantCulture, $"over {options.MaxFileBytes / (1024 * 1024)} MiB");

    private static long Position(Stream? stream)
    {
        try
        {
            return stream?.Position ?? 0;
        }
        catch (NotSupportedException)
        {
            return 0;
        }
    }
}
