using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Nid.Core.Contracts;
using Nid.Core.Infrastructure.Persistence;
using Nid.Host;
using Nid.Host.Admin;
using Nid.Host.Api;
using Nid.Host.Api.Json;
using Nid.Host.Auth;
using Nid.Host.Demo;
using Nid.Host.Jobs;
using Nid.Host.Mcp;
using Nid.Host.Notifications;
using Nid.Host.Web;
using Nid.Documents.Application;
using Nid.Documents.Infrastructure.Persistence;
using Nid.Documents.Infrastructure.Storage;
using Nid.Childcare.Infrastructure.Persistence;
using Nid.Goals.Infrastructure.Persistence;
using Nid.Banking.Infrastructure.Persistence;
using Nid.Income.Infrastructure.Persistence;
using Nid.Investments.Contracts;
using Nid.Investments.Infrastructure.Persistence;
using Nid.Platform;
using Nid.Platform.Contracts;
using Nid.Platform.Import;
using Nid.Platform.Infrastructure.Persistence;
using UnambitiousFx.Myelin;
using Nid.RealEstate.Contracts;
using Nid.RealEstate.Infrastructure.Persistence;
using Nid.Subscriptions.Contracts;
using Nid.Subscriptions.Infrastructure.Persistence;
using UnambitiousFx.Synapse.Abstractions;

// Shared behaviors are declared here, in the composition root: [PipelineBehavior] only reaches
// handlers in assemblies the declaring assembly references, and modules reference Platform, not the reverse.
// The actor, admin role, scope and item checks are Synapse's (AddNidAuthorization); these sit between them by Order.
[assembly: SynapseGlobalBehavior(typeof(TraceBehavior<,>))]
[assembly: SynapseGlobalBehavior(typeof(Nid.Platform.Audit.AuditBehavior<,>))]
[assembly: SynapseGlobalBehavior(typeof(BrowserOnlyBehavior<,>))]
[assembly: SynapseGlobalBehavior(typeof(ItemCreationBehavior<,>))]
// #516: the modules' own resources that are no registry items, at PipelineOrder.ResourceAccess.
[assembly: SynapseGlobalBehavior(typeof(Nid.Banking.Application.BankingAccessBehavior<,>))]
[assembly: SynapseGlobalBehavior(typeof(Nid.Documents.Application.DocumentAccessBehavior<,>))]
[assembly: SynapseGlobalBehavior(typeof(Nid.Core.Application.ProposalAccessBehavior<,>))]
[assembly: SynapseGlobalBehavior(typeof(Nid.Core.Application.ScenarioAccessBehavior<,>))]
[assembly: SynapseGlobalBehavior(typeof(Nid.Tax.Application.TaxAssessmentAccessBehavior<,>))]
[assembly: SynapseGlobalBehavior(typeof(DocumentMaskBehavior<,>))]
[assembly: SynapseGlobalBehavior(typeof(OutputGuardBehavior<,>))]

// The container's HEALTHCHECK: asks the running host for readiness and exits, before any host is built.
if (args is ["healthcheck"])
    return await HealthcheckCommand.RunAsync(
        HealthcheckCommand.DefaultUrl(Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS")), TimeSpan.FromSeconds(3));

// 1F4: `nid admin …` runs one use case and stops (AdminCli).
var adminMode = args is ["admin", ..];
var builder = WebApplication.CreateBuilder(args);
// The built SPA, in the image only: with no index.html to serve (development, tests) nothing is mounted.
var webApp = WebAppOptions.Load(builder.Configuration, builder.Environment.ContentRootPath);
if (webApp is not null) builder.Services.AddNidWebApp(webApp);
// The CLI's output is for the person at the terminal, not EF's SQL.
if (adminMode) builder.Logging.SetMinimumLevel(LogLevel.Warning);
// The upload's fileName, title and note travel in the query string: no request-start line (path + query) at Information.
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
builder.Configuration.AddSecretFiles();
builder.AddServiceDefaults();
if (!adminMode) builder.Logging.AddNidFileLogs(builder.Configuration);
// Build-time OpenAPI generation (Microsoft.Extensions.ApiDescription.Server) runs this entry point up to
// Build() with no configuration: it must not throw for a missing connection string, and nothing may connect
// (the data source is built lazily, on first use). The entry point keeps running after Build() while the
// generator reads the document, so the migrations below are skipped then — and so are the scheduled jobs,
// whose hosted services would otherwise start against the placeholder connection string.
var generatingOpenApi = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name == "GetDocument.Insider";
// Issue 203: a public demo. No identity provider, no bank sync, no email; the demo household is loaded on start.
var demo = DemoOptions.Load(builder.Configuration);
var fxOptions = builder.Configuration.GetSection("Fx").Get<FxOptions>() ?? new FxOptions();
builder.Services.AddSingleton(fxOptions);
var priceOptions = builder.Configuration.GetSection("Prices").Get<PriceOptions>() ?? new PriceOptions();
builder.Services.AddSingleton(priceOptions);
// PrivateKey arrives from the Docker secret file EnableBanking__PrivateKey (AddSecretFiles above).
var bankingOptions = demo.Enabled
    ? new Nid.Banking.Contracts.BankingOptions()
    : builder.Configuration.GetSection("EnableBanking").Get<Nid.Banking.Contracts.BankingOptions>() ?? new Nid.Banking.Contracts.BankingOptions();
builder.Services.AddSingleton(bankingOptions);
var bankingKey = Nid.Banking.Contracts.BankingKey.Inspect(builder.Configuration.SecretsPath(), bankingOptions.PrivateKey);
builder.Services.AddSingleton(bankingKey);
var irlOptions = builder.Configuration.GetSection("Irl").Get<IrlOptions>() ?? new IrlOptions();
builder.Services.AddSingleton(irlOptions);
var dvfOptions = builder.Configuration.GetSection("Dvf").Get<DvfOptions>() ?? new DvfOptions();
builder.Services.AddSingleton(dvfOptions);
var inflationOptions = builder.Configuration.GetSection("Inflation").Get<InflationOptions>() ?? new InflationOptions();
builder.Services.AddSingleton(inflationOptions);
// Post-configured, so the section overrides Nid's defaults (NidOutbound.Apply in AddNid) whatever the order.
var outboundSection = builder.Configuration.GetSection("Outbound");
builder.Services.PostConfigure<MyelinOptions>(o =>
{
    outboundSection.Bind(o);
    // The setting Nid had before Myelin (Outbound:TimeoutSeconds) keeps working next to Outbound:Timeout.
    if (outboundSection.GetValue<int?>("TimeoutSeconds") is { } seconds)
        o.Timeout = TimeSpan.FromSeconds(seconds);
});
builder.Services.AddSingleton(builder.Configuration.GetSection("Catalog").Get<CatalogOptions>() ?? new CatalogOptions());
builder.Services.AddSingleton(builder.Configuration.GetSection("Nid:Backup").Get<Nid.Platform.Notifications.BackupOptions>() ?? new Nid.Platform.Notifications.BackupOptions());
// Parsed here so a bad setting stops the host at startup (spec 4D1 D6).
builder.Services.AddSingleton(Nid.Income.Application.PayslipTolerance.Parse(builder.Configuration["Income:PayslipTolerance"]));
builder.Services.AddSingleton(builder.Configuration.GetSection("Assets").Get<AssetOptions>() ?? new AssetOptions());
var documentsOptions = builder.Configuration.GetSection("Documents").Get<DocumentsOptions>() ?? new DocumentsOptions();
builder.Services.TryAddSingleton(documentsOptions);
switch (documentsOptions.Storage.Kind)
{
    case "filesystem":
        builder.Services.TryAddSingleton<IDocumentStorage>(new FileDocumentStorage(documentsOptions.Storage));
        break;
    case "s3":
        var s3 = documentsOptions.Storage;
        if (string.IsNullOrWhiteSpace(s3.ServiceUrl) || string.IsNullOrWhiteSpace(s3.Bucket)
            || string.IsNullOrWhiteSpace(s3.AccessKey) || string.IsNullOrWhiteSpace(s3.SecretKey))
            throw new InvalidOperationException("Documents:Storage:Kind is 's3': ServiceUrl, Bucket, AccessKey and SecretKey are all required.");
        builder.Services.TryAddSingleton<IDocumentStorage>(new S3DocumentStorage(s3));
        break;
    default:
        throw new InvalidOperationException($"Documents:Storage:Kind '{documentsOptions.Storage.Kind}' is unknown: use 'filesystem' or 's3'.");
}
var connectionString = builder.Configuration.GetConnectionString("nid")
    ?? (generatingOpenApi ? "Host=openapi-generation" : throw new InvalidOperationException("ConnectionStrings:nid is not configured."));
// Parsed here so an incomplete SMTP configuration stops the host at startup (notifications design §5.3).
var smtpOptions = demo.Enabled ? new SmtpOptions() : builder.Configuration.GetSection(SmtpOptions.Section).Get<SmtpOptions>() ?? new SmtpOptions();
smtpOptions.Validate(builder.Configuration["Auth:PublicUrl"]);
builder.Services.AddNidEmail(smtpOptions, builder.Configuration["Auth:PublicUrl"] ?? "");
builder.Services.AddNid(connectionString);
// The only imports a demo runs are its own, on start (visitors' are refused): they get longer than a request.
if (demo.Enabled)
    builder.Services.AddSingleton(new ImportOptions { OperationTimeout = DemoHousehold.LoadTimeout });
builder.Services.AddNidOpenApi();
if (!generatingOpenApi && !adminMode && builder.Configuration.GetValue("Jobs:Enabled", true))
{
    builder.Services.AddNidJobs(connectionString, fxOptions, priceOptions, irlOptions, dvfOptions, inflationOptions, bankingOptions, builder.Configuration.GetValue("Jobs:SchedulerName", "nid")!);
    // Startup work, not a job: it must not show on the admin Jobs screen.
    builder.Services.AddHostedService<Nid.Host.Jobs.CategoryBackfillStartup>();
    // Model jobs and worker declarations (docs/ai/README.md §4): a loop of its own, not on the Jobs screen.
    builder.Services.AddHostedService<Nid.Host.Jobs.ModelWorkLoop>();
    // #167: the text of the documents stored before it, asked once.
    builder.Services.AddHostedService<Nid.Host.Jobs.DocumentTextBackfillStartup>();
}

builder.Services.AddNidAuthentication(builder.Configuration, demo.Enabled);
builder.Services.AddTokenRateLimiter();
builder.Services.AddLocalAccounts();
builder.Services.AddNidMcp();
builder.Services.AddNidDataProtection(builder.Configuration);
builder.Services.AddNidHealth();
// Never set in production: swaps the default scheme so IntegrationTestAuthenticationHandler — which reads
// IntegrationTestGate.ActorHeader itself — becomes what authenticates every request.
if (builder.Environment.IsEnvironment(IntegrationTestGate.Environment))
    builder.Services.AddIntegrationTestAuthentication();

builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(new ItemIdJsonConverter());
    o.SerializerOptions.Converters.Add(new LocalDateJsonConverter());
    o.SerializerOptions.Converters.Add(new InstantJsonConverter());
    o.SerializerOptions.Converters.Add(new OneOrManyJsonConverter<InvestmentEndpoints.SwitchLegBody>());
    // The web defaults accept "5" for an integer, and the document then types every integer as
    // integer | string. A number sent as a string is a 400 like any other unreadable body.
    o.SerializerOptions.NumberHandling = JsonNumberHandling.Strict;
    NidJsonContexts.AddTo(o.SerializerOptions);
});

var app = builder.Build();
if (documentsOptions.Storage.Kind == "s3")
    StartupLog.DocumentsInS3(app.Logger);

// 1F4: `nid admin …` runs one use case and stops; it never migrates and never serves.
if (adminMode)
{
    var exit = await AdminCli.RunAsync(app.Services, args[1..],
        new CliConsole(Console.In, Console.Out, Console.Error, !Console.IsInputRedirected));
    // The console logger writes on a background queue: disposing the host flushes it before the process ends.
    await app.DisposeAsync();
    return exit;
}

// EF Core takes a database lock while migrating, so several instances starting together are safe.
// Health:SkipMigrations is for tests only: the readiness test (HostingTests) starts a host whose database is unreachable,
// and NidApp runs on a copy of an already migrated template.
if (!generatingOpenApi && !builder.Configuration.GetValue<bool>("Health:SkipMigrations"))
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<CoreDbContext>().Database.MigrateAsync();
    // #512: after Core's, whose earlier migrations created the tax tables this one moves to the tax schema.
    await scope.ServiceProvider.GetRequiredService<Nid.Tax.Infrastructure.Persistence.TaxDbContext>().Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<SubscriptionsDbContext>().Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<InvestmentsDbContext>().Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<IncomeDbContext>().Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<GoalsDbContext>().Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<Nid.Assets.Infrastructure.Persistence.AssetsDbContext>().Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<Nid.Ai.Infrastructure.Persistence.AiDbContext>().Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<ChildcareDbContext>().Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<DocumentsDbContext>().Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<RealEstateDbContext>().Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<BankingDbContext>().Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Database.MigrateAsync();
}
// Issue #343: a key Docker turned into a folder, or one Nid may not read, would otherwise leave bank sync « not configured » without a word.
if (!generatingOpenApi && bankingKey.Status is Nid.Banking.Contracts.BankingKeyStatus.Directory or Nid.Banking.Contracts.BankingKeyStatus.Unreadable)
    StartupLog.BankingKeyUnusable(app.Logger,
        Path.Combine(builder.Configuration.SecretsPath(), Nid.Banking.Contracts.BankingKey.FileName),
        bankingKey.Status == Nid.Banking.Contracts.BankingKeyStatus.Directory ? "a directory, not a file" : "not readable by Nid's user");
// Issue 215: plain HTTP is the hoster's explicit choice, said again at every start (local-accounts spec §12).
if (!generatingOpenApi && app.Services.GetRequiredService<AuthSettings>().AllowInsecureHttp)
    StartupLog.InsecureHttp(app.Logger);
// Issue 215: a fresh instance with local accounts waits for its first administrator; the log gives the setup address.
if (!generatingOpenApi && !demo.Enabled && app.Services.GetRequiredService<AuthSettings>().Local)
    await SetupToken.AnnounceAsync(app.Services, app.Logger, CancellationToken.None);
if (!generatingOpenApi && demo.Enabled)
{
    StartupLog.DemoOn(app.Logger);
    await DemoHousehold.SeedAsync(app.Services, app.Logger, CancellationToken.None);
}

app.MapDefaultEndpoints();
app.Use((context, next) =>
{
    context.Response.Headers[PlatformEndpoints.VersionHeader] = PlatformEndpoints.Version;
    return next(context);
});
app.MapNidHealth();
app.UseForwardedHeaders();
if (demo.Enabled) app.UseMiddleware<DemoGuardMiddleware>(demo);
// Before authentication: the SPA and its files need no session; routing has run, so endpoints keep their own answers.
if (webApp is not null) app.UseNidWebApp(webApp);
app.UseMiddleware<TokenFailureGateMiddleware>();
app.UseAuthentication();
app.UseMiddleware<TokenRateLimitMiddleware>();
app.UseMiddleware<CsrfMiddleware>();
app.UseAuthorization();
app.UseWriteConflicts();
app.MapAuth(demo.Enabled);
if (demo.Enabled) app.MapDemo();
// Issue 215: the password sign-in, the setup and the password links, with local accounts only.
if (!demo.Enabled && app.Services.GetRequiredService<AuthSettings>().Local) app.MapLocalAuth();
app.MapPersonEndpoints();
app.MapProposalEndpoints();
app.MapSubscriptionEndpoints();
app.MapInvestmentEndpoints();
app.MapIncomeEndpoints();
app.MapGoalEndpoints();
app.MapAssetEndpoints();
app.MapAiEndpoints();
app.MapAssistantEndpoints();
app.MapBankingEndpoints();
app.MapChildcareEndpoints();
app.MapDocumentEndpoints();
app.MapRealEstateEndpoints();
app.MapCompanyEndpoints();
app.MapFamilyEndpoints();
app.MapDashboardEndpoints();
app.MapReportEndpoints();
app.MapProjectionEndpoints();
app.MapSeriesEndpoints();
app.MapInflationEndpoints();
app.MapTaxEndpoints();
app.MapScenarioEndpoints();
app.MapProjectionScenarioEndpoints();
app.MapImportEndpoints();
app.MapExportEndpoints();
app.MapPlatformEndpoints();
app.MapNotificationEndpoints();
app.MapCalendarEndpoints();
app.MapFxEndpoints();
app.MapCatalogEndpoints();
app.MapAdminEndpoints();
app.MapNidMcp();
app.MapMcpBundle();
await app.RunAsync();
return 0;

public partial class Program;
