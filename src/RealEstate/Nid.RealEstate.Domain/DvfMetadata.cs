using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Nid.RealEstate.Contracts;
using NodaTime;

namespace Nid.RealEstate.Domain;

/// <summary>
/// Picks the yearly files out of the data.gouv.fr dataset metadata: the resources titled <c>DVF yyyy</c> (an optional
/// <c>(… semestre)</c> after it counts as that year) on <c>https://static.data.gouv.fr</c> ending <c>.csv.gz</c>. Never the
/// single file, the documentation link or the archive folder.
/// </summary>
public static partial class DvfMetadata
{
    [GeneratedRegex(@"^\s*DVF\s+([0-9]{4})(\s*\([^)]*\))?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex YearTitle();

    /// <summary>The newest <paramref name="years"/> years, newest first; for two resources of one year, the newer one.</summary>
    /// <exception cref="JsonException">The metadata is not readable JSON.</exception>
    public static IReadOnlyList<DvfYearFile> YearFiles(ReadOnlySpan<byte> json, int years)
    {
        var reader = new Utf8JsonReader(json);
        using var document = JsonDocument.ParseValue(ref reader);
        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("resources", out var resources) || resources.ValueKind != JsonValueKind.Array)
            return [];
        var newest = new Dictionary<int, DvfYearFile>();
        foreach (var resource in resources.EnumerateArray())
            if (YearFile(resource) is { } file && (!newest.TryGetValue(file.Year, out var kept) || file.LastModified > kept.LastModified))
                newest[file.Year] = file;
        return [.. newest.Values.OrderByDescending(f => f.Year).Take(years)];
    }

    private static DvfYearFile? YearFile(JsonElement resource)
    {
        if (resource.ValueKind != JsonValueKind.Object) return null;
        var title = YearTitle().Match(Text(resource, "title") ?? "");
        if (!title.Success
            || !Uri.TryCreate(Text(resource, "url"), UriKind.Absolute, out var url)
            || url is not { Scheme: "https", Host: "static.data.gouv.fr" }
            || !url.AbsolutePath.EndsWith(".csv.gz", StringComparison.OrdinalIgnoreCase)
            || !resource.TryGetProperty("last_modified", out var modified) || modified.ValueKind != JsonValueKind.String
            || !modified.TryGetDateTimeOffset(out var lastModified))
            return null;
        long? size = resource.TryGetProperty("filesize", out var filesize) && filesize.ValueKind == JsonValueKind.Number
            && filesize.TryGetInt64(out var bytes) ? bytes : null;
        return new DvfYearFile(int.Parse(title.Groups[1].ValueSpan, CultureInfo.InvariantCulture), url, Instant.FromDateTimeOffset(lastModified), size);
    }

    private static string? Text(JsonElement resource, string name)
        => resource.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
