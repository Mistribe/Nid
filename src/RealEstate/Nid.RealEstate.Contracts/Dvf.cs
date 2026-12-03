using Nid.Core.Contracts;
using NodaTime;

namespace Nid.RealEstate.Contracts;

public static class DvfCodes
{
    public const string Disabled = "realestate.dvf_disabled";
    public const string NotEligible = "realestate.dvf_not_eligible";
    public const string NotOptedIn = "realestate.dvf_not_opted_in";
    public const string NoSurface = "realestate.dvf_no_surface";
    public const string NotEuro = "realestate.dvf_not_euro";
    public const string NotLocated = "realestate.dvf_not_located";
    public const string NotCovered = "realestate.dvf_not_covered";
    public const string NoSales = "realestate.dvf_no_sales";
    public const string TooFewSales = "realestate.dvf_too_few_sales";
    public const string InvalidDwelling = "realestate.invalid_dwelling";
    public const string GeocoderUnavailable = "realestate.geocoder_unavailable";
    public const string SyncRunning = "realestate.dvf_sync_running";
    public const string JobsDisabled = "realestate.dvf_jobs_disabled";
    public const string SourceUnavailable = "realestate.dvf_source_unavailable";
    public const string SourceMalformed = "realestate.dvf_source_malformed";
    public const string SourceRefused = "realestate.dvf_source_refused";
}

/// <summary>Public sales data (DVF) settings: bound from the <c>Dvf</c> section by the host, defaults otherwise.</summary>
public sealed class DvfOptions
{
    public string GeocoderUrl { get; set; } = "https://data.geopf.fr/geocodage/search";

    /// <summary>Below this score the geocoder's best match is too vague to trust.</summary>
    public decimal MinScore { get; set; } = 0.6m;

    /// <summary>When the weekly load runs (Quartz cron, UTC).</summary>
    public string Cron { get; set; } = "0 0 4 ? * MON";

    /// <summary>The data.gouv.fr dataset whose resources list the yearly files.</summary>
    public string MetadataUrl { get; set; } = "https://www.data.gouv.fr/api/1/datasets/5cc1b94a634f4165e96436c1/";

    /// <summary>How many yearly files are loaded, newest first.</summary>
    public int Years { get; set; } = 5;

    /// <summary>How long one yearly file may take, download and reading together.</summary>
    public TimeSpan FileTimeout { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>The most a yearly file may weigh, compressed (50 to 141 MB a year in 2026).</summary>
    public long MaxFileBytes { get; set; } = 512L * 1024 * 1024;

    /// <summary>How far a weekly suggestion must move from the latest valuation to be proposed (a fraction).</summary>
    public decimal Threshold { get; set; } = 0.03m;
}

/// <summary>One yearly file of the dataset: <c>LastModified</c> is its resource's, the signal that it changed; <c>Size</c> the announced one.</summary>
public sealed record DvfYearFile(int Year, Uri Url, Instant LastModified, long? Size);

/// <summary>The geocoder's best match for an address; <see cref="CityCode"/> is the INSEE commune code.</summary>
public sealed record GeocodeMatch(decimal Latitude, decimal Longitude, string Label, decimal Score, string CityCode);

/// <summary>Wire <c>flat</c> / <c>house</c> through <see cref="LoanWire"/>.</summary>
public enum Dwelling { Flat, House }

/// <summary>Where the geocoder put a property; <c>Address</c> is the text that was sent.</summary>
public sealed record PropertyLocation(decimal Latitude, decimal Longitude, string Label, decimal Score, string CityCode, string Address, Instant LocatedAt);

/// <summary>
/// A property's DVF block. <c>UnlocatedAddress</c> is the text last sent that found nothing (or scored below the minimum),
/// so it is not sent again.
/// </summary>
public sealed record PropertyDvf(bool OptedIn, PersonId? OptedInBy, Dwelling? Dwelling, PropertyLocation? Location, string? UnlocatedAddress)
{
    public static readonly PropertyDvf Off = new(false, null, null, null, null);
}

/// <summary>One single-dwelling sale of the public sales files: <c>MutationId</c> is the file's <c>id_mutation</c>, <c>Price</c> its <c>valeur_fonciere</c>.</summary>
public sealed record DvfSale(string MutationId, LocalDate SoldOn, string CommuneCode, Dwelling Dwelling, decimal SurfaceM2, int? Rooms, decimal Price, decimal Latitude, decimal Longitude);

/// <summary>The box and surfaces a valuation reads its candidate sales from: the widest circle, surfaces within the tolerance.</summary>
public sealed record DvfArea(Dwelling Dwelling, decimal MinSurface, decimal MaxSurface, decimal South, decimal North, decimal West, decimal East);

/// <summary>What a pass over a sales file kept, by département; <c>Stopped</c> when the caller asked to stop (<c>Sales</c> is then empty).</summary>
public sealed record DvfRead(IReadOnlyDictionary<string, IReadOnlyList<DvfSale>> Sales, bool Stopped);

public sealed record DvfRunPage(IReadOnlyList<DvfRunView> Items, int Total, int Page)
{
    public const int PageSize = 50;
}

public sealed record DvfSyncRequested(bool Requested);

/// <summary>« Recalculer »: <c>Created</c> is false when the same suggestion was already pending.</summary>
public sealed record DvfSuggested(bool Created);

/// <summary>One collection of the sales files, <c>realestate.dvf_run</c>; <c>Status</c> is <c>running</c>, <c>succeeded</c> or <c>failed</c>.</summary>
public sealed record DvfRunView(Guid Id, Instant StartedAt, Instant? FinishedAt, string Status, int Located, int Files, int Sales, string? Message);

/// <summary>What is stored for one département: the years loaded, their sales, and the date of the newest one.</summary>
public sealed record DvfDepartementView(string Code, IReadOnlyList<int> Years, int Sales, LocalDate? NewestSale);

public sealed record DvfDepartementList(IReadOnlyList<DvfDepartementView> Items);
