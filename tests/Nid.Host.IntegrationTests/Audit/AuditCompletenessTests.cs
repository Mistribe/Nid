using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nid.Banking.Infrastructure.Persistence;
using Nid.Core.Infrastructure.Persistence;
using Nid.Income.Infrastructure.Persistence;
using Nid.Investments.Infrastructure.Persistence;
using Nid.Platform.Infrastructure.Audit;
using Nid.Platform.Infrastructure.Persistence;
using Nid.RealEstate.Infrastructure.Persistence;
using Nid.Subscriptions.Infrastructure.Persistence;
using Nid.TestSupport;

namespace Nid.Host.IntegrationTests.Audit;

/// <summary>1F3a spec §9 test 3: no write path is left out of the log without a decision recorded here.</summary>
public partial class AuditCompletenessTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Every_mapped_entity_is_audited_or_excluded()
    {
        await using var app = await NidApp.StartAsync(fixture);
        await using var scope = app.Services.CreateAsyncScope();
        var maps = scope.ServiceProvider.GetServices<IAuditMap>().ToList();
        var known = maps.SelectMany(m => m.Audited.Keys.Concat(m.Excluded)).ToHashSet();

        DbContext[] contexts =
        [
            scope.ServiceProvider.GetRequiredService<CoreDbContext>(),
            scope.ServiceProvider.GetRequiredService<Nid.Tax.Infrastructure.Persistence.TaxDbContext>(),
            scope.ServiceProvider.GetRequiredService<SubscriptionsDbContext>(),
            scope.ServiceProvider.GetRequiredService<InvestmentsDbContext>(),
            scope.ServiceProvider.GetRequiredService<IncomeDbContext>(),
            scope.ServiceProvider.GetRequiredService<RealEstateDbContext>(),
            scope.ServiceProvider.GetRequiredService<BankingDbContext>(),
            scope.ServiceProvider.GetRequiredService<PlatformDbContext>(),
            scope.ServiceProvider.GetRequiredService<Nid.Ai.Infrastructure.Persistence.AiDbContext>(),
        ];
        var unknown = contexts.SelectMany(c => c.Model.GetEntityTypes()).Select(t => t.ClrType).Distinct()
            .Where(t => !known.Contains(t)).ToList();

        Assert.True(unknown.Count == 0, "Neither audited nor excluded (spec §4.4):\n  " + string.Join("\n  ", unknown.Select(t => t.FullName)));
    }

    [Fact]
    public void No_module_context_exposes_the_log()
    {
        foreach (var context in new[] { typeof(CoreDbContext), typeof(Nid.Tax.Infrastructure.Persistence.TaxDbContext), typeof(SubscriptionsDbContext), typeof(InvestmentsDbContext), typeof(IncomeDbContext), typeof(RealEstateDbContext), typeof(BankingDbContext), typeof(Nid.Ai.Infrastructure.Persistence.AiDbContext) })
            Assert.DoesNotContain(context.GetProperties(), p => p.PropertyType == typeof(DbSet<AuditEntryRow>));
    }

    /// <summary>
    /// Spec U17: a bulk statement never reaches the interceptor. These are the ones that exist, each on an excluded
    /// table, a lock, or an audited column covered otherwise. A new one fails here until it is decided.
    /// </summary>
    private static readonly Dictionary<string, int> AllowedBulkStatements = new()
    {
        ["src/Ai/Nid.Ai.Infrastructure/Persistence/BudgetStore.cs"] = 3, // budget_month: excluded (counters), the month row, the atomic hold and the settlement
        ["src/Ai/Nid.Ai.Infrastructure/Persistence/ConversationStore.cs"] = 4, // #531: conversation, excluded (the person's words): a deletion, the purge of conversations and of old messages (#626), the answers that read a deleted document (#617)
        ["src/Ai/Nid.Ai.Infrastructure/Persistence/CloudSettingsStore.cs"] = 1, // llm_provider_credential.last_used_at: when a key served, not a decision (as last_used_at)
        ["src/Ai/Nid.Ai.Infrastructure/Persistence/JobStore.cs"] = 3, // job: excluded (operational state, AiAuditMap), the purge of finished jobs (#483), a queued or running job re-classed (#599, #623), a deleted file's jobs (#600)
        ["src/Assets/Nid.Assets.Infrastructure/Persistence/AssetRecordStore.cs"] = 1, // the asset's row lock: writes nothing
        ["src/Banking/Nid.Banking.Infrastructure/Persistence/AccountReadLog.cs"] = 1, // account_read: excluded (fetched data), the week's purge
        ["src/Banking/Nid.Banking.Infrastructure/Persistence/AccountStore.cs"] = 4,  // last_valued_on, balance_conflict_on: the sync's bookkeeping, not a decision (as last_used_at); #873's merge: transaction and recurring_group, excluded (its lines dropped or moved, the job's memory moved)
        ["src/Banking/Nid.Banking.Infrastructure/Persistence/ConnectionStore.cs"] = 1, // a person's file-import advisory lock: no row written
        ["src/Banking/Nid.Banking.Infrastructure/Persistence/CategoryStore.cs"] = 6, // transaction, transaction_part: excluded (a line's category, its categorised_by is its record; from its stored link, many lines at once)
        ["src/Banking/Nid.Banking.Infrastructure/Persistence/CategoryRuleStore.cs"] = 1, // last_used_at (not audited, as the link rules')
        ["src/Banking/Nid.Banking.Infrastructure/Persistence/CategorySuggestionStore.cs"] = 1, // #450: category_guess, excluded (a model's answers): « Suggérer à nouveau »
        ["src/Banking/Nid.Banking.Infrastructure/Persistence/BankingDeletionPart.cs"] = 1, // transaction: excluded (its lines unlinked, left to the next pass)
        ["src/Banking/Nid.Banking.Infrastructure/Persistence/PatternIndexStore.cs"] = 3, // #450: pattern_embedding and category_embedding, derived from the labels and the category names (pgvector's type, in SQL), as chunk_embedding: their inserts, a renamed category's old vector
        ["src/Banking/Nid.Banking.Infrastructure/Persistence/RuleStore.cs"] = 2,     // last_used_at (not audited); recurring_group: excluded (the job's memory)
        ["src/Banking/Nid.Banking.Infrastructure/Persistence/SyncRunLog.cs"] = 3,    // sync_run: excluded
        ["src/Banking/Nid.Banking.Infrastructure/Persistence/TransactionStore.cs"] = 4, // transaction: excluded; the account's advisory lock; reconciled_at, set by the job's mark and cleared when a card is attached (the job's mark, données brutes de la banque, ni décision ni réglage)
        ["src/Core/Nid.Core.Infrastructure/Persistence/FxRateStore.cs"] = 1,       // fx_rate: excluded (U8)
        ["src/Core/Nid.Core.Infrastructure/Persistence/FxRunLog.cs"] = 3,          // fx_sync_run: excluded
        ["src/Core/Nid.Core.Infrastructure/Persistence/HouseholdSettings.cs"] = 2, // advisory locks: provisioning, projection assumptions (#155)
        ["src/Core/Nid.Core.Infrastructure/Persistence/LocalAccountStore.cs"] = 15, // issue 215: local_credential, credential_link, recovery_code: excluded (secrets); the provisioning lock (3) and the person's row lock for a link
        ["src/Core/Nid.Core.Infrastructure/Persistence/PersonalAccessTokenStore.cs"] = 4, // lock; revoked_at (token_revoked, and a calendar feed regenerated: token_created) and last_used_at (not audited)
        ["src/Core/Nid.Core.Infrastructure/Persistence/ProposalStore.cs"] = 4, // the target's (or, without one, the submitter's) row lock; a resource's advisory lock for its approvals (#855): no row written; warnings append (not a decision, not in the write log)
        ["src/Core/Nid.Core.Infrastructure/Persistence/PersonRegistry.cs"] = 3,    // advisory lock; the person's row lock for preferences (writes nothing); session_epoch (session_revoked)
        ["src/Subscriptions/Nid.Subscriptions.Infrastructure/Persistence/CatalogRunLog.cs"] = 3, // catalog_sync_run: excluded
        ["src/Subscriptions/Nid.Subscriptions.Infrastructure/Persistence/ProviderStore.cs"] = 3, // lock; archived_at and icons (catalog run)
        ["src/Subscriptions/Nid.Subscriptions.Infrastructure/Persistence/SubscriptionStore.cs"] = 1, // a subscription's advisory lock for its phase writes (#628): no row written
        ["src/Investments/Nid.Investments.Infrastructure/Persistence/PriceRunLog.cs"] = 3, // price_run: excluded
        ["src/Documents/Nid.Documents.Infrastructure/Persistence/DocumentIndexStore.cs"] = 3, // #559: chunk_embedding, derived from the text (pgvector's type, in SQL): the insert, the old model's vectors, the HNSW index
        ["src/Documents/Nid.Documents.Infrastructure/Persistence/DocumentStore.cs"] = 3, // upload_ticket: excluded (a one-use right, gone once used; the upload is audited); a file's advisory lock (#600)
        ["src/Investments/Nid.Investments.Infrastructure/Persistence/SecurityBreakdownStore.cs"] = 1, // security_breakdown: excluded from the item audit
        ["src/Investments/Nid.Investments.Infrastructure/Persistence/SecurityPriceStore.cs"] = 3, // security_price: excluded
        ["src/Platform/Nid.Platform.Infrastructure/Notifications/NotificationStore.cs"] = 8, // notification, notification_run: excluded (+1: the ExecuteUpdateAsync of ResolveKeyAsync)
        ["src/Platform/Nid.Platform.Infrastructure/Admin/JobRunStore.cs"] = 3, // job_run: excluded (a technical journal)
        ["src/Platform/Nid.Platform.Infrastructure/Notifications/DeliveryStore.cs"] = 7, // notification_delivery, notification_digest, notification: excluded (the outbox)
        ["src/Platform/Nid.Platform.Infrastructure/Persistence/ImportStagingStore.cs"] = 4, // import staging: excluded
        ["src/Core/Nid.Core.Infrastructure/Persistence/CpiRunLog.cs"] = 3, // cpi_run: excluded
        ["src/Core/Nid.Core.Infrastructure/Persistence/CpiStore.cs"] = 1, // cpi: excluded (reference data, like fx_rate)
        ["src/RealEstate/Nid.RealEstate.Infrastructure/Persistence/CompanyStore.cs"] = 1, // the SCI's row lock, as a property's: writes nothing
        ["src/RealEstate/Nid.RealEstate.Infrastructure/Persistence/DvfRunLog.cs"] = 3, // dvf_run: excluded
        ["src/RealEstate/Nid.RealEstate.Infrastructure/Persistence/DvfSaleStore.cs"] = 5, // dvf_sale, dvf_load: excluded (reference data, like irl): a département-year's replacement, the purges
        ["src/RealEstate/Nid.RealEstate.Infrastructure/Persistence/IrlRunLog.cs"] = 3, // irl_run: excluded
        ["src/RealEstate/Nid.RealEstate.Infrastructure/Persistence/IrlStore.cs"] = 1, // irl: excluded (reference data, like fx_rate)
        ["src/RealEstate/Nid.RealEstate.Infrastructure/Persistence/LoanStore.cs"] = 1, // the loan's row lock (3A2 precision 5): writes nothing
        ["src/RealEstate/Nid.RealEstate.Infrastructure/Persistence/PropertyStore.cs"] = 1, // the property's row lock (3C1 precision 4): writes nothing
    };

    [GeneratedRegex(@"\.Execute(SqlRaw|SqlInterpolated|Sql|Update|Delete)Async\(")]
    private static partial Regex BulkStatement();

    [Fact]
    public void Bulk_statements_appear_only_where_decided()
    {
        var root = RepositoryRoot();
        var found = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}")
                && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Select(f => (File: Path.GetRelativePath(root, f).Replace('\\', '/'), Count: BulkStatement().Matches(File.ReadAllText(f)).Count))
            .Where(x => x.Count > 0)
            .ToDictionary(x => x.File, x => x.Count);

        Assert.Equal(AllowedBulkStatements.OrderBy(p => p.Key), found.OrderBy(p => p.Key));
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Nid.slnx")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Nid.slnx not found above the test binaries.");
    }
}
