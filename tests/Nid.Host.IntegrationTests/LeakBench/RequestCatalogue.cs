using Nid.RealEstate.Domain;
using Nid.Tax.Application;
using Nid.Tax.Contracts;
using Nid.Banking.Application;
using Nid.Banking.Application.Operations;
using Nid.Banking.Contracts;
using Nid.Tax.Domain;
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Nid.Core.Application;
using Nid.Core.Application.Admin;
using Nid.Core.Application.Calendar;
using Nid.Core.Application.Dashboard;
using Nid.Core.Application.Fx;
using Nid.Core.Application.Projection;
using Nid.Core.Application.Reports;
using Nid.Core.Application.Scenarios;
using Nid.Core.Domain.Scenarios;
using Nid.Core.Contracts;
using Nid.Documents.Application;
using Nid.Documents.Contracts;
using Nid.Childcare.Application;
using Nid.Childcare.Contracts;
using Nid.Assets.Application;
using Nid.Goals.Application;
using Nid.Goals.Contracts;
using Nid.Income.Application;
using Nid.Income.Contracts;
using Nid.Income.Domain;
using Nid.Investments.Application;
using Nid.Investments.Application.Prices;
using Nid.RealEstate.Application.Dvf;
using Nid.RealEstate.Application.Irl;
using Nid.Investments.Contracts;
using Nid.Platform;
using Nid.Platform.Admin;
using Nid.Platform.Audit;
using Nid.Platform.Contracts;
using Nid.Platform.Export;
using Nid.Platform.Import;
using Nid.Platform.Notifications;
using Nid.RealEstate.Application;
using Nid.RealEstate.Contracts;
using Nid.Subscriptions.Application;
using Nid.Subscriptions.Application.Catalog;
using Nid.Subscriptions.Contracts;
using NodaTime;
using UnambitiousFx.Synapse.Abstractions;
using Duration = Nid.Core.Contracts.Duration;
using Nid.TestSupport;

namespace Nid.Host.IntegrationTests.LeakBench;

// .Ok() is the test project's ResultAssertions helper (Task 3), not the store's private unwrapper.

/// <summary>How the bench builds one instance of a request, for a given item of the dataset.</summary>
public sealed record CatalogueEntry(Type RequestType, bool IsItemScoped, Func<MixedDataset, ItemId, object> Build)
{
    /// <summary>
    /// The bench's second axis: the same request aimed at <c>target</c> while naming a second, different
    /// item. <see cref="Build"/> alone only ever names one item, which is precisely why the bench reported
    /// full coverage while a purchase could grant to — and a delete cascade into — an item the actor may not
    /// write. Required of every item-scoped request whose payload can reach another <see cref="ItemId"/>,
    /// which <c>LeakBenchTests</c> checks by reflection; <c>null</c> when the request cannot name one.
    /// Asynchronous because a request may name the second item indirectly, through a row that has to exist
    /// first — a purchase id, for instance.
    /// </summary>
    public Func<MixedDataset, ItemId, ItemId, Task<object>>? BuildNamingAnother { get; init; }

    /// <summary>
    /// The provider axis: the request, as <c>actor</c> (a creation must name its creator among the owners), aimed at
    /// <c>target</c> while naming a provider only <em>another</em> item uses. A provider is visible through the
    /// subscriptions that use it (design §3.5), so linking one is a way to reach a second item; required of every
    /// request carrying a <c>ProviderKey</c>, which <c>LeakBenchTests</c> checks by reflection.
    /// </summary>
    public Func<MixedDataset, PersonId, ItemId, string, object>? BuildLinkingProvider { get; init; }

    /// <summary>
    /// The access the second axis expects on the second item: <c>Write</c> for a write reaching two items, <c>Read</c> for a link
    /// to an item the actor only has to read (spec 3C1 §3: a loan's property).
    /// </summary>
    public AccessKind SecondItemAccess { get; init; } = AccessKind.Write;

    /// <summary>
    /// A request that is not item-scoped but is built on a row's own resource (a document): the read scan runs it on every row rather
    /// than on S-A alone, and the bench checks each refusal against the row.
    /// </summary>
    public bool OnEveryRow { get; init; }

    /// <summary>
    /// #516: the request aimed at one resource of the dataset that is no registry item, for a request carrying its marker: a bank account
    /// (<see cref="MixedDataset.BankAccounts"/>), a bank line (<see cref="MixedDataset.BankLines"/>) or a proposal (<see cref="MixedDataset.Proposals"/>).
    /// Required of every such request, which <c>LeakBenchTests</c> checks by reflection; an allowed actor meets the request's own refusal
    /// (a stale version, an unknown dependent), never a write that would change who reads what.
    /// </summary>
    public Func<MixedDataset, Guid, object>? BuildOn { get; init; }
}

/// <summary>
/// Every request the bench knows how to run. Discovery is automatic, so a new request is found without
/// anyone remembering to list it here — and fails the bench until someone adds it (access-tests.md §6).
/// </summary>
public static class RequestCatalogue
{
    /// <summary>
    /// Every <c>Nid.*</c> assembly the composition root can reach. Derived, never transcribed: a module that
    /// 1D adds and wires into <c>AddNid</c> becomes visible to the bench because <c>Nid.Host</c> must
    /// reference it to call it — whereas a hand-written list would silently leave it unexamined while the
    /// bench reported full coverage.
    /// </summary>
    public static IReadOnlyList<Assembly> ModuleAssemblies { get; } = CompositionRootClosure();

    /// <summary>
    /// The <c>RegisterGroup</c>s Synapse generates, found in that same closure rather than listed by hand.
    /// Replaying one against <see cref="RecordingBuilder"/> is what access-tests.md §3.1 asks for: the
    /// requests the application actually registers.
    /// </summary>
    public static IReadOnlyList<IRegisterGroup> RegisterGroups { get; } = ModuleAssemblies
        .SelectMany(a => a.GetTypes())
        .Where(t => t is { IsAbstract: false, IsInterface: false, IsGenericTypeDefinition: false }
                    && typeof(IRegisterGroup).IsAssignableFrom(t)
                    && t.GetConstructor(Type.EmptyTypes) is not null)
        .OrderBy(t => t.FullName, StringComparer.Ordinal)
        .Select(t => (IRegisterGroup)Activator.CreateInstance(t)!)
        .ToList();

    /// <summary>Every concrete request type declared in the module assemblies.</summary>
    public static IReadOnlyList<Type> Declared
        => ModuleAssemblies
            .SelectMany(a => a.GetTypes())
            .Where(t => t is { IsAbstract: false, IsInterface: false, IsGenericTypeDefinition: false } && IsRequest(t))
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToList();

    /// <summary>Every request type Synapse is told to handle, read back from the generated register groups.</summary>
    public static IReadOnlyList<Type> Registered
    {
        get
        {
            var recorder = new RecordingBuilder();
            foreach (var group in RegisterGroups)
                group.Register(recorder);
            return recorder.Requests.OrderBy(t => t.FullName, StringComparer.Ordinal).ToList();
        }
    }

    /// <summary>
    /// What the bench must cover. The union of both discoveries on purpose: a request that is declared but
    /// never registered is unreachable and still has to be explained, and a request registered from an
    /// assembly the bench does not scan must not slip through either.
    /// </summary>
    /// <summary>A childminder's terms from <paramref name="from"/>: 4 € net, Mondays 08:00–17:30, 46 weeks.</summary>
    public static TermsInput BenchChildcareTerms(LocalDate from)
        => new(from, 4m, null, 0.1m, 4m, null, [new WeekType("Semaine type", 46, [new WeekdaySlot(IsoDayOfWeek.Monday, new LocalTime(8, 0), new LocalTime(17, 30), false)])]);

    public static IReadOnlyList<Type> Discover()
        => Declared.Union(Registered).OrderBy(t => t.FullName, StringComparer.Ordinal).ToList();

    public static IReadOnlyList<CatalogueEntry> Entries { get; } =
    [
        new(typeof(ListPersonsQuery), false, (_, _) => new ListPersonsQuery()),
        new(typeof(CreateDependentCommand), false, (_, _) => new CreateDependentCommand("bench-dependent")),
        new(typeof(RenameDependentCommand), false, (_, _) => new RenameDependentCommand(PersonId.New(), "bench-dependent")),
        new(typeof(DeleteDependentCommand), false, (_, _) => new DeleteDependentCommand(PersonId.New())),
        new(typeof(SetRetirementCommand), false,
            (_, _) => new SetRetirementCommand(PersonId.New(), null, 64)),
        new(typeof(ProvisionAdultCommand), false, (_, _) => new ProvisionAdultCommand("bench-subject", "bench", null)),
        new(typeof(UpdatePreferencesCommand), false,
            (_, _) => new UpdatePreferencesCommand(new PreferencesChange("sauge", null, null, null))),
        new(typeof(GetCapabilitiesQuery), false, (_, _) => new GetCapabilitiesQuery()),

        new(typeof(CollectDailyFxRatesCommand), false, (_, _) => new CollectDailyFxRatesCommand()),
        new(typeof(BackfillFxRatesCommand), false, (_, _) => new BackfillFxRatesCommand()),
        new(typeof(RequestFxSyncCommand), false, (_, _) => new RequestFxSyncCommand()),
        new(typeof(SetManualFxRateCommand), false,
            (_, _) => new SetManualFxRateCommand(new NodaTime.LocalDate(2025, 1, 2), "EUR", "0.95")),
        new(typeof(GetFxRatesQuery), false,
            (_, _) => new GetFxRatesQuery("EUR", new NodaTime.LocalDate(2025, 1, 1), new NodaTime.LocalDate(2025, 1, 31))),
        new(typeof(GetFxSyncRunsQuery), false, (_, _) => new GetFxSyncRunsQuery(null)),
        new(typeof(CollectPricesCommand), false, (_, _) => new CollectPricesCommand()),
        new(typeof(RequestPriceSyncCommand), false, (_, _) => new RequestPriceSyncCommand()),
        new(typeof(GetPriceRunsQuery), false, (_, _) => new GetPriceRunsQuery(null)),
        new(typeof(CollectIrlCommand), false, (_, _) => new CollectIrlCommand()),
        new(typeof(RequestIrlSyncCommand), false, (_, _) => new RequestIrlSyncCommand()),
        new(typeof(GetIrlAdminQuery), false, (_, _) => new GetIrlAdminQuery(null)),
        new(typeof(GetIrlRunsQuery), false, (_, _) => new GetIrlRunsQuery(null)),
        new(typeof(CollectDvfCommand), false, (_, _) => new CollectDvfCommand()),
        new(typeof(RequestDvfSyncCommand), false, (_, _) => new RequestDvfSyncCommand()),
        new(typeof(GetDvfRunsQuery), false, (_, _) => new GetDvfRunsQuery(null)),
        new(typeof(GetDvfDepartementsQuery), false, (_, _) => new GetDvfDepartementsQuery()),
        new(typeof(Nid.Core.Application.Series.ListSeriesQuery), false, (_, _) => new Nid.Core.Application.Series.ListSeriesQuery(VisibilityScope.Me, null, 1)),
        new(typeof(Nid.Core.Application.Series.GetSeriesPointsQuery), false, (_, _) => new Nid.Core.Application.Series.GetSeriesPointsQuery(VisibilityScope.Me, "cpi", null, null)),
        new(typeof(SetIrlValueCommand), false, (_, _) => new SetIrlValueCommand(2026, 2, 148.37m, new NodaTime.LocalDate(2026, 7, 12))),
        new(typeof(Nid.Core.Application.Inflation.CollectCpiCommand), false, (_, _) => new Nid.Core.Application.Inflation.CollectCpiCommand()),
        new(typeof(Nid.Core.Application.Inflation.RequestCpiSyncCommand), false, (_, _) => new Nid.Core.Application.Inflation.RequestCpiSyncCommand()),
        new(typeof(Nid.Core.Application.Inflation.GetCpiAdminQuery), false, (_, _) => new Nid.Core.Application.Inflation.GetCpiAdminQuery(null)),
        new(typeof(Nid.Core.Application.Inflation.GetCpiRunsQuery), false, (_, _) => new Nid.Core.Application.Inflation.GetCpiRunsQuery(null)),
        new(typeof(Nid.Ai.Application.RegisterWorkerCommand), false, (_, _) => new Nid.Ai.Application.RegisterWorkerCommand("GPU box", "https://worker.test:8443", Nid.Ai.Contracts.WorkerPlacement.Local, false)),
        new(typeof(Nid.Ai.Application.PairWorkerCommand), false, (_, _) => new Nid.Ai.Application.PairWorkerCommand(Guid.CreateVersion7(), new string('0', 64), "ABCDEFGH")),
        new(typeof(Nid.Ai.Application.ListWorkersQuery), false, (_, _) => new Nid.Ai.Application.ListWorkersQuery()),
        new(typeof(Nid.Ai.Application.SetRemoteWorkersAllowedCommand), false, (_, _) => new Nid.Ai.Application.SetRemoteWorkersAllowedCommand(false)),
        new(typeof(Nid.Ai.Application.SetWorkerSafeCommand), false, (_, _) => new Nid.Ai.Application.SetWorkerSafeCommand(Guid.CreateVersion7(), true)),
        new(typeof(Nid.Ai.Application.GetAiSettingsQuery), false, (_, _) => new Nid.Ai.Application.GetAiSettingsQuery()),
        new(typeof(Nid.Ai.Application.ListModelJobsQuery), false, (_, _) => new Nid.Ai.Application.ListModelJobsQuery(null, null, null)),
        new(typeof(Nid.Ai.Application.SetUseModeCommand), false, (_, _) => new Nid.Ai.Application.SetUseModeCommand("chat", "self_hosted")),
        new(typeof(Nid.Ai.Application.SetUseModelCommand), false, (_, _) => new Nid.Ai.Application.SetUseModelCommand("chat", null)),
        new(typeof(Nid.Ai.Application.SetAllowedKindsCommand), false, (_, _) => new Nid.Ai.Application.SetAllowedKindsCommand([])),
        new(typeof(Nid.Ai.Application.ListDeclaredModelsQuery), false, (_, _) => new Nid.Ai.Application.ListDeclaredModelsQuery()),
        new(typeof(Nid.Ai.Application.GetCloudSettingsQuery), false, (_, _) => new Nid.Ai.Application.GetCloudSettingsQuery()),
        new(typeof(Nid.Ai.Application.GetBudgetQuery), false, (_, _) => new Nid.Ai.Application.GetBudgetQuery()),
        new(typeof(Nid.Ai.Application.GetLlmUsageQuery), false, (_, _) => new Nid.Ai.Application.GetLlmUsageQuery(null)),
        new(typeof(Nid.Ai.Application.SetMonthlyBudgetCommand), false, (_, _) => new Nid.Ai.Application.SetMonthlyBudgetCommand(0m)),
        // #531: a conversation is no item; its author alone reaches it (AssistantConversationTests).
        new(typeof(Nid.Ai.Application.ListConversationsQuery), false, (_, _) => new Nid.Ai.Application.ListConversationsQuery(null)),
        new(typeof(Nid.Ai.Application.GetConversationQuery), false, (_, _) => new Nid.Ai.Application.GetConversationQuery(Guid.CreateVersion7())),
        new(typeof(Nid.Ai.Application.DeleteConversationCommand), false, (_, _) => new Nid.Ai.Application.DeleteConversationCommand(Guid.CreateVersion7())),
        new(typeof(Nid.Ai.Application.SetConversationRetentionCommand), false, (_, _) => new Nid.Ai.Application.SetConversationRetentionCommand(30)),
        // #533: one's own assistant, no item.
        new(typeof(Nid.Ai.Application.GetAssistantMeQuery), false, (_, _) => new Nid.Ai.Application.GetAssistantMeQuery()),
        new(typeof(Nid.Ai.Application.SetAssistantEnabledCommand), false, (_, _) => new Nid.Ai.Application.SetAssistantEnabledCommand(true)),
        new(typeof(Nid.Ai.Application.SetAssistantOffsiteCommand), false, (_, _) => new Nid.Ai.Application.SetAssistantOffsiteCommand("never")),
        new(typeof(Nid.Ai.Application.SetCloudRegionCommand), false, (_, _) => new Nid.Ai.Application.SetCloudRegionCommand("eea_ch_uk")),
        new(typeof(Nid.Ai.Application.EnableCloudProfileCommand), false, (_, _) => new Nid.Ai.Application.EnableCloudProfileCommand("anthropic-claude", new NodaTime.LocalDate(2026, 11, 22))),
        new(typeof(Nid.Ai.Application.DisableCloudProfileCommand), false, (_, _) => new Nid.Ai.Application.DisableCloudProfileCommand("anthropic-claude")),
        new(typeof(Nid.Ai.Application.SetProviderKeyCommand), false, (_, _) => new Nid.Ai.Application.SetProviderKeyCommand("anthropic", "sk-ant-leakbench-0123456789")),
        new(typeof(Nid.Ai.Application.RevokeProviderKeyCommand), false, (_, _) => new Nid.Ai.Application.RevokeProviderKeyCommand("anthropic")),
        new(typeof(Nid.Ai.Application.GetModelCapabilitiesQuery), false, (_, _) => new Nid.Ai.Application.GetModelCapabilitiesQuery()),
        new(typeof(Nid.Ai.Application.TestWorkerCommand), false, (_, _) => new Nid.Ai.Application.TestWorkerCommand(Guid.CreateVersion7())),
        // #622: the text job of B's private document, its text carrying B's label: A, admin, never reads it there.
        new(typeof(Nid.Ai.Application.GetModelJobQuery), false, (d, _) => new Nid.Ai.Application.GetModelJobQuery(d.PrivateJobB())),
        new(typeof(Nid.Ai.Application.RenameWorkerCommand), false, (_, _) => new Nid.Ai.Application.RenameWorkerCommand(Guid.CreateVersion7(), "Box")),
        new(typeof(Nid.Ai.Application.DisableWorkerCommand), false, (_, _) => new Nid.Ai.Application.DisableWorkerCommand(Guid.CreateVersion7())),
        new(typeof(Nid.Ai.Application.EnableWorkerCommand), false, (_, _) => new Nid.Ai.Application.EnableWorkerCommand(Guid.CreateVersion7())),
        new(typeof(Nid.Ai.Application.RevokeWorkerCommand), false, (_, _) => new Nid.Ai.Application.RevokeWorkerCommand(Guid.CreateVersion7())),
        new(typeof(Nid.Ai.Application.RotateWorkerKeyCommand), false, (_, _) => new Nid.Ai.Application.RotateWorkerKeyCommand(Guid.CreateVersion7())),
        new(typeof(Nid.Ai.Application.RefreshWorkerCommand), false, (_, _) => new Nid.Ai.Application.RefreshWorkerCommand(Guid.CreateVersion7())),
        new(typeof(Nid.Ai.Application.RotateNidKeyCommand), false, (_, _) => new Nid.Ai.Application.RotateNidKeyCommand()),
        new(typeof(Nid.Core.Application.Inflation.SetCpiValueCommand), false, (_, _) => new Nid.Core.Application.Inflation.SetCpiValueCommand(2026, 9, 103.4m)),
        new(typeof(Nid.Core.Application.Inflation.GetInflationQuery), false, (_, _) => new Nid.Core.Application.Inflation.GetInflationQuery()),
        new(typeof(SyncCatalogCommand), false, (_, _) => new SyncCatalogCommand()),
        new(typeof(RequestCatalogSyncCommand), false, (_, _) => new RequestCatalogSyncCommand()),
        new(typeof(GetCatalogRunsQuery), false, (_, _) => new GetCatalogRunsQuery(null)),
        new(typeof(ListProvidersQuery), false, (_, _) => new ListProvidersQuery(null)),
        new(typeof(ListLabelsQuery), false, (_, _) => new ListLabelsQuery()),
        new(typeof(CreateProviderCommand), false,
            (_, _) => new CreateProviderCommand("bench-provider", null, null, [CatalogLimits.OtherLabel])),
        new(typeof(GetProviderIconQuery), false, (_, _) => new GetProviderIconQuery(new string('0', 64))),

        new(typeof(ListAdultsQuery), false, (_, _) => new ListAdultsQuery()),
        new(typeof(PreRegisterAdultCommand), false, (_, _) => new PreRegisterAdultCommand("bench-adult", "bench@example.test")),
        new(typeof(DeletePendingAdultCommand), false, (_, _) => new DeletePendingAdultCommand(PersonId.New())),
        new(typeof(RevokeSessionsCommand), false, (data, _) => new RevokeSessionsCommand(data.App.AdultB)),
        new(typeof(ListAllPersonsQuery), false, (_, _) => new ListAllPersonsQuery()),
        new(typeof(RebindSubjectCommand), false, (data, _) => new RebindSubjectCommand(data.App.AdultB, "bench-sub")),
        new(typeof(RevokeMySessionsCommand), false, (_, _) => new RevokeMySessionsCommand()),
        new(typeof(ListMyTokensQuery), false, (_, _) => new ListMyTokensQuery()),
        new(typeof(GetMyPrivateItemsQuery), false, (_, _) => new GetMyPrivateItemsQuery()),
        new(typeof(GetItemSharingQuery), true, (_, item) => new GetItemSharingQuery(item)),
        // The twin keeps its level: a level changed here would change what the rest of the matrix expects.
        new(typeof(SetItemSharingCommand), true, (d, item) => new SetItemSharingCommand(item, d.ShareLevelOf(item))),
        new(typeof(CreateTokenCommand), false, (_, _) => new CreateTokenCommand("bench-token", TokenPresets.Read, 30)),
        new(typeof(RevokeMyTokenCommand), false, (_, _) => new RevokeMyTokenCommand(Guid.NewGuid())),
        // #80: the calendar feed; its read is the dashboard's « À venir », in the feed's scope.
        new(typeof(GetMyCalendarQuery), false, (_, _) => new GetMyCalendarQuery()),
        new(typeof(CreateCalendarFeedCommand), false, (_, _) => new CreateCalendarFeedCommand("me", false)),
        new(typeof(UpdateCalendarFeedCommand), false, (_, _) => new UpdateCalendarFeedCommand("me", true)),
        new(typeof(GetCalendarFeedQuery), false, (_, _) => new GetCalendarFeedQuery(new CalendarFeedOptions(VisibilityScope.Me, true))),
        new(typeof(GetCalendarQuery), false, (_, _) => new GetCalendarQuery(VisibilityScope.Me, new LocalDate(2025, 10, 1), new LocalDate(2025, 11, 30), null)),
        new(typeof(GetCalendarTimelineQuery), false, (_, _) => new GetCalendarTimelineQuery(VisibilityScope.Me, 10, null)),
        new(typeof(RevokeTokensCommand), false, (data, _) => new RevokeTokensCommand(data.App.AdultB)),
        // Issue 215: local accounts; their answers carry no item.
        new(typeof(CreatePasswordLinkCommand), false, (data, _) => new CreatePasswordLinkCommand(data.App.AdultB, NodaTime.Duration.FromHours(1))),
        new(typeof(RevokePasswordLinkCommand), false, (data, _) => new RevokePasswordLinkCommand(data.App.AdultB)),
        new(typeof(UnlockAccountCommand), false, (data, _) => new UnlockAccountCommand(data.App.AdultB)),
        new(typeof(CreateAdminAdultCommand), false, (_, _) => new CreateAdminAdultCommand("bench-admin", null)),
        new(typeof(SetAdminCommand), false, (data, _) => new SetAdminCommand(data.App.AdultA, true)),
        new(typeof(GetMyCredentialQuery), false, (_, _) => new GetMyCredentialQuery()),
        new(typeof(SetMyPasswordCommand), false, (_, _) => new SetMyPasswordCommand("bench-hash")),
        new(typeof(BeginMyTotpCommand), false, (_, _) => new BeginMyTotpCommand("bench-secret")),
        new(typeof(ConfirmMyTotpCommand), false, (_, _) => new ConfirmMyTotpCommand(1, ["bench-hash"], NodaTime.Instant.FromUnixTimeSeconds(0))),
        new(typeof(DisableMyTotpCommand), false, (_, _) => new DisableMyTotpCommand(1, null)),
        // Issue 517: the writes of a local sign-in; their answers carry no item.
        new(typeof(RecordLoginFailureCommand), false, (data, _) => new RecordLoginFailureCommand(data.App.AdultA, 5, NodaTime.Duration.FromMinutes(60))),
        new(typeof(RecordLoginSuccessCommand), false, (data, _) => new RecordLoginSuccessCommand(data.App.AdultA, null)),
        new(typeof(RehashPasswordCommand), false, (data, _) => new RehashPasswordCommand(data.App.AdultA, "bench-hash")),
        new(typeof(CompleteTwoStepCommand), false, (data, _) => new CompleteTwoStepCommand(data.App.AdultA, 1, null)),
        new(typeof(CompleteSetupCommand), false, (_, _) => new CompleteSetupCommand("bench", "bench", "bench-hash")),
        new(typeof(CompletePasswordLinkCommand), false, (_, _) => new CompletePasswordLinkCommand("nid_link_bench", "bench", "bench-hash")),
        new(typeof(RegenerateMyRecoveryCodesCommand), false, (_, _) => new RegenerateMyRecoveryCodesCommand(["bench-hash"])),
        new(typeof(ResetTotpCommand), false, (data, _) => new ResetTotpCommand(data.App.AdultB)),
        new(typeof(SubmitProposalCommand), true, (_, item) => new SubmitProposalCommand("nope", item, System.Text.Json.JsonDocument.Parse("{}").RootElement, null)),
        new(typeof(ApplyDirectCommand), true, (_, item) => new ApplyDirectCommand("nope", item, System.Text.Json.JsonDocument.Parse("{}").RootElement)),
        new(typeof(ListProposalsQuery), false, (_, _) => new ListProposalsQuery(null)),
        new(typeof(GetProposalQuery), false, (data, _) => new GetProposalQuery(data.Proposals["P-B"][2])) { BuildOn = (_, id) => new GetProposalQuery(id) },
        new(typeof(ApproveProposalCommand), false, (data, _) => new ApproveProposalCommand(data.Proposals["P-B"][0], 0, null)) { BuildOn = (_, id) => new ApproveProposalCommand(id, uint.MaxValue, null) },
        new(typeof(RejectProposalCommand), false, (data, _) => new RejectProposalCommand(data.Proposals["P-B"][0], 0, null)) { BuildOn = (_, id) => new RejectProposalCommand(id, uint.MaxValue, null) },
        new(typeof(DeleteProposalCommand), false, (data, _) => new DeleteProposalCommand(data.Proposals["P-B"][0], 0)) { BuildOn = (_, id) => new DeleteProposalCommand(id, uint.MaxValue) },
        new(typeof(GetHouseholdSettingsQuery), false, (_, _) => new GetHouseholdSettingsQuery()),
        new(typeof(UpdateHouseholdSettingsCommand), false, (_, _) => new UpdateHouseholdSettingsCommand(null, null, null)),
        new(typeof(GetBankingSettingsQuery), false, (_, _) => new GetBankingSettingsQuery()),
        new(typeof(UpdateBankingSettingsCommand), false, (_, _) => new UpdateBankingSettingsCommand()),
        new(typeof(ListJobsQuery), false, (_, _) => new ListJobsQuery()),
        new(typeof(GetJobQuery), false, (_, _) => new GetJobQuery("fx-daily", null)),
        new(typeof(GetJobRunQuery), false, (_, _) => new GetJobRunQuery("fx-daily", Guid.NewGuid())),
        new(typeof(GetSystemStatusQuery), false, (_, _) => new GetSystemStatusQuery()),
        new(typeof(ItemHistoryQuery), true, (_, item) => new ItemHistoryQuery(item, null, null)),
        new(typeof(MySecurityEventsQuery), false, (_, _) => new MySecurityEventsQuery(null, null)),
        new(typeof(SecurityJournalQuery), false, (_, _) => new SecurityJournalQuery(null, null)),

        new(typeof(ListSubscriptionsQuery), false,
            (_, _) => new ListSubscriptionsQuery(VisibilityScope.Me, null, null, null)),
        new(typeof(GetSubscriptionsOverviewQuery), false,
            (_, _) => new GetSubscriptionsOverviewQuery(VisibilityScope.Me)),
        new(typeof(GetSubscriptionChargesQuery), false,
            (_, _) => new GetSubscriptionChargesQuery(VisibilityScope.Me, null)),
        new(typeof(GetSubscriptionQuery), true,
            (_, item) => new GetSubscriptionQuery(item, null, null, null)),
        new(typeof(CreateSubscriptionCommand), false,
            (data, _) => new CreateSubscriptionCommand(
                "bench-created", Visibility.Shared, [new OwnerShare(data.App.AdultA, 10_000)], null, true, [], null))
        {
            BuildLinkingProvider = (_, actor, _, key) => new CreateSubscriptionCommand(
                "bench-linked", Visibility.Shared, [new OwnerShare(actor, 10_000)], key, true, [], null),
        },
        new(typeof(EditSubscriptionCommand), true,
            (_, item) => new EditSubscriptionCommand(item, AutoRenew: false, null, false, null))
        {
            BuildLinkingProvider = (_, _, target, key) => new EditSubscriptionCommand(target, null, null, false, null, key),
        },
        new(typeof(SetInsuranceCommand), true,
            (_, item) => new SetInsuranceCommand(item, new InsuranceDetails(InsuranceKind.Other, null, null, null, null, [])))
        {
            // Spec 2026-10-30 §8: an insurance links to a property its actor reads; the bench names the property twin of the other row.
            // A link kept from the request before is no new link, so each request starts without one.
            BuildNamingAnother = async (d, target, other) =>
            {
                await d.App.ClearInsuranceAsync(target);
                return new SetInsuranceCommand(target, new InsuranceDetails(InsuranceKind.Home, d.PropertyTwinOfSubscription(other), null, null, null, []));
            },
            SecondItemAccess = AccessKind.Read,
        },
        new(typeof(SetSubscriptionAssetCommand), true, (_, item) => new SetSubscriptionAssetCommand(item, null))
        {
            // #648: a subscription links to an asset its actor reads; the bench names the asset twin of the other row. A link kept
            // from the request before is no new link, so each request starts without one.
            BuildNamingAnother = async (d, target, other) =>
            {
                await d.App.ClearAssetLinkAsync(target);
                return new SetSubscriptionAssetCommand(target, d.AssetTwinOfSubscription(other));
            },
            SecondItemAccess = AccessKind.Read,
        },
        new(typeof(SubscriptionDeletionQuery), true, (_, item) => new SubscriptionDeletionQuery(item)),
        new(typeof(DeleteSubscriptionCommand), true, (_, item) => new DeleteSubscriptionCommand(item, 1)),
        new(typeof(DeleteInsuranceCommand), true,
            (_, item) => new DeleteInsuranceCommand(item)),
        new(typeof(ChangePriceCommand), true,
            (_, item) => new ChangePriceCommand(item, new NodaTime.LocalDate(2025, 6, 1), Money.Create(1m, Currency.Eur).Ok(), null, null, null, null)),
        new(typeof(OpenPhaseCommand), true,
            (_, item) => new OpenPhaseCommand(item, new BillingPhase(
                BillingPhaseId.New(), new LocalDate(2025, 1, 1), null,
                Money.Create(1m, Currency.Eur).Ok(), Duration.Create(1, DurationUnit.Month).Ok(),
                null, null, new Payer(PayerType.Household, null)))),
        new(typeof(ClosePhaseCommand), true,
            (_, item) => new ClosePhaseCommand(item, BillingPhaseId.New(), new LocalDate(2025, 6, 1))),
        new(typeof(UndoPriceChangeCommand), true, (_, item) => new UndoPriceChangeCommand(item, BillingPhaseId.New())),
        new(typeof(AddPurchaseCommand), true,
            (_, item) => new AddPurchaseCommand(item, new PurchaseDraft(
                new LocalDate(2025, 1, 1), "bench", Money.Create(1m, Currency.Eur).Ok(),
                new Payer(PayerType.Household, null), PurchaseKind.PrepaidTerm,
                [new GrantDraft(null, Duration.Create(1, DurationUnit.Month).Ok(), CoverageSource.Paid, null)], null, null)))
        {
            // Grants are what makes one purchase touch two subscriptions: the route's, and any other.
            BuildNamingAnother = (_, target, other) => Task.FromResult<object>(new AddPurchaseCommand(target, new PurchaseDraft(
                new LocalDate(2025, 1, 1), "bench-two", Money.Create(1m, Currency.Eur).Ok(),
                new Payer(PayerType.Household, null), PurchaseKind.PrepaidTerm,
                [
                    new GrantDraft(null, Duration.Create(1, DurationUnit.Month).Ok(), CoverageSource.Paid, null),
                    new GrantDraft(other, Duration.Create(1, DurationUnit.Month).Ok(), CoverageSource.Paid, null),
                ], null, null))),
        },
        new(typeof(DeletePurchaseCommand), true,
            (_, item) => new DeletePurchaseCommand(item, PurchaseId.New()))
        {
            // A delete names its second item indirectly: the purchase carries grants to both, and removing
            // it cascades into both. The row has to exist before the request can point at it.
            BuildNamingAnother = async (data, target, other) =>
                new DeletePurchaseCommand(target, await data.App.SeedPurchaseGrantingToAsync(target, other)),
        },

        // Import sessions are the person's own, not items: B naming A's session id is the same 404 as a
        // random id, which ImportTests checks endpoint by endpoint (SessionTests, BatchTests).
        new(typeof(StartImportCommand), false,
            (_, _) => new StartImportCommand("nid.data", 1, new Dictionary<string, PersonId>())),
        new(typeof(GetImportQuery), false, (_, _) => new GetImportQuery(Guid.NewGuid())),
        new(typeof(ListImportsQuery), false, (_, _) => new ListImportsQuery()),
        new(typeof(CancelImportCommand), false, (_, _) => new CancelImportCommand(Guid.NewGuid())),
        new(typeof(PutBatchCommand), false,
            (_, _) => new PutBatchCommand(Guid.NewGuid(), "persons", 0, new string('0', 64), JsonDocument.Parse("[]").RootElement)),
        new(typeof(ValidateImportCommand), false, (_, _) => new ValidateImportCommand(Guid.NewGuid())),
        new(typeof(CommitImportCommand), false, (_, _) => new CommitImportCommand(Guid.NewGuid())),

        // Notifications are the person's own rows, filtered by visibility on read (notifications design §4): B naming A's
        // notification id is the same 404 as a random id, which NotificationEndpointTests checks. The evaluation is admin-only
        // and per person; it names no item. The preferences are the person's own row, keyed by the actor.
        new(typeof(ListNotificationsQuery), false, (_, _) => new ListNotificationsQuery(NotificationList.Todo, null, null)),
        new(typeof(CountNotificationsQuery), false, (_, _) => new CountNotificationsQuery()),
        new(typeof(ReadNotificationCommand), false, (_, _) => new ReadNotificationCommand(Guid.NewGuid())),
        new(typeof(ReadAllNotificationsCommand), false, (_, _) => new ReadAllNotificationsCommand()),
        new(typeof(SnoozeNotificationCommand), false, (_, _) => new SnoozeNotificationCommand(Guid.NewGuid(), null, SnoozePreset.Week)),
        new(typeof(DismissNotificationCommand), false, (_, _) => new DismissNotificationCommand(Guid.NewGuid())),
        new(typeof(EvaluateNotificationsCommand), false, (_, _) => new EvaluateNotificationsCommand()),
        new(typeof(DispatchNotificationsCommand), false, (_, _) => new DispatchNotificationsCommand()),
        new(typeof(SendDigestsCommand), false, (_, _) => new SendDigestsCommand()),
        new(typeof(TestChannelCommand), false, (_, _) => new TestChannelCommand("email")),
        new(typeof(GetAdminNotificationsQuery), false, (_, _) => new GetAdminNotificationsQuery(null)),
        new(typeof(AdminTestChannelCommand), false, (_, _) => new AdminTestChannelCommand("email")),
        new(typeof(SetDiscordWebhookCommand), false, (_, _) => new SetDiscordWebhookCommand("https://discord.com/api/webhooks/1/x")),
        new(typeof(RemoveDiscordWebhookCommand), false, (_, _) => new RemoveDiscordWebhookCommand()),
        new(typeof(SetHouseholdWebhookCommand), false, (_, _) => new SetHouseholdWebhookCommand("https://discord.com/api/webhooks/1/x")),
        new(typeof(RemoveHouseholdWebhookCommand), false, (_, _) => new RemoveHouseholdWebhookCommand()),
        new(typeof(GetNotificationPreferencesQuery), false, (_, _) => new GetNotificationPreferencesQuery()),
        new(typeof(SaveNotificationPreferencesCommand), false, (_, _) => new SaveNotificationPreferencesCommand(
            false, ActionMode.Immediate, InfoMode.Digest, DigestFrequency.Weekly, 1, new Dictionary<string, int>(), new Dictionary<string, decimal>(), 0)),

        // The export is the reader's own view of what they can read; its views expose every exported item to the
        // output guard (1D2 design §6), and ExportPrivacyTests checks the content.
        new(typeof(ExportManifestQuery), false, (_, _) => new ExportManifestQuery()),
        new(typeof(ExportPageQuery), false, (_, _) => new ExportPageQuery("subscriptions", null, null)),
        new(typeof(ExportPageQuery), false, (_, _) => new ExportPageQuery("envelopes", null, null)),
        new(typeof(ExportPageQuery), false, (_, _) => new ExportPageQuery("income_sources", null, null)),
        new(typeof(ExportPageQuery), false, (_, _) => new ExportPageQuery("income_phases", null, null)),
        new(typeof(ExportPageQuery), false, (_, _) => new ExportPageQuery("properties", null, null)),
        new(typeof(ExportPageQuery), false, (_, _) => new ExportPageQuery("property_recurring_costs", null, null)),
        new(typeof(ExportPageQuery), false, (_, _) => new ExportPageQuery("tenancies", null, null)),
        new(typeof(ExportPageQuery), false, (_, _) => new ExportPageQuery("loans", null, null)),
        new(typeof(ExportPageQuery), false, (_, _) => new ExportPageQuery("loan_phases", null, null)),
        new(typeof(ExportPageQuery), false, (_, _) => new ExportPageQuery("loan_insurances", null, null)),
        new(typeof(ExportPageQuery), false, (_, _) => new ExportPageQuery("loan_fees", null, null)),
        new(typeof(ExportPageQuery), false, (_, _) => new ExportPageQuery("loan_events", null, null)),
        new(typeof(ExportPageQuery), false, (_, _) => new ExportPageQuery("loan_bank_schedule", null, null)),
        new(typeof(ExportPageQuery), false, (_, _) => new ExportPageQuery("valuations", null, null)),
        new(typeof(ExportPageQuery), false, (_, _) => new ExportPageQuery("flows", null, null)),
        new(typeof(ExportPageQuery), false, (_, _) => new ExportPageQuery("holdings", null, null)),
        new(typeof(ExportPageQuery), false, (_, _) => new ExportPageQuery("holding_snapshots", null, null)),
        new(typeof(ExportPageQuery), false, (_, _) => new ExportPageQuery("holding_movements", null, null)),
        new(typeof(ExportPageQuery), false, (_, _) => new ExportPageQuery("goals", null, null)),
        new(typeof(ExportPageQuery), false, (_, _) => new ExportPageQuery("assets", null, null)),
        // Bank sync D24: A's account on her private envelope and its two lines, named after her private label, never reach B's export.
        new(typeof(ExportPageQuery), false, (_, _) => new ExportPageQuery("bank_accounts", null, null)),
        new(typeof(ExportPageQuery), false, (_, _) => new ExportPageQuery("bank_transactions", null, null)),
        new(typeof(ExportPageQuery), false, (_, _) => new ExportPageQuery("bank_links", null, null)),
        new(typeof(ExportPageQuery), false, (_, _) => new ExportPageQuery("bank_rules", null, null)),

        new(typeof(ListEnvelopesQuery), false, (_, _) => new ListEnvelopesQuery(VisibilityScope.Me, true)),
        new(typeof(GetInvestmentsOverviewQuery), false, (_, _) => new GetInvestmentsOverviewQuery(VisibilityScope.Me, OverviewSpan.All)),
        new(typeof(GetInvestmentsPerformanceQuery), false, (_, _) => new GetInvestmentsPerformanceQuery(VisibilityScope.Me, new LocalDate(2024, 12, 31), new LocalDate(2025, 10, 15))),
        new(typeof(GetInvestmentsHoldingsQuery), false, (_, _) => new GetInvestmentsHoldingsQuery(VisibilityScope.Me)),
        new(typeof(SaveFeeReferencesCommand), false, (_, _) => new SaveFeeReferencesCommand(FeesProjection.Defaults)),
        new(typeof(GetRoutineQuery), false, (_, _) => new GetRoutineQuery(null)),
        new(typeof(GetEnvelopeQuery), true, (_, item) => new GetEnvelopeQuery(item)),
        new(typeof(EditEnvelopeCommand), true, (_, item) => new EditEnvelopeCommand(item, null, null, new EnvelopeChange(Note: "bench"), null)),
        new(typeof(CreateEnvelopeCommand), false, (d, _) => new CreateEnvelopeCommand("bench", "savings", Currency.Eur, Visibility.Shared,
            [new OwnerShare(d.App.AdultA, 10_000)], null, null, null, null, null, null, null, null)),

        // A fact id is looked up by (id, item_id) in the Core (2A), so a fact id alone can never reach another
        // item: no BuildNamingAnother (CarriesItemIds only matches ItemId itself; a Guid fact id does not).
        new(typeof(RecordValuationCommand), true, (_, item) => new RecordValuationCommand(item, new LocalDate(2025, 1, 1), Money.Create(1m, Currency.Eur).Ok(), null)),
        new(typeof(VoidValuationCommand), true, (_, item) => new VoidValuationCommand(item, Guid.NewGuid())),
        new(typeof(RecordFlowCommand), true, (_, item) => new RecordFlowCommand(item, new FlowDraft(new LocalDate(2025, 1, 1), "contribution", Money.Create(1m, Currency.Eur).Ok(), null, null, null))),
        new(typeof(RecordFlowsCommand), true, (_, item) => new RecordFlowsCommand(item, [new FlowDraft(new LocalDate(2025, 1, 1), "contribution", Money.Create(1m, Currency.Eur).Ok(), null, null, null)])),
        new(typeof(CorrectFlowCommand), true, (_, item) => new CorrectFlowCommand(item, Guid.NewGuid(), new FlowDraft(new LocalDate(2025, 1, 1), "contribution", Money.Create(1m, Currency.Eur).Ok(), null, null, null))),
        new(typeof(VoidFlowCommand), true, (_, item) => new VoidFlowCommand(item, Guid.NewGuid())),

        new(typeof(TransferCommand), true, (_, item) => new TransferCommand(item, item, new LocalDate(2025, 1, 1), Money.Create(1m, Currency.Eur).Ok(), null))
        {
            // A transfer names two envelopes: the route's source, and its destination. The base Build names
            // the source twice — it is refused on its own merits (investments.transfer_same_envelope) before
            // the destination's access is even checked, so it never manufactures a bogus item-not-found.
            BuildNamingAnother = (_, target, other) => Task.FromResult<object>(
                new TransferCommand(target, other, new LocalDate(2025, 1, 1), Money.Create(1m, Currency.Eur).Ok(), null)),
        },
        new(typeof(CloseEnvelopeCommand), true, (_, item) => new CloseEnvelopeCommand(item, new LocalDate(2025, 1, 1), null)),
        new(typeof(ReopenEnvelopeCommand), true, (_, item) => new ReopenEnvelopeCommand(item)),
        new(typeof(EnvelopeDeletionQuery), true, (_, item) => new EnvelopeDeletionQuery(item)),
        new(typeof(DeleteEnvelopeCommand), true, (_, item) => new DeleteEnvelopeCommand(item, 1)),
        new(typeof(GetEnvelopeSeriesQuery), true, (_, item) => new GetEnvelopeSeriesQuery(item)),
        new(typeof(GetPeriodPerformanceQuery), true, (_, item) => new GetPeriodPerformanceQuery(item, new LocalDate(2025, 1, 1), new LocalDate(2025, 6, 30))),
        new(typeof(AddHoldingCommand), true, (_, item) => new AddHoldingCommand(item, new HoldingDraft("Fonds", null, "fund", null, null, null, null, null, null, null, null))),
        new(typeof(AddHoldingsCommand), true, (_, item) => new AddHoldingsCommand(item, [new HoldingDraft("Fonds", null, "fund", null, null, null, null, null, null, null, null)])),
        new(typeof(EditHoldingCommand), true, (_, item) => new EditHoldingCommand(item, Guid.NewGuid(), new HoldingDraft("Fonds", null, "fund", null, null, null, null, null, null, null, null), 1)),
        new(typeof(DeleteHoldingCommand), true, (_, item) => new DeleteHoldingCommand(item, Guid.NewGuid(), 1)),
        new(typeof(AcceptHoldingPriceCommand), true, (_, item) => new AcceptHoldingPriceCommand(item, Guid.NewGuid(), new LocalDate(2025, 1, 1))),
        new(typeof(RecordHoldingsSnapshotCommand), true, (_, item) => new RecordHoldingsSnapshotCommand(item, null,
            new SnapshotDraft(new LocalDate(2025, 1, 1), null, true, [new SnapshotLineDraft(Guid.NewGuid(), null, null, Money.Create(1m, Currency.Eur).Ok(), null)], false))),
        new(typeof(DeleteHoldingsSnapshotCommand), true, (_, item) => new DeleteHoldingsSnapshotCommand(item, Guid.NewGuid())),
        new(typeof(GetHoldingsQuery), true, (_, item) => new GetHoldingsQuery(item, null)),
        new(typeof(ListHoldingsSnapshotsQuery), true, (_, item) => new ListHoldingsSnapshotsQuery(item)),
        new(typeof(AddHoldingMovementCommand), true, (_, item) => new AddHoldingMovementCommand(item, Guid.NewGuid(),
            new MovementDraft(new LocalDate(2025, 1, 1), "fee", null, null, Money.Create(1m, Currency.Eur).Ok(), null, null, null))),
        new(typeof(AddHoldingMovementsCommand), true, (_, item) => new AddHoldingMovementsCommand(item, [new HoldingMovementLine(Guid.NewGuid(),
            new MovementDraft(new LocalDate(2025, 1, 1), "fee", null, null, Money.Create(1m, Currency.Eur).Ok(), null, null, null))])),
        new(typeof(RecordSwitchCommand), true, (_, item) => new RecordSwitchCommand(item, new SwitchDraft(new LocalDate(2025, 1, 1), false,
            [new SwitchLegDraft(Guid.NewGuid(), Money.Create(1m, Currency.Eur).Ok(), null, null)], [new SwitchLegDraft(Guid.NewGuid(), Money.Create(1m, Currency.Eur).Ok(), null, null)], null))),
        new(typeof(ListHoldingMovementsQuery), true, (_, item) => new ListHoldingMovementsQuery(item, Guid.NewGuid())),
        new(typeof(GetHoldingBreakdownQuery), true, (_, item) => new GetHoldingBreakdownQuery(item, Guid.NewGuid())),
        new(typeof(RecordHoldingBreakdownCommand), true, (_, item) => new RecordHoldingBreakdownCommand(item, Guid.NewGuid(), new LocalDate(2025, 1, 1),
            [new BreakdownPart("france", 100m)], null)),
        new(typeof(DeleteHoldingBreakdownCommand), true, (_, item) => new DeleteHoldingBreakdownCommand(item, Guid.NewGuid(), new LocalDate(2025, 1, 1))),
        new(typeof(GetHoldingSeriesQuery), true, (_, item) => new GetHoldingSeriesQuery(item, Guid.NewGuid())),
        new(typeof(GetHoldingPerformanceQuery), true, (_, item) => new GetHoldingPerformanceQuery(item, Guid.NewGuid(), new LocalDate(2025, 1, 1), new LocalDate(2025, 6, 30))),
        new(typeof(SaveCostReportCommand), true, (_, item) => new SaveCostReportCommand(item, Guid.NewGuid(), 2024,
            new CostReportDraft(8m, 2.5m, 5.5m, null, null, null, null, null))),
        new(typeof(GetCostReportQuery), true, (_, item) => new GetCostReportQuery(item, Guid.NewGuid(), 2024)),
        new(typeof(ListCostReportsQuery), true, (_, item) => new ListCostReportsQuery(item, Guid.NewGuid())),

        new(typeof(RecordRoutineCommand), false, (_, _) => new RecordRoutineCommand(new LocalDate(2025, 1, 31), [])),
        new(typeof(UndoRoutineCommand), false, (_, _) => new UndoRoutineCommand([])),

        new(typeof(ListIncomeSourcesQuery), false, (_, _) => new ListIncomeSourcesQuery(VisibilityScope.Me, true)),
        new(typeof(GetIncomeOverviewQuery), false, (_, _) => new GetIncomeOverviewQuery(VisibilityScope.Me, OverviewPeriod.Year, null, null, null, true)),
        new(typeof(GetDashboardQuery), false, (_, _) => new GetDashboardQuery(VisibilityScope.Me)),
        new(typeof(GetNetWorthHistoryQuery), false, (_, _) => new GetNetWorthHistoryQuery(VisibilityScope.Me, NetWorthPeriod.All)),
        new(typeof(GetMonthChangesQuery), false, (_, _) => new GetMonthChangesQuery(VisibilityScope.Me)),
        new(typeof(GetYearReviewQuery), false, (_, _) => new GetYearReviewQuery(null, VisibilityScope.Me)),
        new(typeof(GetPassiveIncomeQuery), false, (_, _) => new GetPassiveIncomeQuery(VisibilityScope.Me)),
        new(typeof(SaveAllocationTargetCommand), false, (_, _) => new SaveAllocationTargetCommand(new Dictionary<string, decimal>())),
        new(typeof(GetProjectionAssumptionsQuery), false, (_, _) => new GetProjectionAssumptionsQuery()),
        new(typeof(SaveProjectionAssumptionsCommand), false, (_, _) => new SaveProjectionAssumptionsCommand(ProjectionDefaults.Assumptions)),
        new(typeof(PatchProjectionAssumptionsCommand), false, (_, _) => new PatchProjectionAssumptionsCommand(ProjectionProfiles.Prudent, new ProjectionOverrides(null, null, null, null, null))),
        new(typeof(GetProjectionProfilesQuery), false, (_, _) => new GetProjectionProfilesQuery()),
        new(typeof(GetProjectionQuery), false, (_, _) => new GetProjectionQuery(VisibilityScope.Me, ProjectionHorizon.Default)),
        new(typeof(GetRetirementQuery), false, (_, _) => new GetRetirementQuery(VisibilityScope.Me)),
        new(typeof(GetRetirementQuery), false, (_, _) => new GetRetirementQuery(VisibilityScope.Household)),
        new(typeof(GetTaxEstimateQuery), false, (_, _) => new GetTaxEstimateQuery(2025, VisibilityScope.Me)),
        new(typeof(GetTaxHistoryQuery), false, (_, _) => new GetTaxHistoryQuery(VisibilityScope.Me)),
        new(typeof(GetTaxChangesQuery), false, (_, _) => new GetTaxChangesQuery(2026, VisibilityScope.Me)),
        new(typeof(GetRental2044Query), false, (_, _) => new GetRental2044Query(2025, VisibilityScope.Me)),
        new(typeof(GetSaleTaxQuery), true, (_, item) => new GetSaleTaxQuery(VisibilityScope.Me, item)),
        new(typeof(SaveTaxProfileCommand), false, (_, _) => new SaveTaxProfileCommand(2025, TaxProfile.Empty, VisibilityScope.Me)),
        new(typeof(SaveWithholdingRatesCommand), false, (_, _) => new SaveWithholdingRatesCommand(2025, [], VisibilityScope.Me)),
        // Tax assessments spec §6: the notices are the declarants' own, no item involved.
        new(typeof(ListTaxAssessmentsQuery), false, (_, _) => new ListTaxAssessmentsQuery(VisibilityScope.Me, null)),
        new(typeof(GetTaxAssessmentQuery), false, (_, _) => new GetTaxAssessmentQuery(Guid.NewGuid())) { BuildOn = (_, id) => new GetTaxAssessmentQuery(id) },
        new(typeof(AddTaxAssessmentCommand), false, (d, _) => new AddTaxAssessmentCommand(BenchAssessment(d.App.AdultA))),
        // A stale version: a declarant meets the conflict, never a write.
        new(typeof(CorrectTaxAssessmentCommand), false, (d, _) => new CorrectTaxAssessmentCommand(Guid.NewGuid(), BenchAssessment(d.App.AdultA), 0))
        {
            BuildOn = (d, id) => new CorrectTaxAssessmentCommand(id, BenchAssessment(d.App.AdultA), uint.MaxValue),
        },
        // Deletes the notice for a declarant: last of the notice's entries on the resource axis.
        new(typeof(DeleteTaxAssessmentCommand), false, (_, _) => new DeleteTaxAssessmentCommand(Guid.NewGuid())) { BuildOn = (_, id) => new DeleteTaxAssessmentCommand(id) },
        new(typeof(SimulateTaxQuery), false, (_, _) => new SimulateTaxQuery(new TaxInputs(
            2025, [new TaxDeclarant("bench", 1m, EmploymentStatus.NonExecutive, 0m, 0m)], 0, 0, 0m, 0m, 0m, null, 0m, 0m, 0m, 0m, 0m, 0m, 0m))),
        // Scenario spec §5: the scenario requests run against the scenario twins; a replace may name a funding envelope, which the
        // actor only has to read (the envelope twin of the other row). A creation has no target, so it is not on the second axis:
        // ScenarioUseCaseTests checks its funding refusals. Delete archives its twin, so it comes after the other twin requests.
        new(typeof(ListScenariosQuery), false, (_, _) => new ListScenariosQuery(VisibilityScope.Me)),
        new(typeof(SimulateScenarioQuery), false, (_, _) => new SimulateScenarioQuery(VisibilityScope.Me, BenchScenario([]))),
        new(typeof(SummarizeFundingQuery), false, (_, _) => new SummarizeFundingQuery(VisibilityScope.Me, [200_000m], [20_000m], null)),
        new(typeof(GetScenarioDefaultsQuery), false, (_, _) => new GetScenarioDefaultsQuery(VisibilityScope.Me)),
        new(typeof(CreateScenarioCommand), false, (d, _) => new CreateScenarioCommand("bench", Visibility.Shared,
            [new OwnerShare(d.App.AdultA, 10_000)], VisibilityScope.Me, BenchScenario([]))),
        new(typeof(GetScenarioQuery), true, (_, item) => new GetScenarioQuery(item)),
        // The twin keeps its visibility: a private twin turned shared would change what the rest of the matrix expects.
        new(typeof(ReplaceScenarioCommand), true, (d, item) => new ReplaceScenarioCommand(item, "bench", d.VisibilityOf(item), VisibilityScope.Me, BenchScenario([])))
        {
            BuildNamingAnother = (d, target, other) => Task.FromResult<object>(new ReplaceScenarioCommand(
                target, "bench", d.VisibilityOf(target), VisibilityScope.Me, BenchScenario([new FundingLine(d.EnvelopeTwinOf(other), 100m)]))),
            SecondItemAccess = AccessKind.Read,
        },
        new(typeof(DeleteScenarioCommand), true, (_, item) => new DeleteScenarioCommand(item)),
        // Net worth projection spec §6 and §7: the projection requests run against the projection twins; a replace may name a purchase
        // scenario (or a loan, a property), which the actor only has to read: the purchase twin of the other row. A creation has no target;
        // ProjectionScenarioEndpointTests checks its refusals. The deletion is DeleteScenarioCommand's.
        new(typeof(SimulateProjectionScenarioQuery), false, (_, _) => new SimulateProjectionScenarioQuery(VisibilityScope.Me, BenchProjection())),
        new(typeof(CreateProjectionScenarioCommand), false, (d, _) => new CreateProjectionScenarioCommand("bench", Visibility.Shared,
            [new OwnerShare(d.App.AdultA, 10_000)], VisibilityScope.Me, BenchProjection())),
        new(typeof(GetProjectionScenarioQuery), true, (_, item) => new GetProjectionScenarioQuery(item)),
        new(typeof(ReplaceProjectionScenarioCommand), true, (d, item) => new ReplaceProjectionScenarioCommand(
            item, "bench", d.VisibilityOf(item), VisibilityScope.Me, BenchProjection()))
        {
            BuildNamingAnother = (d, target, other) => Task.FromResult<object>(new ReplaceProjectionScenarioCommand(
                target, "bench", d.VisibilityOf(target), VisibilityScope.Me, BenchProjection(PurchaseEvent(d.PurchaseTwinOf(other))))),
            SecondItemAccess = AccessKind.Read,
        },
        // Issue #416: the sale requests run against the sale twins, each selling its row's property twin; a replace may name another
        // property, which the actor only has to read. The simulation sells P-A's property twin, which B must not see exposed.
        new(typeof(SimulateSaleScenarioQuery), false, (d, _) => new SimulateSaleScenarioQuery(VisibilityScope.Me, BenchSale(d.Properties["P-A"]))),
        new(typeof(CreateSaleScenarioCommand), false, (d, _) => new CreateSaleScenarioCommand("bench", Visibility.Shared,
            [new OwnerShare(d.App.AdultA, 10_000)], VisibilityScope.Me, BenchSale(d.Properties["S-A"]))),
        new(typeof(GetSaleScenarioQuery), true, (_, item) => new GetSaleScenarioQuery(item)),
        new(typeof(ReplaceSaleScenarioCommand), true, (d, item) => new ReplaceSaleScenarioCommand(
            item, "bench", d.VisibilityOf(item), VisibilityScope.Me, BenchSale(d.PropertyTwinOfSale(item))))
        {
            BuildNamingAnother = (d, target, other) => Task.FromResult<object>(new ReplaceSaleScenarioCommand(
                target, "bench", d.VisibilityOf(target), VisibilityScope.Me, BenchSale(d.PropertyTwinOfSale(other)))),
            SecondItemAccess = AccessKind.Read,
        },
        // Spec §14: J-AB's projection twin (B's event on B's private loan, which A must not see) beside S-A's purchase twin, compared by
        // both adults; the scans check what the answer exposes. The 404s (unknown, deleted, private of the other adult, private outside
        // the scope) are ProjectionScenarioEndpointTests.Compare_*'s.
        new(typeof(CompareScenariosQuery), false, (d, item) => new CompareScenariosQuery(VisibilityScope.Me, ProjectionHorizon.Default,
            [d.ProjectionScenarios["J-AB"], d.PurchaseTwinOf(item)])),
        new(typeof(GetIncomeSourceQuery), true, (_, item) => new GetIncomeSourceQuery(item)),
        new(typeof(EditIncomeSourceCommand), true, (_, item) => new EditIncomeSourceCommand(item, null, null, new IncomeSourceChange(Note: "bench"))),
        new(typeof(CreateIncomeSourceCommand), false, (d, _) => new CreateIncomeSourceCommand("bench", "salary", Currency.Eur, Visibility.Shared,
            [new OwnerShare(d.App.AdultA, 10_000)], null, null,
            [new PhaseDraft("bench", new LocalDate(2025, 1, 1), null, Money.Create(1m, Currency.Eur).Ok(), Duration.Create(1, DurationUnit.Month).Ok(), null, null, null)])),

        // A phase id is looked up on the route's source only (IPhaseStore by source), so a phase id alone can never
        // reach another item: no BuildNamingAnother, as the envelope's facts.
        new(typeof(AddIncomePhaseCommand), true, (_, item) => new AddIncomePhaseCommand(item,
            new PhaseDraft("bench", new LocalDate(2025, 1, 1), null, Money.Create(1m, Currency.Eur).Ok(), Duration.Create(1, DurationUnit.Month).Ok(), null, null, null))),
        new(typeof(EditIncomePhaseCommand), true, (_, item) => new EditIncomePhaseCommand(item, Guid.NewGuid(),
            new PhaseDraft("bench", new LocalDate(2025, 1, 1), null, Money.Create(1m, Currency.Eur).Ok(), Duration.Create(1, DurationUnit.Month).Ok(), null, null, null), 1)),
        new(typeof(DeleteIncomePhaseCommand), true, (_, item) => new DeleteIncomePhaseCommand(item, Guid.NewGuid(), 1)),
        new(typeof(ChangeIncomePhaseCommand), true, (_, item) => new ChangeIncomePhaseCommand(item, "Salaire", new LocalDate(2025, 6, 1),
            Money.Create(1m, Currency.Eur).Ok(), null, null, null)),
        new(typeof(GetIncomeExpectedQuery), true, (_, item) => new GetIncomeExpectedQuery(item, new LocalDate(2025, 1, 1), new LocalDate(2025, 12, 31))),
        new(typeof(GetIncomeSourceOverviewQuery), true, (_, item) => new GetIncomeSourceOverviewQuery(item, "12m")),

        // A flow id is looked up on the route's source only (IFlows.ListAsync by item), so a flow id alone can never reach another item.
        new(typeof(RecordIncomeOneOffCommand), true, (_, item) => new RecordIncomeOneOffCommand(item, new LocalDate(2025, 1, 1),
            Money.Create(1m, Currency.Eur).Ok(), null)),
        new(typeof(CorrectIncomeOneOffCommand), true, (_, item) => new CorrectIncomeOneOffCommand(item, Guid.NewGuid(), new LocalDate(2025, 1, 1),
            Money.Create(1m, Currency.Eur).Ok(), null)),
        new(typeof(DeleteIncomeOneOffCommand), true, (_, item) => new DeleteIncomeOneOffCommand(item, Guid.NewGuid())),
        new(typeof(CloseIncomeSourceCommand), true, (_, item) => new CloseIncomeSourceCommand(item, new LocalDate(2020, 1, 1))),
        new(typeof(ReopenIncomeSourceCommand), true, (_, item) => new ReopenIncomeSourceCommand(item)),
        new(typeof(IncomeSourceDeletionQuery), true, (_, item) => new IncomeSourceDeletionQuery(item)),
        new(typeof(DeleteIncomeSourceCommand), true, (_, item) => new DeleteIncomeSourceCommand(item, 1)),

        new(typeof(ListGoalsQuery), false, (_, _) => new ListGoalsQuery(VisibilityScope.Me, true)),
        new(typeof(GetGoalQuery), true, (_, item) => new GetGoalQuery(item, VisibilityScope.Me)),
        new(typeof(EmergencyTargetQuery), false, (_, _) => new EmergencyTargetQuery(3, VisibilityScope.Me)),
        new(typeof(CreateGoalCommand), false, (d, _) => new CreateGoalCommand("bench", GoalKinds.Savings, 1000m, null, null, null, [],
            Visibility.Shared, [new OwnerShare(d.App.AdultA, 10_000)])),
        // Version 1 is never a row's xmin: an allowed writer meets goals.conflict, never an access refusal.
        new(typeof(EditGoalCommand), true, (_, item) => new EditGoalCommand(item, "bench", 1000m, null, null, null, [], 1))
        {
            // D10: a goal links an envelope its actor sees; the bench names the envelope twin of the other row, at 1 bp so that the
            // links its successful runs leave never fill an envelope. The goal's current version, so an allowed edit succeeds.
            BuildNamingAnother = async (d, target, other) =>
            {
                await using var scope = d.App.Services.CreateAsyncScope();
                var version = (await scope.ServiceProvider.GetRequiredService<IGoalStore>().FindAsync(target, default))!.Version;
                return new EditGoalCommand(target, "bench", 1000m, null, null, null, [new FundingShare(d.EnvelopeTwinOf(other), 1)], version);
            },
            SecondItemAccess = AccessKind.Read,
        },
        new(typeof(CloseGoalCommand), true, (_, item) => new CloseGoalCommand(item)),
        new(typeof(GoalDeletionQuery), true, (_, item) => new GoalDeletionQuery(item)),
        // Version 1 is never a row's xmin: an allowed writer meets a conflict, never an access refusal.
        new(typeof(DeleteGoalCommand), true, (_, item) => new DeleteGoalCommand(item, 1)),
        new(typeof(ReopenGoalCommand), true, (_, item) => new ReopenGoalCommand(item)),
        new(typeof(PutGoalProgressCommand), true, (_, item) => new PutGoalProgressCommand(item, new LocalDate(2025, 1, 1), 100m)),
        new(typeof(DeleteGoalProgressCommand), true, (_, item) => new DeleteGoalProgressCommand(item, new LocalDate(2025, 1, 1))),

        new(typeof(ListAssetsQuery), false, (_, _) => new ListAssetsQuery(VisibilityScope.Me, new AssetFilter(null, null, false, null, 1))),
        new(typeof(GetAssetQuery), true, (_, item) => new GetAssetQuery(item)),
        new(typeof(AssetDeletionQuery), true, (_, item) => new AssetDeletionQuery(item)),
        new(typeof(CreateAssetCommand), false, (d, _) => new CreateAssetCommand("bench", BenchAsset, null, null, null, Visibility.Shared,
            [new OwnerShare(d.App.AdultA, 10_000)])),
        // Version 1 is never a row's xmin: an allowed writer meets assets.conflict, never an access refusal.
        new(typeof(EditAssetCommand), true, (_, item) => new EditAssetCommand(item, "bench", BenchAsset, 1)),
        new(typeof(ArchiveAssetCommand), true, (_, item) => new ArchiveAssetCommand(item)),
        new(typeof(UnarchiveAssetCommand), true, (_, item) => new UnarchiveAssetCommand(item)),
        new(typeof(DeleteAssetCommand), true, (_, item) => new DeleteAssetCommand(item, 1)),
        new(typeof(RecordAssetValuationCommand), true, (_, item) => new RecordAssetValuationCommand(item, new LocalDate(2025, 1, 1), 1m, null)),
        // A valuation id is looked up on the route's asset only, so an id alone can never reach another item.
        new(typeof(VoidAssetValuationCommand), true, (_, item) => new VoidAssetValuationCommand(item, Guid.NewGuid())),
        // A reading is looked up on the route's asset only.
        new(typeof(DeleteMileageReadingCommand), true, (_, item) => new DeleteMileageReadingCommand(item, new LocalDate(2025, 1, 1))),
        new(typeof(ListAssetCostsQuery), true, (_, item) => new ListAssetCostsQuery(item, null)),
        new(typeof(GetOwnershipCostQuery), true, (_, item) => new GetOwnershipCostQuery(item, null)),
        new(typeof(RecordAssetCostCommand), true, (_, item) => new RecordAssetCostCommand(item, new AssetCostDraft(new LocalDate(2025, 1, 1), 1m, "service", null))),
        new(typeof(CorrectAssetCostCommand), true, (_, item) => new CorrectAssetCostCommand(item, Guid.NewGuid(), new AssetCostDraft(new LocalDate(2025, 1, 1), 1m, "service", null))),
        // As a valuation id: a flow id is looked up on the route's asset only, so an id alone can never reach another item.
        new(typeof(VoidAssetCostCommand), true, (_, item) => new VoidAssetCostCommand(item, Guid.NewGuid())),

        new(typeof(ListChildcareQuery), false, (_, _) => new ListChildcareQuery(VisibilityScope.Me, true)),
        new(typeof(GetChildcareQuery), true, (_, item) => new GetChildcareQuery(item)),
        new(typeof(CreateChildcareCommand), false, (d, _) => new CreateChildcareCommand("bench", d.App.Dependent, new CarerInput("bench", null, null),
            BenchChildcareTerms(new LocalDate(2025, 9, 1)), [], Visibility.Shared, [new OwnerShare(d.App.AdultA, 10_000)])),
        // Version 1 is never a row's xmin: an allowed writer meets childcare.conflict, never an access refusal.
        new(typeof(EditChildcareCommand), true, (_, item) => new EditChildcareCommand(item, "bench", new CarerInput("bench", null, null),
            BenchChildcareTerms(new LocalDate(2025, 9, 1)), 1)),
        new(typeof(ReviseChildcareCommand), true, (_, item) => new ReviseChildcareCommand(item, BenchChildcareTerms(new LocalDate(2026, 1, 1)))),
        new(typeof(SetUnpaidAbsencesCommand), true, (_, item) => new SetUnpaidAbsencesCommand(item, new LocalDate(2025, 9, 1), AbsenceCodes.DefaultUnpaid)),
        new(typeof(ReplaceGapsCommand), true, (_, item) => new ReplaceGapsCommand(item, [])),
        new(typeof(SetWeekOverrideCommand), true, (_, item) => new SetWeekOverrideCommand(item, new LocalDate(2025, 9, 1), 0)),
        new(typeof(CloseChildcareCommand), true, (_, item) => new CloseChildcareCommand(item, new LocalDate(2030, 1, 1))),
        new(typeof(ReopenChildcareCommand), true, (_, item) => new ReopenChildcareCommand(item)),
        new(typeof(ChildcareDeletionQuery), true, (_, item) => new ChildcareDeletionQuery(item)),
        new(typeof(DeleteChildcareCommand), true, (_, item) => new DeleteChildcareCommand(item, 1)),
        new(typeof(ListStatementsQuery), true, (_, item) => new ListStatementsQuery(item)),
        new(typeof(GetStatementQuery), true, (_, item) => new GetStatementQuery(item, new YearMonth(2025, 9))),
        new(typeof(GetChildcareYearQuery), true, (_, item) => new GetChildcareYearQuery(item, 2025)),
        // #94: a nanny at home.
        new(typeof(ListNanniesQuery), false, (_, _) => new ListNanniesQuery(VisibilityScope.Me, true)),
        new(typeof(GetNannyQuery), true, (_, item) => new GetNannyQuery(item, 2025)),
        new(typeof(CreateNannyCommand), false, (d, _) => new CreateNannyCommand("bench", Visibility.Shared, [new OwnerShare(d.App.AdultA, 10_000)])),
        new(typeof(RenameNannyCommand), true, (_, item) => new RenameNannyCommand(item, "bench")),
        new(typeof(PutNannyMonthCommand), true, (_, item) => new PutNannyMonthCommand(item, new YearMonth(2025, 1), 1000m, 400m, null)),
        new(typeof(DeleteNannyMonthCommand), true, (_, item) => new DeleteNannyMonthCommand(item, new YearMonth(2025, 1))),
        new(typeof(CloseNannyCommand), true, (_, item) => new CloseNannyCommand(item)),
        new(typeof(ReopenNannyCommand), true, (_, item) => new ReopenNannyCommand(item)),
        new(typeof(NannyDeletionQuery), true, (_, item) => new NannyDeletionQuery(item)),
        new(typeof(DeleteNannyCommand), true, (_, item) => new DeleteNannyCommand(item, 1)),
        new(typeof(ContractEndQuery), true, (_, item) => new ContractEndQuery(item, new ContractEnd(EndReason.Withdrawal, new LocalDate(2026, 1, 5)))),
        new(typeof(GetSettlementQuery), true, (_, item) => new GetSettlementQuery(item)),
        // No days: an allowed writer meets the 422 on days, never an access refusal; version 1 is never stored.
        new(typeof(SaveStatementCommand), true, (_, item) => new SaveStatementCommand(item, new YearMonth(2025, 9), [], 0m, null, 1)),
        new(typeof(ValidateStatementCommand), true, (_, item) => new ValidateStatementCommand(item, new YearMonth(2025, 9), 1)),
        new(typeof(ReopenStatementCommand), true, (_, item) => new ReopenStatementCommand(item, new YearMonth(2025, 9))),
        new(typeof(DiscardStatementCommand), true, (_, item) => new DiscardStatementCommand(item, new YearMonth(2025, 9))),

        new(typeof(GetBankingStatusQuery), false, (_, _) => new GetBankingStatusQuery()),
        new(typeof(ListAspspsQuery), false, (_, _) => new ListAspspsQuery()),
        new(typeof(StartConnectionCommand), false, (_, _) => new StartConnectionCommand("bench", "https://test.localhost/api/v1/banking/callback")),
        new(typeof(RenewConnectionCommand), false, (_, _) => new RenewConnectionCommand(Guid.NewGuid(), "https://test.localhost/api/v1/banking/callback")),
        new(typeof(GetMyApplicationQuery), false, (_, _) => new GetMyApplicationQuery()),
        new(typeof(SaveMyApplicationCommand), false, (_, _) => new SaveMyApplicationCommand("bench", null)),
        new(typeof(DeleteMyApplicationCommand), false, (_, _) => new DeleteMyApplicationCommand()),
        new(typeof(TestMyApplicationCommand), false, (_, _) => new TestMyApplicationCommand("https://test.localhost/api/v1/banking/callback")),
        new(typeof(CompleteConnectionCommand), false, (_, _) => new CompleteConnectionCommand("bench", "code", null)),
        new(typeof(ListMyConnectionsQuery), false, (_, _) => new ListMyConnectionsQuery()),
        new(typeof(DeleteConnectionCommand), false, (_, _) => new DeleteConnectionCommand(Guid.NewGuid())),
        // Every account the actor reads: A's, on A's private envelope twin, must never reach B (MixedDataset seeds it).
        new(typeof(ListBankAccountsQuery), false, (_, _) => new ListBankAccountsQuery(null)),
        new(typeof(UpdateBankAccountCommand), false, (_, item) => new UpdateBankAccountCommand(Guid.NewGuid(), item.Value, false, null, false, null, null)) { BuildOn = (_, id) => new UpdateBankAccountCommand(id, null, false, null, false, null, null) },
        // #353: an account's latest lines and a card's likely account, for its readers only (« not found » otherwise).
        new(typeof(BankAccountOverviewQuery), false, (_, _) => new BankAccountOverviewQuery(Guid.NewGuid())) { BuildOn = (_, id) => new BankAccountOverviewQuery(id) },
        // #873: a merge's offered accounts and preview, rolled back: the actor's own accounts only (« not found » on another's).
        new(typeof(Nid.Banking.Application.Files.MergeBankAccountCommand), false, (_, _) => new Nid.Banking.Application.Files.MergeBankAccountCommand(Guid.NewGuid(), null, false, false))
            { BuildOn = (_, id) => new Nid.Banking.Application.Files.MergeBankAccountCommand(id, null, false, false) },
        new(typeof(Nid.Host.Composition.CreateBankAccountEnvelopeCommand), false,
            (_, _) => new Nid.Host.Composition.CreateBankAccountEnvelopeCommand(Guid.NewGuid(), "bench", "checking", false)) { BuildOn = (_, id) => new Nid.Host.Composition.CreateBankAccountEnvelopeCommand(id, "bench", "checking", false, Guid.NewGuid()) },
        new(typeof(Nid.Banking.Application.Sync.SyncAllCommand), false, (_, _) => new Nid.Banking.Application.Sync.SyncAllCommand()),
        new(typeof(Nid.Banking.Application.Sync.SyncMineCommand), false, (_, _) => new Nid.Banking.Application.Sync.SyncMineCommand(Guid.NewGuid(), new PsuHeaders(null, null))),
        new(typeof(Nid.Banking.Application.Sync.GetBankSyncRunsQuery), false, (_, _) => new Nid.Banking.Application.Sync.GetBankSyncRunsQuery(null)),
        new(typeof(GetBankingDiagnosticsQuery), false, (_, _) => new GetBankingDiagnosticsQuery("https://test.localhost/api/v1/banking/callback")),
        new(typeof(TestBankingConnectionCommand), false, (_, _) => new TestBankingConnectionCommand("https://test.localhost/api/v1/banking/callback")),
        // #414: answers nothing to read; the bench has no installation application, so it is refused.
        new(typeof(Nid.Banking.Application.TransferInstallationApplicationCommand), false, (_, _) => new Nid.Banking.Application.TransferInstallationApplicationCommand(Guid.NewGuid())),
        // An envelope's bank lines (and its card's): read by whoever reads the envelope, A's two on her private envelope never reach B.
        new(typeof(ListBankTransactionsQuery), true, (_, item) => new ListBankTransactionsQuery(item, null, null, 1, "all")),
        // #84: the operations page, unfiltered then filtered, over every readable account.
        new(typeof(Nid.Banking.Application.Operations.ListOperationsQuery), false, (_, _) => new Nid.Banking.Application.Operations.ListOperationsQuery(
            new Nid.Banking.Application.Operations.OperationFilter([], [], null, null, [], false, null, null, null, null, null), 1)),
        new(typeof(Nid.Banking.Application.Operations.ListOperationsQuery), false, (_, _) => new Nid.Banking.Application.Operations.ListOperationsQuery(
            new Nid.Banking.Application.Operations.OperationFilter([], [], null, null, [], true, "all", "out", 1m, 100m, "cb"), 1)),
        // #437: a spending figure's lines: its scope's accounts, the lines it counts.
        new(typeof(Nid.Banking.Application.Operations.ListOperationsQuery), false, (_, _) => new Nid.Banking.Application.Operations.ListOperationsQuery(
            new Nid.Banking.Application.Operations.OperationFilter([], [], null, null, [], false, "counted", null, null, null, null, VisibilityScope.Household), 1)),
        // 5C, D19: every readable account's lines; the joint line's link to A's private subscription never reaches B.
        new(typeof(ListBankLinesQuery), false, (_, _) => new ListBankLinesQuery("all", null, null, 1)),
        new(typeof(ListBankLinesQuery), false, (_, _) => new ListBankLinesQuery("all", null, null, 1, Uncategorised: true)),
        // #85: spending by category, figures only; A's private account never counts for B, in either scope.
        new(typeof(Nid.Banking.Application.Spending.GetSpendingQuery), false, (_, _) => new Nid.Banking.Application.Spending.GetSpendingQuery(VisibilityScope.Household, new YearMonth(2025, 1), null, null)),
        new(typeof(Nid.Banking.Application.Spending.GetSpendingQuery), false, (_, _) => new Nid.Banking.Application.Spending.GetSpendingQuery(VisibilityScope.Mine, new YearMonth(2025, 1), null, null)),
        new(typeof(Nid.Banking.Application.Spending.ListSpendingLinesQuery), false, (_, _) => new Nid.Banking.Application.Spending.ListSpendingLinesQuery(VisibilityScope.Household, null, true, new YearMonth(2025, 1), null, null, 1)),
        new(typeof(Nid.Banking.Application.Spending.ListSpendingLinesQuery), false, (_, _) => new Nid.Banking.Application.Spending.ListSpendingLinesQuery(VisibilityScope.Mine, null, true, new YearMonth(2025, 1), null, null, 1)),
        new(typeof(Nid.Banking.Application.Spending.ListSpendingLinesQuery), false, (_, _) => new Nid.Banking.Application.Spending.ListSpendingLinesQuery(VisibilityScope.Household, Nid.Banking.Domain.CategorySeed.Find("food.groceries")!.Id, false, new YearMonth(2025, 1), null, null, 1)),
        new(typeof(Nid.Banking.Application.Spending.ListSpendingLinesQuery), false, (_, _) => new Nid.Banking.Application.Spending.ListSpendingLinesQuery(VisibilityScope.Mine, Nid.Banking.Domain.CategorySeed.Find("food.groceries")!.Id, false, new YearMonth(2025, 1), null, null, 1)),
        new(typeof(LinkCandidatesQuery), false, (d, _) => new LinkCandidatesQuery(d.JointLine)) { BuildOn = (_, id) => new LinkCandidatesQuery(id) },
        new(typeof(SameLabelLinesQuery), false, (d, _) => new SameLabelLinesQuery(d.JointLine)) { BuildOn = (_, id) => new SameLabelLinesQuery(id) },
        new(typeof(ListExpectedChargesQuery), false, (_, _) => new ListExpectedChargesQuery(new LocalDate(2025, 1, 1), new LocalDate(2025, 3, 31))),
        new(typeof(LinkTransactionCommand), false, (d, item) => new LinkTransactionCommand(d.JointLine, "subscriptions", item.Value, null)) { BuildOn = (_, id) => new LinkTransactionCommand(id, "subscriptions", Guid.NewGuid(), null) },
        new(typeof(UnlinkTransactionCommand), false, (d, _) => new UnlinkTransactionCommand(d.JointLine)) { BuildOn = (_, id) => new UnlinkTransactionCommand(id) },
        new(typeof(IgnoreTransactionCommand), false, (d, _) => new IgnoreTransactionCommand(d.JointLine)) { BuildOn = (_, id) => new IgnoreTransactionCommand(id) },
        new(typeof(SetTransactionCategoryCommand), false, (d, _) => new SetTransactionCategoryCommand(d.JointLine, null)) { BuildOn = (_, id) => new SetTransactionCategoryCommand(id, null) },
        new(typeof(ResetTransactionCategoryCommand), false, (d, _) => new ResetTransactionCategoryCommand(d.JointLine)) { BuildOn = (_, id) => new ResetTransactionCategoryCommand(id) },
        new(typeof(SetTransactionsCategoryCommand), false, (d, _) => new SetTransactionsCategoryCommand([d.JointLine], null)),
        new(typeof(SetTransactionNoteCommand), false, (d, _) => new SetTransactionNoteCommand(d.JointLine, null)) { BuildOn = (_, id) => new SetTransactionNoteCommand(id, null) },
        new(typeof(SplitTransactionCommand), false, (d, _) => new SplitTransactionCommand(d.JointLine, [])) { BuildOn = (_, id) => new SplitTransactionCommand(id, []) },
        new(typeof(UnsplitTransactionCommand), false, (d, _) => new UnsplitTransactionCommand(d.JointLine)) { BuildOn = (_, id) => new UnsplitTransactionCommand(id) },
        // The household's categories: no item, no person's data.
        new(typeof(ListBankCategoriesQuery), false, (_, _) => new ListBankCategoriesQuery()),
        new(typeof(CreateBankCategoryCommand), false, (_, _) => new CreateBankCategoryCommand(null, $"bench-{Guid.NewGuid():N}", "expense")),
        new(typeof(UpdateBankCategoryCommand), false, (_, _) => new UpdateBankCategoryCommand(Guid.NewGuid(), "bench", null, false, null, false)),
        new(typeof(MergeBankCategoryCommand), false, (_, _) => new MergeBankCategoryCommand(Guid.NewGuid(), Guid.NewGuid())),
        // The household's category rules (decision 7): a rule restricted to an account the actor cannot read never reaches them.
        new(typeof(ListCategoryRulesQuery), false, (_, _) => new ListCategoryRulesQuery()),
        new(typeof(CreateCategoryRuleCommand), false, (_, _) => new CreateCategoryRuleCommand("BENCH", null, null, null, null, Guid.NewGuid())),
        new(typeof(UpdateCategoryRuleCommand), false, (d, _) => new UpdateCategoryRuleCommand(d.PrivateRule.Rule, MixedDataset.PrivateLabelA, d.PrivateRule.Account, null, null, null, Nid.Banking.Domain.CategorySeed.Find("food.groceries")!.Id)),
        new(typeof(DeleteCategoryRuleCommand), false, (_, _) => new DeleteCategoryRuleCommand(Guid.NewGuid())),
        new(typeof(PreviewCategoryRuleQuery), false, (d, _) => new PreviewCategoryRuleQuery(d.PrivateRule.Rule, 1)),
        new(typeof(ApplyCategoryRuleCommand), false, (_, _) => new ApplyCategoryRuleCommand(Guid.NewGuid())),
        // #418: a draft on the private label previews only lines the actor writes, and names only rules they see.
        new(typeof(PreviewCategoryRuleDraftQuery), false, (_, _) => new PreviewCategoryRuleDraftQuery(MixedDataset.PrivateLabelA, null, null, null, null, Nid.Banking.Domain.CategorySeed.Find("food.groceries")!.Id)),
        // #85: the household's budgets, on its categories: no item, no person's data.
        new(typeof(Nid.Banking.Application.Spending.ListBudgetsQuery), false, (_, _) => new Nid.Banking.Application.Spending.ListBudgetsQuery()),
        new(typeof(Nid.Banking.Application.Spending.SetBudgetCommand), false, (_, _) => new Nid.Banking.Application.Spending.SetBudgetCommand(Guid.NewGuid(), "100", "month")),
        new(typeof(Nid.Banking.Application.Spending.DeleteBudgetCommand), false, (_, _) => new Nid.Banking.Application.Spending.DeleteBudgetCommand(Guid.NewGuid())),
        // #427: budgets at once, and those proposed from the « Foyer » figures (the household's accounts, as Foyer shows them).
        new(typeof(Nid.Banking.Application.Spending.CreateBudgetsCommand), false, (_, _) => new Nid.Banking.Application.Spending.CreateBudgetsCommand(
            [new Nid.Banking.Application.Spending.NewBudget(Guid.NewGuid(), "100", "typed", "month")])),
        new(typeof(Nid.Banking.Application.Spending.SuggestBudgetsQuery), false, (_, _) => new Nid.Banking.Application.Spending.SuggestBudgetsQuery()),
        // #449: suggestions count only accounts the actor reads; a dismissal names a pattern, listed only to who reads a line of it.
        new(typeof(ListCategorySuggestionsQuery), false, (_, _) => new ListCategorySuggestionsQuery(1)),
        // « À classer »: lines of the accounts the actor writes only, suggestions from those they read.
        new(typeof(ListLinesToClassifyQuery), false, (_, _) => new ListLinesToClassifyQuery(null, 1)),
        new(typeof(ListSuggestionDismissalsQuery), false, (_, _) => new ListSuggestionDismissalsQuery()),
        new(typeof(DismissCategorySuggestionCommand), false, (_, _) => new DismissCategorySuggestionCommand("BENCH", "debit", Nid.Banking.Domain.CategorySeed.Find("food.groceries")!.Id)),
        new(typeof(WithdrawSuggestionDismissalCommand), false, (_, _) => new WithdrawSuggestionDismissalCommand(Guid.NewGuid())),
        // #450: a model's calibration on invented labels: no household data in it; queued by an admin.
        new(typeof(GetCategorySuggestionCalibrationQuery), false, (_, _) => new GetCategorySuggestionCalibrationQuery()),
        new(typeof(CalibrateCategorySuggestionsCommand), false, (_, _) => new CalibrateCategorySuggestionsCommand()),
        // #450: the masked sample reads the actor's own accounts only; « Suggérer à nouveau » forgets the model's guesses, no item's.
        new(typeof(GetCategoryGuessSampleQuery), false, (_, _) => new GetCategoryGuessSampleQuery()),
        new(typeof(RefreshCategoryGuessesCommand), false, (_, _) => new RefreshCategoryGuessesCommand()),
        new(typeof(ListBankRulesQuery), false, (_, _) => new ListBankRulesQuery()),
        new(typeof(DeleteBankRuleCommand), false, (_, _) => new DeleteBankRuleCommand(Guid.NewGuid())),
        // A preview: the actor's own new account from a file, rolled back; dropped on the row's item, refused unless they write an envelope.
        new(typeof(Nid.Banking.Application.Files.ImportStatementCommand), false, (_, item) => new Nid.Banking.Application.Files.ImportStatementCommand(
            System.Text.Encoding.UTF8.GetBytes("<OFX><BANKMSGSRSV1><STMTTRNRS><STMTRS><CURDEF>EUR</CURDEF><BANKACCTFROM><ACCTID>FR7630006000019999999999999</ACCTID></BANKACCTFROM>"
                + "<BANKTRANLIST><STMTTRN><DTPOSTED>20250102</DTPOSTED><TRNAMT>-1.00</TRNAMT><FITID>bench</FITID><NAME>bench</NAME></STMTTRN></BANKTRANLIST>"
                + "</STMTRS></STMTTRNRS></BANKMSGSRSV1></OFX>"), item, false, false)),

        // A document id is not an item: get, content, edit and archive take the row's seeded document, on every row, and are checked
        // against the document's own rules (LeakBenchTests). A core.item target makes upload, link, role and unlink item-scoped.
        new(typeof(ListDocumentsQuery), false, (_, _) => new ListDocumentsQuery(VisibilityScope.Me, true, false, new DocumentTarget(TargetKinds.CoreHousehold, TargetKinds.Household))),
        // Every item the actor sees in « Moi », by name: the scan checks the other adult's private label never comes out.
        new(typeof(ListDocumentTargetsQuery), false, (_, _) => new ListDocumentTargetsQuery()),
        // As the link below, writing nothing: an allowed writer meets documents.already_linked, never an access refusal.
        new(typeof(PreviewDocumentLinkQuery), true, (d, item) => new PreviewDocumentLinkQuery(d.Documents[item],
            new DocumentTarget(TargetKinds.CoreItem, item.Value))),
        // Every seeded document at once, each adult's private ones too: the read scan checks it answers exactly those the actor reads.
        new(typeof(FilterReadableDocumentsQuery), false, (d, _) => new FilterReadableDocumentsQuery([.. d.Documents.Values, .. d.UnlinkDocuments.Values])),
        new(typeof(GetDocumentQuery), false, (d, item) => new GetDocumentQuery(d.Documents[item])) { OnEveryRow = true },
        new(typeof(GetDocumentContentQuery), false, (d, item) => new GetDocumentContentQuery(d.Documents[item])) { OnEveryRow = true },
        new(typeof(EditDocumentCommand), false, (d, item) => new EditDocumentCommand(d.Documents[item], "bench", null, null, d.DocumentVersion(d.Documents[item]))) { OnEveryRow = true },
        new(typeof(FileDocumentsCommand), false, (d, item) => new FileDocumentsCommand([new DocumentEdit(d.Documents[item], "bench", null, null, d.DocumentVersion(d.Documents[item]))], [])) { OnEveryRow = true },
        // A copy of the row's document each time: an allowed editor deletes it, and the next request still finds the row's own.
        new(typeof(DeleteDocumentCommand), false, (d, item) => { var (copy, version) = d.DocumentCopy(item); return new DeleteDocumentCommand(copy, version); }) { OnEveryRow = true },
        new(typeof(SetDocumentArchivedCommand), false, (d, item) => new SetDocumentArchivedCommand(d.Documents[item], true, d.DocumentVersion(d.Documents[item]))) { OnEveryRow = true },
        new(typeof(UploadDocumentCommand), true, (_, item) => new UploadDocumentCommand(DocumentApi.Pdf, "bench.pdf", "bench", null, null,
            new DocumentTarget(TargetKinds.CoreItem, item.Value), DocumentRoles.Statement)),
        // A browser actor has no token to tie the URL to: an allowed writer meets documents.invalid_field, never an access refusal.
        new(typeof(RequestDocumentUploadCommand), true, (_, item) => new RequestDocumentUploadCommand("bench.pdf", "bench", new NodaTime.LocalDate(2025, 1, 1), null,
            new DocumentTarget(TargetKinds.CoreItem, item.Value), DocumentRoles.Statement, null)),
        // The row's document is already linked to the row: an allowed writer meets documents.already_linked, never an access refusal.
        new(typeof(LinkDocumentCommand), true, (d, item) => new LinkDocumentCommand(d.Documents[item],
            new DocumentTarget(TargetKinds.CoreItem, item.Value), DocumentRoles.Statement)),
        new(typeof(SetLinkRoleCommand), true, (d, item) => new SetLinkRoleCommand(d.Documents[item],
            new DocumentTarget(TargetKinds.CoreItem, item.Value), DocumentRoles.Other)),
        // Tax assessments spec §5: B's notice and its PDF; A, not a declarant, meets « not found ».
        new(typeof(LinkTaxNoticeCommand), false, (d, _) => new LinkTaxNoticeCommand(d.NoticeB.Document, d.NoticeB.Notice)),
        // Names B: A is no declarant of B's notice and meets « not found », B reads its own preview.
        new(typeof(PreviewTaxNoticeLinkQuery), false, (d, _) => new PreviewTaxNoticeLinkQuery(d.NoticeB.Document, [d.App.AdultB.Value])),
        // A document of its own: the first allowed unlink removes the row's only link, and the second allowed actor meets a document it
        // no longer reads (« document » not found, not « item »); no other entry meets an unlinked document.
        new(typeof(UnlinkDocumentCommand), true, (d, item) => new UnlinkDocumentCommand(d.UnlinkDocuments[item],
            new DocumentTarget(TargetKinds.CoreItem, item.Value))),
        // Issue #414: the documents an item the actor writes still lacks; a reader of the item is refused, as for a write.
        new(typeof(ListExpectedDocumentsQuery), true, (_, item) => new ListExpectedDocumentsQuery(item.Value)),
        // A deed on any item: an allowed writer meets « expected document » not found unless the item is a property lacking one.
        new(typeof(DismissExpectedDocumentCommand), true, (_, item) => new DismissExpectedDocumentCommand(
            new DocumentTarget(TargetKinds.CoreItem, item.Value), DocumentRoles.Deed, 0)),

        new(typeof(ListLoansQuery), false, (_, _) => new ListLoansQuery(VisibilityScope.Me, true)),
        new(typeof(GetLoansOverviewQuery), false, (_, _) => new GetLoansOverviewQuery(VisibilityScope.Me)),
        // Names its loan: one the actor cannot read is refused at loanId like an unknown one, never read.
        new(typeof(SimulateLoansQuery), false, (_, item) => new SimulateLoansQuery(VisibilityScope.Me, new LocalDate(2025, 11, 15), 1_000m,
            SplitRule.Chosen, item, RepaymentEffect.ReduceTerm, [])),
        new(typeof(GetLoanQuery), true, (_, item) => new GetLoanQuery(item)),
        new(typeof(GetLoanScheduleQuery), true, (_, item) => new GetLoanScheduleQuery(item)),
        new(typeof(SimulateLoanRepaymentQuery), true, (_, item) => new SimulateLoanRepaymentQuery(item, new LocalDate(2025, 1, 15), 1_000m, null, 0m)),
        new(typeof(SimulateLoanRenegotiationQuery), true, (_, item) => new SimulateLoanRenegotiationQuery(item, new LocalDate(2025, 1, 15), 0.02m, null, 0m, 0m, 0m)),
        new(typeof(CompareLoanInsuranceQuery), true, (_, item) => new CompareLoanInsuranceQuery(item, new LocalDate(2025, 1, 15),
            [new InsuranceQuote(0, Nid.RealEstate.Contracts.InsuranceMode.FixedMonthly, 10m, null)])),
        new(typeof(CreateLoanCommand), false, (d, _) => new CreateLoanCommand("bench", Currency.Eur, Visibility.Shared,
            [new OwnerShare(d.App.AdultA, 10_000)], null, null, BenchContract)),
        new(typeof(EditLoanCommand), true, (_, item) => new EditLoanCommand(item, null, new LoanDetailsChange(Note: "bench")))
        {
            // Spec 3C1 §3: a loan links to a property its actor reads; the bench names the property twin of the other row.
            BuildNamingAnother = (d, target, other) => Task.FromResult<object>(
                new EditLoanCommand(target, null, new LoanDetailsChange(PropertyId: d.PropertyTwinOf(other)))),
            SecondItemAccess = AccessKind.Read,
        },
        // Version 1 is never a row's xmin: an allowed writer meets realestate.loan_conflict, never an access refusal.
        new(typeof(ReplaceLoanContractCommand), true, (_, item) => new ReplaceLoanContractCommand(item, BenchContract, 1)),
        new(typeof(LoanDeletionQuery), true, (_, item) => new LoanDeletionQuery(item)),
        new(typeof(DeleteLoanCommand), true, (_, item) => new DeleteLoanCommand(item, 1)),
        new(typeof(ArchiveLoanCommand), true, (_, item) => new ArchiveLoanCommand(item, new LocalDate(2025, 9, 1))),
        new(typeof(UnarchiveLoanCommand), true, (_, item) => new UnarchiveLoanCommand(item)),

        // A fee or repayment id is looked up in the route's loan only (StoredLoan's own lists), so an id alone can never
        // reach another item: no BuildNamingAnother, as the income phases.
        new(typeof(AddLoanFeeCommand), true, (_, item) => new AddLoanFeeCommand(item, new FeeDraft(FeeKind.File, 100m, new LocalDate(2025, 1, 15), null))),
        new(typeof(EditLoanFeeCommand), true, (_, item) => new EditLoanFeeCommand(item, Guid.NewGuid(),
            new FeeDraft(FeeKind.File, 100m, new LocalDate(2025, 1, 15), null), 1)),
        new(typeof(DeleteLoanFeeCommand), true, (_, item) => new DeleteLoanFeeCommand(item, Guid.NewGuid(), 1)),
        new(typeof(AddLoanRepaymentCommand), true, (_, item) => new AddLoanRepaymentCommand(item,
            new RepaymentDraft(new LocalDate(2025, 3, 15), 100m, RepaymentEffect.ReduceTerm, null, null))),
        new(typeof(EditLoanRepaymentCommand), true, (_, item) => new EditLoanRepaymentCommand(item, Guid.NewGuid(),
            new RepaymentDraft(new LocalDate(2025, 3, 15), 100m, RepaymentEffect.ReduceTerm, null, null), 1)),
        new(typeof(DeleteLoanRepaymentCommand), true, (_, item) => new DeleteLoanRepaymentCommand(item, Guid.NewGuid(), 1)),
        // 3F2: the bank's table is the route's loan's own and its text names no item: no BuildNamingAnother.
        new(typeof(PreviewBankScheduleQuery), true, (_, item) => new PreviewBankScheduleQuery(item, BenchTable)),
        // Version 1 is never a row's xmin: an allowed writer meets realestate.loan_conflict, never an access refusal.
        new(typeof(ReplaceBankScheduleCommand), true, (_, item) => new ReplaceBankScheduleCommand(item, BenchTable, 1)),
        // 4D2: a proposal's rows; dated on no bench loan's due date, so an allowed writer meets realestate.bank_schedule_invalid, never a write.
        new(typeof(ReplaceBankRowsCommand), true, (_, item) => new ReplaceBankRowsCommand(item, [BenchRow], false)),
        new(typeof(DeleteBankScheduleCommand), true, (_, item) => new DeleteBankScheduleCommand(item, 1)),

        new(typeof(ListPropertiesQuery), false, (_, _) => new ListPropertiesQuery(VisibilityScope.Me, IncludeArchived: true)),
        new(typeof(GetPropertiesOverviewQuery), false, (_, _) => new GetPropertiesOverviewQuery(VisibilityScope.Me, PropertiesSpan.All)),
        new(typeof(GetPropertiesRentalQuery), false, (_, _) => new GetPropertiesRentalQuery(VisibilityScope.Me, null)),
        new(typeof(GetPropertiesCostsQuery), false, (_, _) => new GetPropertiesCostsQuery(VisibilityScope.Me)),
        new(typeof(GetPropertiesValuationQuery), false, (_, _) => new GetPropertiesValuationQuery(VisibilityScope.Me)),
        new(typeof(GetPropertyRoutineQuery), false, (_, _) => new GetPropertyRoutineQuery(null)),
        // 3E2: the routine names its properties in its lines; each one's write check is the bench fact below.
        new(typeof(RecordPropertyRoutineCommand), false, (_, _) => new RecordPropertyRoutineCommand(new LocalDate(2025, 1, 31), [], [])),
        new(typeof(UndoPropertyRoutineCommand), false, (_, _) => new UndoPropertyRoutineCommand([])),
        new(typeof(GetPropertyQuery), true, (_, item) => new GetPropertyQuery(item)),
        new(typeof(CreatePropertyCommand), false, (d, _) => new CreatePropertyCommand("bench", Currency.Eur, Visibility.Shared,
            [new OwnerShare(d.App.AdultA, 10_000)], BenchProperty)),
        // Version 1 is never a row's xmin: an allowed writer meets realestate.property_conflict, never an access refusal.
        new(typeof(EditPropertyCommand), true, (_, item) => new EditPropertyCommand(item, null, new PropertyChange(Note: "bench"), 1)),
        new(typeof(PropertyDeletionQuery), true, (_, item) => new PropertyDeletionQuery(item)),
        new(typeof(DeletePropertyCommand), true, (_, item) => new DeletePropertyCommand(item, 1)),
        new(typeof(ArchivePropertyCommand), true, (_, item) => new ArchivePropertyCommand(item, new LocalDate(2025, 9, 1), []))
        {
            // The bench names the loan twin of the other row. Only a running loan of a running property can go with it, so each request
            // starts from both unarchived and linked, whatever the one before left.
            BuildNamingAnother = async (d, target, other) =>
            {
                var loan = d.LoanTwinOfProperty(other);
                await using var scope = d.App.Services.CreateAsyncScope();
                scope.ServiceProvider.GetRequiredService<IActorAccessor>().Current = Actor.System;
                var items = scope.ServiceProvider.GetRequiredService<IItemRegistry>();
                await items.UnarchiveAsync(target, default);
                if (d.Loans.Values.Contains(loan))
                {
                    await items.UnarchiveAsync(loan, default);
                    await scope.ServiceProvider.GetRequiredService<ILoanStore>().UpdateDetailsAsync(loan, new LoanDetailsChange(PropertyId: target), default);
                }
                return new ArchivePropertyCommand(target, new LocalDate(2025, 9, 1), [loan]);
            },
        },
        new(typeof(UnarchivePropertyCommand), true, (_, item) => new UnarchivePropertyCommand(item)),

        // An SCI's partners are persons or names, never items: no BuildNamingAnother. Version 1 is never a row's xmin.
        new(typeof(ListCompaniesQuery), false, (_, _) => new ListCompaniesQuery(VisibilityScope.Me)),
        new(typeof(GetCompanyQuery), true, (_, item) => new GetCompanyQuery(item)),
        new(typeof(CreateCompanyCommand), false, (d, _) => new CreateCompanyCommand("bench", "bench", null, Visibility.Shared, ShareLevel.View,
            [new CompanyPartner(Guid.NewGuid(), d.App.AdultA, null, 1)], BenchCompanyStatement)),
        new(typeof(EditCompanyCommand), true, (_, item) => new EditCompanyCommand(item, "bench", "bench", null, null, null, null, 1)),
        new(typeof(SaveCompanyStatementCommand), true, (_, item) => new SaveCompanyStatementCommand(item, BenchCompanyStatement, true, 1)),
        new(typeof(DeleteCompanyStatementCommand), true, (_, item) => new DeleteCompanyStatementCommand(item, Guid.NewGuid(), 1)),
        new(typeof(ArchiveCompanyCommand), true, (_, item) => new ArchiveCompanyCommand(item)),
        new(typeof(UnarchiveCompanyCommand), true, (_, item) => new UnarchiveCompanyCommand(item)),
        new(typeof(CompanyDeletionQuery), true, (_, item) => new CompanyDeletionQuery(item)),
        new(typeof(DeleteCompanyCommand), true, (_, item) => new DeleteCompanyCommand(item, 1)),
        new(typeof(GetCompanyFamilyQuery), true, (_, item) => new GetCompanyFamilyQuery(item, Guid.NewGuid())),
        new(typeof(SaveCompanyFamilyCommand), true, (_, item) => new SaveCompanyFamilyCommand(item, Guid.NewGuid(),
            new FamilySituation(FamilyUnion.None, null, false, false, false, [], 0m), 1)),
        new(typeof(DeleteCompanyFamilyCommand), true, (_, item) => new DeleteCompanyFamilyCommand(item, Guid.NewGuid(), 1)),
        new(typeof(GetCompanySuccessionQuery), true, (_, item) => new GetCompanySuccessionQuery(item, Guid.NewGuid())),

        // A fact id is looked up by (id, item_id) in the Core (2A), as the envelopes': no BuildNamingAnother.
        new(typeof(RecordPropertyValuationCommand), true, (_, item) => new RecordPropertyValuationCommand(item, new LocalDate(2025, 1, 1), 1m, null)),
        new(typeof(VoidPropertyValuationCommand), true, (_, item) => new VoidPropertyValuationCommand(item, Guid.NewGuid())),
        new(typeof(RecordPropertyFlowCommand), true, (_, item) => new RecordPropertyFlowCommand(item, BenchFlow)),
        new(typeof(CorrectPropertyFlowCommand), true, (_, item) => new CorrectPropertyFlowCommand(item, Guid.NewGuid(), BenchFlow)),
        new(typeof(VoidPropertyFlowCommand), true, (_, item) => new VoidPropertyFlowCommand(item, Guid.NewGuid())),

        // A cost or tenancy id is looked up in the route's property only (StoredProperty's own lists), so an id alone can never
        // reach another item: no BuildNamingAnother, as the loan's fees.
        new(typeof(AddPropertyRecurringCostCommand), true, (_, item) => new AddPropertyRecurringCostCommand(item, BenchCost)),
        new(typeof(EditPropertyRecurringCostCommand), true, (_, item) => new EditPropertyRecurringCostCommand(item, Guid.NewGuid(), BenchCost, 1)),
        new(typeof(DeletePropertyRecurringCostCommand), true, (_, item) => new DeletePropertyRecurringCostCommand(item, Guid.NewGuid(), 1)),
        new(typeof(AddPropertyTenancyCommand), true, (_, item) => new AddPropertyTenancyCommand(item, BenchTenancy)),
        new(typeof(EditPropertyTenancyCommand), true, (_, item) => new EditPropertyTenancyCommand(item, Guid.NewGuid(), BenchTenancy, 1)),
        new(typeof(DeletePropertyTenancyCommand), true, (_, item) => new DeletePropertyTenancyCommand(item, Guid.NewGuid(), 1)),
        // Rental spec §3.3: a revision is looked up in the route's property only, as its tenancy.
        new(typeof(GetTenancyRevisionQuery), true, (_, item) => new GetTenancyRevisionQuery(item, Guid.NewGuid())),
        new(typeof(GetRentReceiptQuery), true, (_, item) => new GetRentReceiptQuery(item, null)),
        new(typeof(AcceptRentRevisionCommand), true, (_, item) => new AcceptRentRevisionCommand(item, Guid.NewGuid(), new LocalDate(2025, 9, 1))),
        new(typeof(UndoRentRevisionCommand), true, (_, item) => new UndoRentRevisionCommand(item, Guid.NewGuid())),
        new(typeof(GetPropertyArrearsQuery), true, (_, item) => new GetPropertyArrearsQuery(item)),
        // Property return (#313): the assumptions are stored per property, read and written through its route only.
        new(typeof(GetPropertyReturnQuery), true, (_, item) => new GetPropertyReturnQuery(item)),
        new(typeof(SavePropertyReturnAssumptionsCommand), true, (_, item) => new SavePropertyReturnAssumptionsCommand(item, new ReturnAssumptions(VacancyMonths: 1))),
        new(typeof(ClearPropertyReturnAssumptionsCommand), true, (_, item) => new ClearPropertyReturnAssumptionsCommand(item)),
        new(typeof(GetPropertyDvfQuery), true, (_, item) => new GetPropertyDvfQuery(item)),
        new(typeof(OptInPropertyDvfCommand), true, (_, item) => new OptInPropertyDvfCommand(item, Dwelling.Flat)),
        new(typeof(OptOutPropertyDvfCommand), true, (_, item) => new OptOutPropertyDvfCommand(item)),
        new(typeof(SuggestPropertyValuationCommand), true, (_, item) => new SuggestPropertyValuationCommand(item)),
        new(typeof(GetRentArrearsQuery), false, (_, _) => new GetRentArrearsQuery(VisibilityScope.Me)),
        new(typeof(GetRentRevisionsQuery), false, (_, _) => new GetRentRevisionsQuery(VisibilityScope.Me)),
    ];

    private static CompanyStatement BenchCompanyStatement =>
        new(Guid.NewGuid(), new LocalDate(2025, 1, 2), 1_000m, 0m, new Dictionary<Guid, decimal>(), null);

    /// <summary>The sale of <paramref name="property"/> in eight months, its net worth over 10 years.</summary>
    internal static SaleScenario BenchSale(ItemId property) => new(1, property, new LocalDate(2026, 6, 1), 300_000m, 10_000m, 0m, 10);

    /// <summary>A projection scenario over 10 years on the household's assumptions.</summary>
    internal static ProjectionScenario BenchProjection(params ProjectionEvent[] events)
        => new(1, new ScenarioHorizon(10, null), new ProjectionOverrides(null, null, null, null, null), events);

    /// <summary>An early repayment of 100 on <paramref name="loan"/> alone, on 2025-11-20.</summary>
    internal static ProjectionEvent RepaymentEvent(ItemId loan)
        => new(Guid.NewGuid(), ProjectionEventKinds.EarlyRepayment, new EventDate(new LocalDate(2025, 11, 20), null, null), null, null, null,
            100m, ProjectionSplits.Chosen, loan, ProjectionEffects.ReduceTerm, 0m, null, null, null, null);

    /// <summary>An event bringing in a saved purchase scenario.</summary>
    private static ProjectionEvent PurchaseEvent(ItemId scenario)
        => new(Guid.NewGuid(), ProjectionEventKinds.PropertyPurchase, new EventDate(new LocalDate(2026, 1, 1), null, null), null, null, null,
            null, null, null, null, null, null, null, null, scenario);

    /// <summary>A scenario that computes: 100 000 borrowed at 3 % over 20 years, from 2025-12-01.</summary>
    private static TaxAssessment BenchAssessment(PersonId declarant) => new(
        2020, 2021, [new TaxAssessmentDeclarant(declarant, 1, null, null, null, null, null, null, null, null, null, null)],
        null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null);

    internal static PropertyPurchase BenchScenario(IReadOnlyList<FundingLine> funding) => new(
        1, PurchaseUse.Primary, new LocalDate(2025, 12, 1), 100_000m, 0m, 0m, 0m, 0m, 0m, 0m, 0, null, funding,
        [new ScenarioLoan("bench", 100_000m, 0.03m, 240, null, new ScenarioInsurance(ScenarioInsuranceKind.FixedMonthly, 0m), 0m, 0m)],
        new ScenarioAssumptions(10, ScenarioRules.Defaults, null, 0m, AllocationClasses.Cash));

    /// <summary>A small loan that computes: 1 000 at 1 % over 12 payments from 2025-02-15.</summary>
    private static LoanContract BenchContract => new(1_000m, new LocalDate(2025, 1, 15), new LocalDate(2025, 2, 15), 12,
        InterestRounding.HalfUp, FirstPeriod.Full, [new LoanPhaseEntry(new LoanPhase(1, PhaseMode.Annuity, 0.01m, RateType.Fixed), null)], []);

    /// <summary>One row of a bank's table, as pasted: it may not fit a bench loan — the bench checks access, not merits.</summary>
    private const string BenchTable = "15/02/2025;84,25;0,83;83,42;916,58";

    /// <summary>A bank row on 2025-02-16: the bench loans fall due on the 15th, so it never fits one.</summary>
    private static BankRow BenchRow => new(new LocalDate(2025, 2, 16), 84.25m, 0.83m, 83.42m, null, 916.58m);

    private static Nid.Assets.Domain.AssetDetails BenchAsset => new("art", 100m, new LocalDate(2025, 1, 1), null, null, null);

    /// <summary>A rental bought 100 000 on 2020-01-15, nothing else.</summary>
    private static PropertyDetails BenchProperty => new(PropertyType.Rental, new LocalDate(2020, 1, 15), 100_000m, 0m, 0m, 0m,
        null, null, PropertyCadence.Yearly, null, null, null);

    private static PropertyFlowDraft BenchFlow => new(new LocalDate(2025, 1, 1), "expense", 1m, PropertyCategories.Works, null);

    private static RecurringCostDraft BenchCost => new("property_tax", 1m, 1, DurationUnit.Year, new LocalDate(2025, 1, 1), null, null);
    /// <summary>After the twins' purchase (2020-01-15); a writer's second run meets realestate.tenancy_overlap, never an access refusal.</summary>
    private static Tenancy BenchTenancy => new("bench", new LocalDate(2025, 1, 1), null, 1m, 0m, null, null);

    public static IReadOnlySet<Type> Covered => Entries.Select(e => e.RequestType).ToHashSet();

    /// <summary>The response type of a request, i.e. the <c>T</c> of its <c>IRequest&lt;T&gt;</c>.</summary>
    public static Type? ResponseTypeOf(Type request)
        => request.GetInterfaces()
            .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IRequest<>))
            ?.GetGenericArguments()[0];

    /// <summary>A request that changes state, i.e. an <c>ICommand&lt;T&gt;</c>.</summary>
    public static bool IsCommand(Type request)
        => request.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(ICommand<>));

    /// <summary>
    /// <c>Nid.Host</c> — where <c>AddNid</c> lives — and every <c>Nid.*</c> assembly it references, directly
    /// or not. Anything <c>AddNid</c> can wire up is in here by construction.
    /// </summary>
    private static IReadOnlyList<Assembly> CompositionRootClosure()
    {
        var found = new Dictionary<string, Assembly>(StringComparer.Ordinal);
        var pending = new Queue<Assembly>([typeof(Nid.Host.NidServiceCollectionExtensions).Assembly]);

        while (pending.Count > 0)
        {
            var assembly = pending.Dequeue();
            if (!found.TryAdd(assembly.GetName().Name!, assembly))
                continue;

            foreach (var reference in assembly.GetReferencedAssemblies())
                if (reference.Name?.StartsWith("Nid.", StringComparison.Ordinal) == true)
                    pending.Enqueue(Assembly.Load(reference));
        }

        return found.Values.OrderBy(a => a.GetName().Name, StringComparer.Ordinal).ToList();
    }

    private static bool IsRequest(Type type)
        => typeof(IRequest).IsAssignableFrom(type)
           || type.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IRequest<>));

    /// <summary>
    /// A no-op <see cref="IDependencyInjectionBuilder"/> that only remembers which request types were
    /// registered. Synapse's own registry (<c>InvokerOptions.RequestDispatchers</c>) is internal, but the
    /// register groups that fill it are public and replaying one here costs nothing.
    /// </summary>
    private sealed class RecordingBuilder : IDependencyInjectionBuilder
    {
        public HashSet<Type> Requests { get; } = [];

        public IDependencyInjectionBuilder RegisterRequestHandler<TRequestHandler, TRequest, TResponse>()
            where TRequestHandler : class, IRequestHandler<TRequest, TResponse>
            where TRequest : IRequest<TResponse>
            where TResponse : notnull
            => Record(typeof(TRequest));

        public IDependencyInjectionBuilder RegisterRequestHandler<TRequestHandler, TRequest>()
            where TRequestHandler : class, IRequestHandler<TRequest>
            where TRequest : IRequest
            => Record(typeof(TRequest));

        public IDependencyInjectionBuilder RegisterRequestHandlerWhen<TRequestHandler, TRequest, TResponse>(Func<bool> condition)
            where TRequestHandler : class, IRequestHandler<TRequest, TResponse>
            where TRequest : IRequest<TResponse>
            where TResponse : notnull
            => Record(typeof(TRequest));

        public IDependencyInjectionBuilder RegisterRequestHandlerWhen<TRequestHandler, TRequest>(Func<bool> condition)
            where TRequestHandler : class, IRequestHandler<TRequest>
            where TRequest : IRequest
            => Record(typeof(TRequest));

        public IDependencyInjectionBuilder RegisterStreamRequestHandler<TStreamRequestHandler, TRequest, TItem>()
            where TStreamRequestHandler : class, IStreamRequestHandler<TRequest, TItem>
            where TRequest : IStreamRequest<TItem>
            where TItem : notnull
            => Record(typeof(TRequest));

        public IDependencyInjectionBuilder RegisterStreamRequestHandlerWhen<TStreamRequestHandler, TRequest, TItem>(Func<bool> condition)
            where TStreamRequestHandler : class, IStreamRequestHandler<TRequest, TItem>
            where TRequest : IStreamRequest<TItem>
            where TItem : notnull
            => Record(typeof(TRequest));

        public IDependencyInjectionBuilder RegisterEventHandler<TEventHandler, TEvent>()
            where TEventHandler : class, IEventHandler<TEvent>
            where TEvent : class, IEvent
            => this;

        public IDependencyInjectionBuilder RegisterEventHandlerWhen<TEventHandler, TEvent>(Func<bool> condition)
            where TEventHandler : class, IEventHandler<TEvent>
            where TEvent : class, IEvent
            => this;

        public IDependencyInjectionBuilder RegisterRequestPipelineBehavior<TBehavior, TRequest>()
            where TBehavior : class, IRequestPipelineBehavior<TRequest>
            where TRequest : IRequest
            => this;

        public IDependencyInjectionBuilder RegisterRequestPipelineBehavior<TBehavior, TRequest, TResponse>()
            where TBehavior : class, IRequestPipelineBehavior<TRequest, TResponse>
            where TRequest : IRequest<TResponse>
            where TResponse : notnull
            => this;

        public IDependencyInjectionBuilder RegisterResultPipelineBehavior<TBehavior, TRequest>()
            where TBehavior : class, IResultPipelineBehavior<TRequest, UnambitiousFx.Functional.Result>
            where TRequest : IRequest
            => this;

        public IDependencyInjectionBuilder RegisterResultPipelineBehavior<TBehavior, TRequest, TResponse>()
            where TBehavior : class, IResultPipelineBehavior<TRequest, UnambitiousFx.Functional.Result<TResponse>>
            where TRequest : IRequest<TResponse>
            where TResponse : notnull
            => this;

        public IDependencyInjectionBuilder RegisterStreamRequestPipelineBehavior<TBehavior, TRequest, TItem>()
            where TBehavior : class, IStreamRequestPipelineBehavior<TRequest, TItem>
            where TRequest : IStreamRequest<TItem>
            where TItem : notnull
            => this;

        public IDependencyInjectionBuilder RegisterEventPipelineBehavior<TBehavior, TEvent>()
            where TBehavior : class, IEventPipelineBehavior<TEvent>
            where TEvent : class, IEvent
            => this;

        public IDependencyInjectionBuilder RegisterCqrsBoundaryEnforcement<TRequest>()
            where TRequest : IRequest
            => this;

        public IDependencyInjectionBuilder RegisterCqrsBoundaryEnforcement<TRequest, TResponse>()
            where TRequest : IRequest<TResponse>
            where TResponse : notnull
            => this;

        public IDependencyInjectionBuilder RegisterValidator<TValidator, TRequest>()
            where TValidator : class, IRequestValidator<TRequest>
            where TRequest : IRequest
            => this;

        public IDependencyInjectionBuilder RegisterValidator<TValidator, TRequest, TResponse>()
            where TValidator : class, IRequestValidator<TRequest>
            where TRequest : IRequest<TResponse>
            where TResponse : notnull
            => this;

        private IDependencyInjectionBuilder Record(Type request)
        {
            Requests.Add(request);
            return this;
        }
    }
}
