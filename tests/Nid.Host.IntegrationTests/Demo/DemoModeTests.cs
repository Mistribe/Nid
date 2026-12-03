using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Nid.Core.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Nid.Host.Demo;
using Nid.Platform.Import;
using Nid.TestSupport;
using NodaTime;

namespace Nid.Host.IntegrationTests.Demo;

/// <summary>
/// Issue 203: demo mode signs in without an identity provider, loads the demo household into an empty database, refuses
/// a database holding anyone else, and refuses what would reach outside the demo. A real host (not the IntegrationTest
/// environment): what is tested is the cookie a browser gets.
/// </summary>
public class DemoModeTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private const string PublicUrl = "https://demo.example.test";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_empty_database_gets_the_demo_household_and_a_visitor_signs_in_as_alice_in_one_click()
    {
        var connectionString = await postgres.NewConnectionStringAsync();
        await using var factory = DemoFactory(connectionString);
        using var client = Client(factory);

        var login = await client.GetAsync("/auth/login?returnUrl=%2Fdashboard", Ct);
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        Assert.Equal("/demo?returnUrl=%2Fdashboard", login.Headers.Location!.OriginalString);

        var cookie = await SignInAsync(client, "alice", "/dashboard");
        var session = await SessionAsync(client, cookie);
        Assert.True(session.GetProperty("authenticated").GetBoolean());
        Assert.True(session.GetProperty("demo").GetBoolean());
        Assert.Equal("Alice", session.GetProperty("person").GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Null, session.GetProperty("identityProvider").ValueKind);

        var persons = await GetJsonAsync(client, cookie, "/api/v1/core/persons");
        Assert.Equal(["Alice", "Bob", "Léa"], persons.EnumerateArray().Select(p => p.GetProperty("displayName").GetString()).Order().ToArray());
        var envelopes = await GetJsonAsync(client, cookie, "/api/v1/investments/envelopes?scope=household");
        Assert.True(envelopes.GetProperty("items").GetArrayLength() > 0, "The demo household has investment envelopes.");
    }

    [Fact]
    public async Task The_demo_household_has_longer_to_load_than_an_import_from_the_browser()
    {
        await using var factory = DemoFactory(await postgres.NewConnectionStringAsync());

        var limit = factory.Services.GetRequiredService<ImportOptions>().OperationTimeout;

        Assert.Equal(DemoHousehold.LoadTimeout, limit);
        Assert.True(limit > new ImportOptions().OperationTimeout);
    }

    [Fact]
    public async Task A_restart_on_the_same_database_keeps_the_demo_household_as_it_is()
    {
        var connectionString = await postgres.NewConnectionStringAsync();
        await using (var first = DemoFactory(connectionString))
            Client(first).Dispose();
        // A visitor signed in as Alice pre-registered an adult: still demo data, the demo must start again.
        await using (var db = PostgresFixture.NewCoreContext(connectionString))
        {
            db.Persons.Add(new PersonRow
            {
                Id = Guid.CreateVersion7(), Kind = "adult", OidcSubject = null, DisplayName = "Invited", Email = "invited@example.test",
                CreatedAt = SystemClock.Instance.GetCurrentInstant(),
            });
            await db.SaveChangesAsync(Ct);
        }

        await using var second = DemoFactory(connectionString);
        using var client = Client(second);
        var cookie = await SignInAsync(client, "bob", "/");
        var persons = await GetJsonAsync(client, cookie, "/api/v1/core/persons");
        Assert.Equal(4, persons.GetArrayLength());
        Assert.Equal(2, persons.EnumerateArray().Count(p => p.GetProperty("email").GetString() is "alice@example.test" or "bob@example.test"));
    }

    [Fact]
    public async Task Demo_mode_refuses_to_start_on_a_database_holding_another_household()
    {
        var connectionString = await postgres.NewConnectionStringAsync();
        await using (var db = PostgresFixture.NewCoreContext(connectionString))
        {
            db.Persons.Add(new PersonRow
            {
                Id = Guid.CreateVersion7(), Kind = "adult", OidcSubject = "real-adult", DisplayName = "Someone", Email = "someone@example.test",
                CreatedAt = SystemClock.Instance.GetCurrentInstant(),
            });
            await db.SaveChangesAsync(Ct);
        }

        await using var factory = DemoFactory(connectionString);
        var error = Assert.ThrowsAny<Exception>(() => Client(factory));
        Assert.Contains("outside the demo household", error.ToString());
    }

    [Fact]
    public async Task The_demo_creates_no_access_token_no_webhook_no_model_worker_and_no_cloud_key()
    {
        var connectionString = await postgres.NewConnectionStringAsync();
        await using var factory = DemoFactory(connectionString);
        using var client = Client(factory);
        var cookie = await SignInAsync(client, "alice", "/");
        var csrf = (await SessionAsync(client, cookie)).GetProperty("csrf").GetString()!;

        foreach (var (method, path, body) in new[]
                 {
                     (HttpMethod.Post, "/api/v1/core/me/tokens", (object)new { name = "assistant", scopes = new[] { "read" } }),
                     (HttpMethod.Put, "/api/v1/platform/notifications/discord", new { url = "https://discord.com/api/webhooks/1/x" }),
                     (HttpMethod.Put, "/api/v1/admin/notifications/discord", new { url = "https://discord.com/api/webhooks/1/x" }),
                     (HttpMethod.Post, "/api/v1/ai/workers", new { name = "box", url = "https://worker.example:8443", placement = "local" }),
                     (HttpMethod.Post, $"/api/v1/ai/workers/{Guid.NewGuid()}/pair", new { fingerprint = "f", code = "ABCDEFGH" }),
                     (HttpMethod.Put, $"/api/v1/ai/workers/{Guid.NewGuid()}/safe/", new { safe = true }),
                     (HttpMethod.Put, "/api/v1/ai/cloud/keys/anthropic", new { key = "sk-x" }),
                     (HttpMethod.Delete, "/api/v1/ai/cloud/keys/anthropic", new { }),
                     (HttpMethod.Post, "/api/v1/platform/imports", new { format = "nid.data", version = 1 }),
                     (HttpMethod.Post, "/api/v1/core/me/revoke-sessions", new { }),
                     (HttpMethod.Post, $"/api/v1/admin/users/{Guid.NewGuid()}/revoke-sessions", new { }),
                     (HttpMethod.Put, $"/api/v1/admin/users/{Guid.NewGuid()}/admin", new { admin = false }),
                     (HttpMethod.Patch, "/api/v1/admin/household", new { referenceCurrency = "USD" }),
                 })
        {
            using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body) };
            request.Headers.Add("Cookie", cookie);
            request.Headers.Add("X-Nid-Csrf", csrf);
            var response = await client.SendAsync(request, Ct);
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{method} {path} answered {response.StatusCode}");
            Assert.Equal(DemoGuardMiddleware.RefusedCode, (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task Only_the_nightly_reset_with_the_seed_key_uploads_a_document_or_changes_the_household_settings()
    {
        var connectionString = await postgres.NewConnectionStringAsync();
        await using var factory = DemoFactory(connectionString, seedKey: "the-seed-key");
        using var client = Client(factory);
        var cookie = await SignInAsync(client, "alice", "/");
        var csrf = (await SessionAsync(client, cookie)).GetProperty("csrf").GetString()!;

        async Task<HttpStatusCode> SendAsync(HttpMethod method, string path, HttpContent content, string? key)
        {
            using var request = new HttpRequestMessage(method, path) { Content = content };
            request.Headers.Add("Cookie", cookie);
            request.Headers.Add("X-Nid-Csrf", csrf);
            if (key is not null)
                request.Headers.Add(DemoGuardMiddleware.SeedKeyHeader, key);
            return (await client.SendAsync(request, Ct)).StatusCode;
        }
        HttpContent Upload(string name)
        {
            var form = new MultipartFormDataContent();
            var file = new ByteArrayContent("%PDF-1.4\n%demo\n"u8.ToArray().Concat(System.Text.Encoding.UTF8.GetBytes(name)).ToArray());
            file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/pdf");
            form.Add(file, "file", name + ".pdf");
            return form;
        }

        foreach (var key in new string?[] { null, "a-wrong-key" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(HttpMethod.Post, "/api/v1/documents", Upload("visitor-" + key), key));
            Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(HttpMethod.Patch, "/api/v1/admin/household", JsonContent.Create(new { inflationEnabled = true }), key));
        }
        Assert.Equal(HttpStatusCode.Created, await SendAsync(HttpMethod.Post, "/api/v1/documents", Upload("reset"), "the-seed-key"));
        Assert.Equal(HttpStatusCode.OK, await SendAsync(HttpMethod.Patch, "/api/v1/admin/household", JsonContent.Create(new { inflationEnabled = true }), "the-seed-key"));
    }

    [Fact]
    public async Task Without_a_seed_key_configured_an_empty_key_opens_nothing()
    {
        var connectionString = await postgres.NewConnectionStringAsync();
        await using var factory = DemoFactory(connectionString);
        using var client = Client(factory);
        var cookie = await SignInAsync(client, "alice", "/");
        var csrf = (await SessionAsync(client, cookie)).GetProperty("csrf").GetString()!;

        using var request = new HttpRequestMessage(HttpMethod.Patch, "/api/v1/admin/household") { Content = JsonContent.Create(new { inflationEnabled = true }) };
        request.Headers.Add("Cookie", cookie);
        request.Headers.Add("X-Nid-Csrf", csrf);
        request.Headers.Add(DemoGuardMiddleware.SeedKeyHeader, "");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(request, Ct)).StatusCode);
    }

    [Fact]
    public async Task An_unknown_demo_adult_or_an_absolute_return_url_is_refused()
    {
        var connectionString = await postgres.NewConnectionStringAsync();
        await using var factory = DemoFactory(connectionString);
        using var client = Client(factory);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/auth/demo/carol", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/auth/demo/alice?returnUrl=https%3A%2F%2Fevil.example", Ct)).StatusCode);
    }

    [Fact]
    public async Task Outside_demo_mode_there_is_no_demo_sign_in_and_login_goes_to_the_identity_provider()
    {
        var connectionString = await postgres.NewConnectionStringAsync();
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            Common(builder, connectionString);
            builder.UseSetting("Auth:Authority", "https://auth.example.test");
            builder.UseSetting("Auth:ClientSecret", "test-secret");
        });
        using var client = Client(factory);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/auth/demo/alice", Ct)).StatusCode);
        var login = await client.GetAsync("/auth/login", Ct);
        Assert.DoesNotContain("/demo", login.Headers.Location?.OriginalString ?? "");
        var session = await SessionAsync(client, null);
        Assert.False(session.GetProperty("demo").GetBoolean());
        await using var db = PostgresFixture.NewCoreContext(connectionString);
        Assert.Empty(db.Persons);
    }

    [Theory]
    [InlineData("2026-10-28", 1, "2026-11-28")]
    [InlineData("2026-10-31", 1, "2026-11-30")]
    [InlineData("2026-09-30", 1, "2026-10-31")]
    [InlineData("2026-01-31", 1, "2026-02-28")]
    [InlineData("2026-10-15T08:30:00Z", 3, "2027-01-15T08:30:00Z")]
    [InlineData("2026-03-15", -3, "2025-12-15")]
    [InlineData("demo-spotify", 4, "demo-spotify")]
    [InlineData("2026-13-01", 1, "2026-13-01")]
    public void A_date_moves_by_whole_months_as_generate_mjs_moves_it(string value, int months, string expected)
        => Assert.Equal(expected, DemoHousehold.ShiftDate(value, months));

    [Fact]
    public async Task A_load_cut_short_is_finished_on_the_next_start_without_loading_twice()
    {
        // The whole household, loaded in one go: what the interrupted load must end up as.
        var reference = await postgres.NewConnectionStringAsync();
        await using (var clean = DemoFactory(reference))
        {
            using var client = Client(clean);
            var cookie = await SignInAsync(client, "alice", "/");
            var expected = await HouseholdAsync(client, cookie);

            // Bob's file commits, then Alice's commit fails inside its transaction, as if the container had been stopped.
            var connectionString = await postgres.NewConnectionStringAsync();
            await using (var cut = DemoFactory(connectionString, services =>
                         {
                             var commits = new CommitCounter();
                             services.AddScoped<IImportAudit>(sp => new FailingSecondCommit(
                                 ActivatorUtilities.CreateInstance<Nid.Platform.Infrastructure.Audit.ImportAuditLog>(sp), commits));
                         }))
            {
                var error = Assert.ThrowsAny<Exception>(() => Client(cut));
                Assert.Contains("commit alice.nid.json", error.ToString());
            }

            await using var next = DemoFactory(connectionString);
            using var resumed = Client(next);
            var again = await SignInAsync(resumed, "alice", "/");
            Assert.Equal(expected, await HouseholdAsync(resumed, again));
        }
    }

    /// <summary>The persons by name, and how many envelopes the household holds: twice Bob's file would show in the count.</summary>
    /// <summary>#635: a session ends after 7 days unused, and 30 days after its sign-in however often it is used.</summary>
    [Fact]
    public async Task A_session_ends_after_a_week_unused_and_a_month_after_its_sign_in()
    {
        var connectionString = await postgres.NewConnectionStringAsync();
        var clock = new MovableClock(DateTimeOffset.UtcNow);
        await using var factory = DemoFactory(connectionString, services => services.AddSingleton<TimeProvider>(clock));
        using var client = Client(factory);

        var idle = await SignInAsync(client, "alice", "/");
        clock.Now += TimeSpan.FromDays(8);
        Assert.False((await SessionAsync(client, idle)).GetProperty("authenticated").GetBoolean());

        var active = await SignInAsync(client, "bob", "/");
        for (var day = 4; day <= 28; day += 4)
        {
            clock.Now += TimeSpan.FromDays(4);
            (var authenticated, active) = await RenewedSessionAsync(client, active);
            Assert.True(authenticated, $"Used every 4 days, the session is still open on day {day}.");
        }
        clock.Now += TimeSpan.FromDays(3);
        Assert.False((await RenewedSessionAsync(client, active)).Authenticated);
    }

    /// <summary>The session as <c>/auth/session</c> reads it, and the cookie the browser keeps after it (renewed or not).</summary>
    private static async Task<(bool Authenticated, string Cookie)> RenewedSessionAsync(HttpClient client, string cookie)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/auth/session");
        request.Headers.Add("Cookie", cookie);
        using var response = await client.SendAsync(request, Ct);
        var renewed = response.Headers.TryGetValues("Set-Cookie", out var values)
            ? values.FirstOrDefault(c => c.StartsWith("__Host-nid=", StringComparison.Ordinal))?.Split(';')[0]
            : null;
        var session = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        return (session.GetProperty("authenticated").GetBoolean(), renewed ?? cookie);
    }

    private sealed class MovableClock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static async Task<string> HouseholdAsync(HttpClient client, string cookie)
    {
        var persons = await GetJsonAsync(client, cookie, "/api/v1/core/persons");
        var envelopes = await GetJsonAsync(client, cookie, "/api/v1/investments/envelopes?scope=household");
        var names = persons.EnumerateArray().Select(p => p.GetProperty("displayName").GetString()).Order();
        return $"{string.Join(", ", names)} | {envelopes.GetProperty("items").GetArrayLength()} envelopes";
    }

    private sealed class CommitCounter
    {
        public int Count;
    }

    /// <summary>Records the first commit; throws at the second, which rolls that whole commit back.</summary>
    private sealed class FailingSecondCommit(IImportAudit inner, CommitCounter commits) : IImportAudit
    {
        public Task RecordAsync(ImportCommitRecord record, CancellationToken ct)
            => Interlocked.Increment(ref commits.Count) == 2
                ? throw new InvalidOperationException("The container stopped in the middle of the commit.")
                : inner.RecordAsync(record, ct);

        public Task<ImportAuditView?> FindAsync(Guid session, CancellationToken ct) => inner.FindAsync(session, ct);
    }

    private static WebApplicationFactory<Program> DemoFactory(string connectionString, Action<IServiceCollection>? services = null, string? seedKey = null)
        => new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            Common(builder, connectionString);
            builder.UseSetting("Nid:Demo:Enabled", "true");
            if (seedKey is not null)
                builder.UseSetting("Nid:Demo:SeedKey", seedKey);
            if (services is not null)
                builder.ConfigureServices(services);
        });

    private static void Common(IWebHostBuilder builder, string connectionString)
    {
        builder.UseSetting("ConnectionStrings:nid", connectionString);
        builder.UseSetting("Auth:PublicUrl", PublicUrl);
        builder.UseSetting("Auth:CsrfKey", "0123456789abcdef0123456789abcdef");
        builder.UseSetting("Jobs:Enabled", "false");
        builder.UseSetting("Assets:Root", Path.Combine(Path.GetTempPath(), "nid-demo-assets-" + Guid.NewGuid().ToString("N")));
        builder.UseSetting("Documents:Storage:Path", Path.Combine(Path.GetTempPath(), "nid-demo-documents-" + Guid.NewGuid().ToString("N")));
    }

    private static HttpClient Client(WebApplicationFactory<Program> factory)
        => factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri(PublicUrl), HandleCookies = false });

    /// <summary>The demo sign-in, and the session cookie it sets (sent back by hand: the client keeps no cookies).</summary>
    private static async Task<string> SignInAsync(HttpClient client, string key, string returnUrl)
    {
        var response = await client.GetAsync($"/auth/demo/{key}?returnUrl={Uri.EscapeDataString(returnUrl)}", Ct);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(returnUrl, response.Headers.Location!.OriginalString);
        var setCookie = response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("__Host-nid=", StringComparison.Ordinal));
        return setCookie.Split(';')[0];
    }

    private static async Task<JsonElement> SessionAsync(HttpClient client, string? cookie)
        => await GetJsonAsync(client, cookie, "/auth/session");

    private static async Task<JsonElement> GetJsonAsync(HttpClient client, string? cookie, string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (cookie is not null)
            request.Headers.Add("Cookie", cookie);
        var response = await client.SendAsync(request, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, $"GET {path} answered {response.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }
}
