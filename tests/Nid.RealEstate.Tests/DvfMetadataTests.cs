using System.Text;
using Nid.RealEstate.Domain;
using NodaTime;
using NodaTime.Text;

namespace Nid.RealEstate.Tests;

public class DvfMetadataTests
{
    public static byte[] Vector() => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "vectors", "dvf", "metadata.json"));

    private static Instant At(string text) => InstantPattern.ExtendedIso.Parse(text).Value;

    private static byte[] Resources(params (string Title, string Url, string LastModified)[] resources)
        => Encoding.UTF8.GetBytes($$"""{"last_update":"2026-11-20T06:00:00+00:00","resources":[{{string.Join(",", resources.Select(r =>
            $$"""{"title":"{{r.Title}}","url":"{{r.Url}}","last_modified":"{{r.LastModified}}","filesize":1000}"""))}}]}""");

    [Fact]
    public void Picks_the_newest_yearly_files()
    {
        var files = DvfMetadata.YearFiles(Vector(), 5);

        Assert.Equal([2026, 2025, 2024, 2023, 2022], files.Select(f => f.Year));
        var first = files[0];
        Assert.Equal("https://static.data.gouv.fr/resources/dvf-exemple/20261001-105000/full-2026-s1.csv.gz", first.Url.AbsoluteUri);
        Assert.Equal(At("2026-10-01T10:50:00Z"), first.LastModified);
        Assert.Equal(50_000_000, first.Size);
        Assert.Equal("https://static.data.gouv.fr/resources/dvf-exemple/20261001-101000/full-2022.csv.gz", files[4].Url.AbsoluteUri);
        Assert.Equal(At("2026-10-01T10:10:00Z"), files[4].LastModified);
    }

    [Fact]
    public void Ignores_the_single_file_the_documentation_and_the_archive()
    {
        var urls = DvfMetadata.YearFiles(Vector(), 10).Select(f => f.Url.AbsoluteUri).ToList();

        Assert.DoesNotContain(urls, u => u.EndsWith("/dvf.csv.gz", StringComparison.Ordinal));
        Assert.DoesNotContain(urls, u => u.Contains("www.data.gouv.fr", StringComparison.Ordinal));
        Assert.DoesNotContain(urls, u => u.Contains("files.data.gouv.fr", StringComparison.Ordinal));
    }

    [Fact]
    public void Reads_titles_robustly()
    {
        var files = DvfMetadata.YearFiles(Resources(
            ("dvf  2025", "https://static.data.gouv.fr/a/full-2025.csv.gz", "2026-10-01T10:00:00+00:00"),
            ("DVF 2025", "https://static.data.gouv.fr/b/full-2025.csv.gz", "2026-10-02T10:00:00+00:00"),
            ("DVF 2021 (2nd semestre)", "https://static.data.gouv.fr/a/full-2021-s2.csv.gz", "2026-10-01T10:00:00+00:00"),
            ("DVF juillet 2021 - juin 2026", "https://static.data.gouv.fr/a/dvf.csv.gz", "2026-10-01T10:00:00+00:00"),
            ("DVF 2024", "https://static.data.gouv.fr/a/full-2024.csv", "2026-10-01T10:00:00+00:00")), 5);

        Assert.Equal([2025, 2021], files.Select(f => f.Year));
        Assert.Equal("https://static.data.gouv.fr/b/full-2025.csv.gz", files[0].Url.AbsoluteUri); // the newer of the two
    }

    [Fact]
    public void A_resource_off_static_data_gouv_is_ignored()
    {
        var files = DvfMetadata.YearFiles(Resources(
            ("DVF 2025", "https://files.data.gouv.fr/a/full-2025.csv.gz", "2026-10-01T10:00:00+00:00"),
            ("DVF 2024", "http://static.data.gouv.fr/a/full-2024.csv.gz", "2026-10-01T10:00:00+00:00"),
            ("DVF 2023", "https://static.data.gouv.fr/a/full-2023.csv.gz", "2026-10-01T10:00:00+00:00")), 5);

        Assert.Equal(2023, Assert.Single(files).Year);
    }

    [Fact]
    public void Fewer_years_than_asked_are_all_kept()
        => Assert.Equal([2026, 2025, 2024, 2023, 2022, 2021], DvfMetadata.YearFiles(Vector(), 10).Select(f => f.Year));

    [Fact]
    public void Unreadable_json_throws()
        => Assert.ThrowsAny<System.Text.Json.JsonException>(() => DvfMetadata.YearFiles("{\"resources\":["u8, 5));
}
