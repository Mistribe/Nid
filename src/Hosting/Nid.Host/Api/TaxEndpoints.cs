using Nid.Tax.Application;
using Nid.Tax.Contracts;
using Nid.Core.Contracts;
using Nid.Tax.Domain;
using Nid.Documents.Application;
using UnambitiousFx.Functional;
using UnambitiousFx.Functional.Failures;
using UnambitiousFx.Synapse.Abstractions;
using static Nid.Host.Api.SubscriptionEndpoints;

namespace Nid.Host.Api;

public static partial class TaxEndpoints
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Linking the source of tax assessment {Assessment} failed")]
    private static partial void LogLinkFailed(ILogger logger, Guid assessment, Exception exception);

    /// <summary>Tax estimate spec §8.</summary>
    public static IEndpointRouteBuilder MapTaxEndpoints(this IEndpointRouteBuilder routes)
    {
        var api = routes.MapGroup("/api/v1/tax").RequireAuthorization()
            .AddEndpointFilter<MalformedInputFilter>().AddEndpointFilter<ActorFilter>();

        api.MapGet("", async (int? year, string? scope, IInvoker invoker, CancellationToken ct)
            => await FieldReader.Run(invoker, r => new GetTaxEstimateQuery(year, r.Scope(scope)), view => view, ct))
            .Returns<TaxEstimateView>();

        // Issue #410.
        api.MapGet("/changes", async (int? year, string? scope, IInvoker invoker, CancellationToken ct)
            => await FieldReader.Run(invoker, r => new GetTaxChangesQuery(year, r.Scope(scope)), view => view, ct))
            .Returns<TaxChangesView>();

        // Issue #307.
        api.MapGet("/history", async (string? scope, IInvoker invoker, CancellationToken ct)
            => await FieldReader.Run(invoker, r => new GetTaxHistoryQuery(r.Scope(scope)), view => view, ct))
            .Returns<TaxHistoryView>();

        // Rental 2044 spec §5.
        api.MapGet("/2044", async (int? year, string? scope, IInvoker invoker, CancellationToken ct)
            => await FieldReader.Run(invoker, r => new GetRental2044Query(year, r.Scope(scope)), view => view, ct))
            .Returns<Rental2044View>();

        // Sale tax spec §6.
        api.MapGet("/sale", async (string? scope, Guid? item, IInvoker invoker, CancellationToken ct)
            => await FieldReader.Run(invoker, r => new GetSaleTaxQuery(r.Scope(scope), item is { } g ? new ItemId(g) : null), view => view, ct))
            .Returns<SaleTaxView>();

        api.MapPut("/profile/{year:int}", async (int year, string? scope, TaxProfileBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var profile = body.Read(reader);
                return profile is null
                    ? reader.Problem()
                    : await FieldReader.Run(invoker, r => new SaveTaxProfileCommand(year, profile, r.Scope(scope), body.Version), view => view, ct);
            })
            .Returns<TaxEstimateView>();

        api.MapPut("/withholding/{year:int}", async (int year, string? scope, WithholdingRatesBody body, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var changes = body.Read(reader);
                return changes is null
                    ? reader.Problem()
                    : await FieldReader.Run(invoker, r => new SaveWithholdingRatesCommand(year, changes, r.Scope(scope), body.Version), view => view, ct);
            })
            .Returns<TaxEstimateView>();

        api.MapPost("/simulate", async (TaxInputsView body, string? scope, IInvoker invoker, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var inputs = Read(body, reader);
                return inputs is null
                    ? reader.Problem()
                    : await FieldReader.Run(invoker, r => new SimulateTaxQuery(inputs, scope is null ? null : r.Scope(scope)), view => view, ct);
            })
            .Returns<TaxResultView>();

        // Tax assessments spec §6.
        api.MapGet("/assessments", async (string? scope, int? year, IInvoker invoker, CancellationToken ct)
            => await FieldReader.Run(invoker, r => new ListTaxAssessmentsQuery(r.Scope(scope), year), list => list, ct))
            .Returns<TaxAssessmentList>();

        // The « 10 % » deduction of a notice's declared salaries, for the form to prefill: no figure is computed in the browser.
        api.MapGet("/assessments/salary-allowance", (int? year, string? grossSalaries) =>
            {
                var reader = new FieldReader();
                if (year is null) reader.Add("year", "request.required", "The revenue year is required.");
                else if (year < TaxRules.FirstYear) reader.Add("year", "request.year", $"The rules start with the revenues of {TaxRules.FirstYear}.");
                var gross = reader.Decimal(grossSalaries, "grossSalaries");
                if (grossSalaries is null) reader.Add("grossSalaries", "request.required", "The declared salaries are required.");
                else if (gross is < 0 or >= 10_000_000m) reader.Add("grossSalaries", "request.amount", "An amount is not negative and below 10 000 000.");
                return reader.Ok ? Results.Ok(SalaryAllowanceView.Of(TaxRules.For(year!.Value), gross!.Value)) : reader.Problem();
            })
            .Returns<SalaryAllowanceView>();

        api.MapGet("/assessments/{id:guid}", async (Guid id, IInvoker invoker, CancellationToken ct)
            => (await invoker.InvokeAsync(new GetTaxAssessmentQuery(id), ct)).ToHttp(view => view))
            .Returns<TaxAssessmentView>();

        api.MapPost("/assessments", async (AddTaxAssessmentBody body, IInvoker invoker, ILoggerFactory logs, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var assessment = body.Read(reader);
                if (assessment is null)
                    return reader.Problem();
                if (await UnreadableSourceAsync(invoker, assessment.DocumentId, ct) is { } refused)
                    return refused;
                var added = await invoker.InvokeAsync(new AddTaxAssessmentCommand(assessment), ct);
                if (added.TryGetValue(out var view))
                    await LinkSourceAsync(invoker, logs, view!.DocumentId, view.Id, ct);
                return added.ToHttp(v => v, StatusCodes.Status201Created);
            })
            .Returns<TaxAssessmentView>(StatusCodes.Status201Created);

        api.MapPut("/assessments/{id:guid}", async (Guid id, CorrectTaxAssessmentBody body, IInvoker invoker, ILoggerFactory logs, CancellationToken ct) =>
            {
                var reader = new FieldReader();
                var assessment = body.Read(reader);
                if (assessment is null)
                    return reader.Problem();
                if (await UnreadableSourceAsync(invoker, assessment.DocumentId, ct) is { } refused)
                    return refused;
                var corrected = await invoker.InvokeAsync(new CorrectTaxAssessmentCommand(id, assessment, body.Version!.Value), ct);
                // The effective source (stored or given) follows the declarants a correction may have added; existing links are skipped.
                if (corrected.TryGetValue(out var view))
                    await LinkSourceAsync(invoker, logs, view!.DocumentId, id, ct);
                return corrected.ToHttp(v => v);
            })
            .Returns<TaxAssessmentView>();

        api.MapDelete("/assessments/{id:guid}", async (Guid id, IInvoker invoker, CancellationToken ct)
            => (await invoker.InvokeAsync(new DeleteTaxAssessmentCommand(id), ct)).ToHttp(x => new IdResponse(x)))
            .Returns<IdResponse>();

        return routes;
    }

    /// <summary>Tax assessments spec §5: a source the author cannot read answers 404 before anything is written.</summary>
    private static async Task<Microsoft.AspNetCore.Http.IResult?> UnreadableSourceAsync(IInvoker invoker, Guid? documentId, CancellationToken ct)
        => documentId is { } d && !(await invoker.InvokeAsync(new GetDocumentQuery(d), ct)).TryGetValue(out _)
            ? Result.Failure<TaxAssessmentView>(new NotFoundFailure("document", d.ToString())).ToHttp(v => v)
            : null;

    /// <summary>Links the source to each declarant after the write; a refusal (read-only document) leaves the notice saved with its source.</summary>
    private static async Task LinkSourceAsync(IInvoker invoker, ILoggerFactory logs, Guid? documentId, Guid assessmentId, CancellationToken ct)
    {
        if (documentId is not { } d)
            return;
        try
        {
            await invoker.InvokeAsync(new LinkTaxNoticeCommand(d, assessmentId), ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // A link failure never fails the write: the notice is saved with its source.
            LogLinkFailed(logs.CreateLogger("Nid.Host.Api.TaxEndpoints"), assessmentId, e);
        }
    }

    /// <summary>A change of withholding rate: <c>Rates</c> in percent by adult, <c>RentalMonthly</c> the instalment's income tax part.</summary>
    public sealed record WithholdingRateChangeBody(int FromMonth, string? Origin, IReadOnlyDictionary<Guid, string>? Rates, string? RentalMonthly = null);

    /// <summary>The year's applied rates, all of them. <c>Version</c>: the estimate's <c>appliedRates.version</c>, null when it had none.</summary>
    public sealed record WithholdingRatesBody(IReadOnlyList<WithholdingRateChangeBody>? Changes, uint? Version = null)
    {
        internal IReadOnlyList<WithholdingRateChange>? Read(FieldReader reader)
        {
            var changes = (Changes ?? []).Select((c, i) => new WithholdingRateChange(
                c.FromMonth, c.Origin ?? "",
                (c.Rates ?? new Dictionary<Guid, string>()).ToDictionary(x => x.Key, x => reader.Decimal(x.Value, $"changes[{i}].rates.{x.Key}") ?? 0m),
                reader.Decimal(c.RentalMonthly, $"changes[{i}].rentalMonthly"))).ToList();
            return reader.Ok ? changes : null;
        }
    }

    /// <summary>The year's whole profile: a field left out is emptied, not kept. <c>Version</c>: the estimate's <c>profileVersion</c>, null when it had none.</summary>
    public sealed record TaxProfileBody(
        IReadOnlyDictionary<Guid, string>? Statuses, int? Dependents, int ChildrenUnder6, string? RentalRegime, IReadOnlyList<PinelCommitment>? Pinel,
        string? ChildcareOutsideHome, string? HomeEmployment, string? Donations, string? DonationsAid,
        IReadOnlyDictionary<Guid, string>? ContributionRates = null, IReadOnlyDictionary<Guid, string>? ActualExpenses = null,
        IReadOnlyDictionary<Guid, string>? PerUnusedCeilings = null, string? RentalDeficitCarried = null,
        IReadOnlyDictionary<Guid, string>? PerCeilings = null, IReadOnlyDictionary<Guid, string>? PerCeilingsExpiring = null, bool PerPooling = false,
        IReadOnlyDictionary<Guid, string>? ExemptIncomes = null, string? DonationsAidLate = null, string? RentalEnergyWorks = null,
        string? Department = null, bool CapitalScale = false, string? DeductibleCsg = null,
        string? AlimonyPaid = null, string? AlimonyAdultChildren = null, int AlimonyAdultChildrenCount = 0, string? CapitalLossesCarried = null,
        int AlternateCustody = 0, bool Cohabiting = false, IReadOnlyList<Guid>? DisabledAdults = null, int DisabledDependents = 0, int AlternateUnder6 = 0,
        uint? Version = null)
    {
        internal TaxProfile? Read(FieldReader reader)
        {
            var rates = (ContributionRates ?? new Dictionary<Guid, string>()).ToDictionary(x => x.Key, x => Rate(reader, x.Value, $"contributionRates.{x.Key}"));
            var expenses = (ActualExpenses ?? new Dictionary<Guid, string>()).ToDictionary(x => x.Key, x => Amount(reader, x.Value, $"actualExpenses.{x.Key}"));
            var unused = (PerUnusedCeilings ?? new Dictionary<Guid, string>()).ToDictionary(x => x.Key, x => Amount(reader, x.Value, $"perUnusedCeilings.{x.Key}"));
            var ceilings = (PerCeilings ?? new Dictionary<Guid, string>()).ToDictionary(x => x.Key, x => Amount(reader, x.Value, $"perCeilings.{x.Key}"));
            var expiring = (PerCeilingsExpiring ?? new Dictionary<Guid, string>()).ToDictionary(x => x.Key, x => Amount(reader, x.Value, $"perCeilingsExpiring.{x.Key}"));
            var exempt = (ExemptIncomes ?? new Dictionary<Guid, string>()).ToDictionary(x => x.Key, x => Amount(reader, x.Value, $"exemptIncomes.{x.Key}"));
            var carried = Amount(reader, RentalDeficitCarried, "rentalDeficitCarried");
            var childcare = Amount(reader, ChildcareOutsideHome, "childcareOutsideHome");
            var home = Amount(reader, HomeEmployment, "homeEmployment");
            var donations = Amount(reader, Donations, "donations");
            var aid = Amount(reader, DonationsAid, "donationsAid");
            var aidLate = Amount(reader, DonationsAidLate, "donationsAidLate");
            var energy = Amount(reader, RentalEnergyWorks, "rentalEnergyWorks");
            var csg = Amount(reader, DeductibleCsg, "deductibleCsg");
            var alimony = Amount(reader, AlimonyPaid, "alimonyPaid");
            var alimonyChildren = Amount(reader, AlimonyAdultChildren, "alimonyAdultChildren");
            var losses = Amount(reader, CapitalLossesCarried, "capitalLossesCarried");
            return reader.Ok
                ? new TaxProfile(Statuses ?? new Dictionary<Guid, string>(), Dependents, ChildrenUnder6, RentalRegime, Pinel ?? [], childcare, home, donations, aid,
                    rates, expenses, unused, carried, ceilings, expiring, PerPooling, exempt, aidLate, energy,
                    string.IsNullOrWhiteSpace(Department) ? null : Department.Trim().ToUpperInvariant(), CapitalScale, csg,
                    alimony, alimonyChildren, AlimonyAdultChildrenCount, losses, AlternateCustody, Cohabiting, DisabledAdults?.Distinct().ToList() ?? [], DisabledDependents, AlternateUnder6)
                : null;
        }
    }

    /// <summary>
    /// Tax assessments spec §6: one declarant of a notice. <c>Deduction</c> is <c>allowance</c> or <c>actual</c>; amounts are euros.
    /// Every figure left out stays absent.
    /// </summary>
    public sealed record TaxAssessmentDeclarantBody(
        Guid? PersonId, int? Rank, MoneyBody? GrossSalaries, string? Deduction, MoneyBody? DeductionAmount, MoneyBody? NetSalaries,
        MoneyBody? PerCeilingYear, MoneyBody? PerUnusedOldest, MoneyBody? PerUnusedMiddle, MoneyBody? PerUnusedLatest,
        MoneyBody? PerCeilingComputed, MoneyBody? PerCeilingNext, MoneyBody? OvertimeExempt = null, MoneyBody? Withholding = null,
        MoneyBody? CreditsAdvance = null);

    /// <summary>
    /// Tax assessments spec §6: a notice, field names as the view's. <c>IssuedYear</c> left out is <c>Year + 1</c>; rates are percent strings.
    /// </summary>
    public sealed record AddTaxAssessmentBody(
        int? Year, int? IssuedYear, IReadOnlyList<TaxAssessmentDeclarantBody>? Declarants, string? Shares, MoneyBody? ReferenceIncome,
        string? AverageRate, string? MarginalRate, MoneyBody? GrossIncome, MoneyBody? TaxableIncome, MoneyBody? CapitalIncomeDeclared,
        MoneyBody? CapitalIncomeTaxable, MoneyBody? RentalIncomeNet, MoneyBody? FlatRateIncome, MoneyBody? ExemptIncomeDeclared,
        MoneyBody? ExemptIncomeNet, MoneyBody? ScaleTax, MoneyBody? ProportionalTax, MoneyBody? TaxBeforeCredits, MoneyBody? CreditsDeclared,
        MoneyBody? CreditsRetained, MoneyBody? NetTax, MoneyBody? Withholding, MoneyBody? Balance, MoneyBody? RentalDeficitCarried, Guid? DocumentId = null,
        MoneyBody? DividendsEligible = null, MoneyBody? CapitalIncomeAlreadyLevied = null, MoneyBody? FlatRatePrepaidCredit = null,
        MoneyBody? RentalDeficitOnRentalIncome = null, MoneyBody? RentalDeficitOnGlobalIncome = null, MoneyBody? PinelReduction = null,
        MoneyBody? ChildcareExpenses = null)
    {
        internal TaxAssessment? Read(FieldReader reader)
        {
            if (Year is null) reader.Add("year", "request.required", "The revenue year is required.");
            var declarants = new List<TaxAssessmentDeclarant>();
            for (var i = 0; i < (Declarants?.Count ?? 0); i++)
            {
                var d = Declarants![i];
                var p = $"declarants[{i}]";
                if (d is null) { reader.Add(p, "request.required", "A declarant is required."); continue; }
                if (d.PersonId is null) reader.Add($"{p}.personId", "request.required", "A declarant is a person.");
                if (d.Rank is null) reader.Add($"{p}.rank", "request.required", "A rank is 1 or 2.");
                SalaryDeduction? deduction = null;
                if (d.Deduction is not null)
                {
                    if (Enum.TryParse<SalaryDeduction>(d.Deduction, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)) deduction = parsed;
                    else reader.Add($"{p}.deduction", "request.deduction", "A deduction is allowance or actual.");
                }
                declarants.Add(new TaxAssessmentDeclarant(
                    new PersonId(d.PersonId ?? Guid.Empty), d.Rank ?? 0, Euros(reader, d.GrossSalaries, $"{p}.grossSalaries"), deduction,
                    Euros(reader, d.DeductionAmount, $"{p}.deductionAmount"), Euros(reader, d.NetSalaries, $"{p}.netSalaries"),
                    Euros(reader, d.PerCeilingYear, $"{p}.perCeilingYear"), Euros(reader, d.PerUnusedOldest, $"{p}.perUnusedOldest"),
                    Euros(reader, d.PerUnusedMiddle, $"{p}.perUnusedMiddle"), Euros(reader, d.PerUnusedLatest, $"{p}.perUnusedLatest"),
                    Euros(reader, d.PerCeilingComputed, $"{p}.perCeilingComputed"), Euros(reader, d.PerCeilingNext, $"{p}.perCeilingNext"),
                    Euros(reader, d.OvertimeExempt, $"{p}.overtimeExempt"), Euros(reader, d.Withholding, $"{p}.withholding"),
                    Euros(reader, d.CreditsAdvance, $"{p}.creditsAdvance")));
            }
            var assessment = new TaxAssessment(
                Year ?? 0, IssuedYear ?? (Year ?? 0) + 1, declarants, reader.Decimal(Shares, "shares"), Euros(reader, ReferenceIncome, "referenceIncome"),
                reader.Decimal(AverageRate, "averageRate"), reader.Decimal(MarginalRate, "marginalRate"), Euros(reader, GrossIncome, "grossIncome"),
                Euros(reader, TaxableIncome, "taxableIncome"), Euros(reader, CapitalIncomeDeclared, "capitalIncomeDeclared"),
                Euros(reader, CapitalIncomeTaxable, "capitalIncomeTaxable"), Euros(reader, RentalIncomeNet, "rentalIncomeNet"),
                Euros(reader, FlatRateIncome, "flatRateIncome"), Euros(reader, ExemptIncomeDeclared, "exemptIncomeDeclared"),
                Euros(reader, ExemptIncomeNet, "exemptIncomeNet"), Euros(reader, ScaleTax, "scaleTax"), Euros(reader, ProportionalTax, "proportionalTax"),
                Euros(reader, TaxBeforeCredits, "taxBeforeCredits"), Euros(reader, CreditsDeclared, "creditsDeclared"),
                Euros(reader, CreditsRetained, "creditsRetained"), Euros(reader, NetTax, "netTax"), Euros(reader, Withholding, "withholding"),
                Euros(reader, Balance, "balance"), Euros(reader, RentalDeficitCarried, "rentalDeficitCarried"), DocumentId,
                Euros(reader, DividendsEligible, "dividendsEligible"), Euros(reader, CapitalIncomeAlreadyLevied, "capitalIncomeAlreadyLevied"),
                Euros(reader, FlatRatePrepaidCredit, "flatRatePrepaidCredit"), Euros(reader, RentalDeficitOnRentalIncome, "rentalDeficitOnRentalIncome"),
                Euros(reader, RentalDeficitOnGlobalIncome, "rentalDeficitOnGlobalIncome"), Euros(reader, PinelReduction, "pinelReduction"),
                Euros(reader, ChildcareExpenses, "childcareExpenses"));
            return reader.Ok ? assessment : null;
        }

        /// <summary>An amount in euros, null when absent; another currency is refused at its <c>currency</c>.</summary>
        private static decimal? Euros(FieldReader reader, MoneyBody? body, string path)
        {
            if (body is null) return null;
            if (reader.Money(body, path) is not { } money) return null;
            if (money.Currency.Code == "EUR") return money.Amount;
            reader.Add(path + ".currency", "request.currency", "A tax notice is in EUR.");
            return null;
        }
    }

    /// <summary>
    /// Tax assessments spec §6: the notice's fields again and the <c>version</c> read with it. A missing version answers 422 at
    /// <c>version</c>: it would otherwise bind to 0 and pass for a conflict.
    /// </summary>
    public sealed record CorrectTaxAssessmentBody(
        int? Year, int? IssuedYear, IReadOnlyList<TaxAssessmentDeclarantBody>? Declarants, string? Shares, MoneyBody? ReferenceIncome,
        string? AverageRate, string? MarginalRate, MoneyBody? GrossIncome, MoneyBody? TaxableIncome, MoneyBody? CapitalIncomeDeclared,
        MoneyBody? CapitalIncomeTaxable, MoneyBody? RentalIncomeNet, MoneyBody? FlatRateIncome, MoneyBody? ExemptIncomeDeclared,
        MoneyBody? ExemptIncomeNet, MoneyBody? ScaleTax, MoneyBody? ProportionalTax, MoneyBody? TaxBeforeCredits, MoneyBody? CreditsDeclared,
        MoneyBody? CreditsRetained, MoneyBody? NetTax, MoneyBody? Withholding, MoneyBody? Balance, MoneyBody? RentalDeficitCarried, uint? Version, Guid? DocumentId = null,
        MoneyBody? DividendsEligible = null, MoneyBody? CapitalIncomeAlreadyLevied = null, MoneyBody? FlatRatePrepaidCredit = null,
        MoneyBody? RentalDeficitOnRentalIncome = null, MoneyBody? RentalDeficitOnGlobalIncome = null, MoneyBody? PinelReduction = null,
        MoneyBody? ChildcareExpenses = null)
    {
        internal TaxAssessment? Read(FieldReader reader)
        {
            var assessment = new AddTaxAssessmentBody(
                Year, IssuedYear, Declarants, Shares, ReferenceIncome, AverageRate, MarginalRate, GrossIncome, TaxableIncome, CapitalIncomeDeclared,
                CapitalIncomeTaxable, RentalIncomeNet, FlatRateIncome, ExemptIncomeDeclared, ExemptIncomeNet, ScaleTax, ProportionalTax, TaxBeforeCredits,
                CreditsDeclared, CreditsRetained, NetTax, Withholding, Balance, RentalDeficitCarried, DocumentId, DividendsEligible,
                CapitalIncomeAlreadyLevied, FlatRatePrepaidCredit, RentalDeficitOnRentalIncome, RentalDeficitOnGlobalIncome, PinelReduction,
                ChildcareExpenses).Read(reader);
            if (Version is null) reader.Add("version", "request.required", "The version read with the tax assessment is required.");
            return reader.Ok ? assessment : null;
        }
    }

    private static TaxInputs? Read(TaxInputsView body, FieldReader reader)
    {
        var declarants = new List<TaxDeclarant>();
        for (var i = 0; i < (body.Declarants?.Count ?? 0); i++)
        {
            var d = body.Declarants![i];
            if (!TaxWire.TryStatus(d.Status, out var status))
                reader.Add($"declarants[{i}].status", "request.status", "A status is non_executive, executive or public.");
            declarants.Add(new TaxDeclarant(d.Name ?? "", Amount(reader, d.SalaryGross, $"declarants[{i}].salaryGross"), status,
                Amount(reader, d.OtherTaxable, $"declarants[{i}].otherTaxable"), Amount(reader, d.PerContributions, $"declarants[{i}].perContributions"),
                d.ContributionRate is null ? null : Rate(reader, d.ContributionRate, $"declarants[{i}].contributionRate"),
                d.ActualExpenses is null ? null : Amount(reader, d.ActualExpenses, $"declarants[{i}].actualExpenses"),
                Amount(reader, d.PerUnusedCeiling, $"declarants[{i}].perUnusedCeiling"),
                Amount(reader, d.SalaryTaxable, $"declarants[{i}].salaryTaxable"),
                d.PerCeiling is null ? null : Amount(reader, d.PerCeiling, $"declarants[{i}].perCeiling"),
                Amount(reader, d.PreviousYearIncome, $"declarants[{i}].previousYearIncome"),
                Amount(reader, d.PerExpiring, $"declarants[{i}].perExpiring"),
                Amount(reader, d.ExemptIncome, $"declarants[{i}].exemptIncome"), Pensions: Amount(reader, d.Pensions, $"declarants[{i}].pensions"), Disabled: d.Disabled, Over65: d.Over65,
                RetirementPensions: Amount(reader, d.RetirementPensions ?? d.Pensions, $"declarants[{i}].{(d.RetirementPensions is null ? "pensions" : "retirementPensions")}")));
        }
        RentalRegime? regime = null;
        if (body.RentalRegime is not null)
        {
            if (TaxWire.TryRegime(body.RentalRegime, out var r)) regime = r;
            else reader.Add("rentalRegime", "request.regime", "A rental regime is micro or real.");
        }
        var inputs = new TaxInputs(
            body.Year, declarants, body.Dependents, body.ChildrenUnder6,
            Amount(reader, body.RentalGross, "rentalGross"), Amount(reader, body.RentalInterest, "rentalInterest"),
            Amount(reader, body.RentalCharges, "rentalCharges"), regime,
            Amount(reader, body.CapitalIncome, "capitalIncome"), Amount(reader, body.NonTaxableIncome, "nonTaxableIncome"),
            Amount(reader, body.PinelReduction, "pinelReduction"), Amount(reader, body.ChildcareOutsideHome, "childcareOutsideHome"),
            Amount(reader, body.HomeEmployment, "homeEmployment"), Amount(reader, body.Donations, "donations"), Amount(reader, body.DonationsAid, "donationsAid"),
            Amount(reader, body.RentalDeficitCarried, "rentalDeficitCarried"), body.PerPooling,
            Amount(reader, body.DonationsAidLate, "donationsAidLate"), Amount(reader, body.RentalEnergyWorks, "rentalEnergyWorks"),
            Amount(reader, body.CapitalDividends, "capitalDividends"), body.CapitalScale, Amount(reader, body.DeductibleCsg, "deductibleCsg"),
            AlimonyPaid: Amount(reader, body.AlimonyPaid, "alimonyPaid"), AlimonyAdultChildren: Amount(reader, body.AlimonyAdultChildren, "alimonyAdultChildren"),
            AlimonyAdultChildrenCount: body.AlimonyAdultChildrenCount,
            RealisedGains: Amount(reader, body.RealisedGains, "realisedGains"),
            CapitalLossesCarried: Amount(reader, body.CapitalLossesCarried, "capitalLossesCarried"),
            AlternateCustody: body.AlternateCustody, SingleParent: body.SingleParent, DisabledDependents: body.DisabledDependents, AlternateUnder6: body.AlternateUnder6,
            RetirementCapWaived: body.RetirementCapWaived);
        return reader.Ok ? inputs : null;
    }

    /// <summary>A percent string (<c>"23.5"</c>) as a fraction; the command's validator holds its bounds (#515).</summary>
    private static decimal Rate(FieldReader reader, string value, string path) => reader.Decimal(value, path) / 100 ?? 0m;

    /// <summary>Absent is 0, a decimal string otherwise; the command's validator holds its bounds (#515).</summary>
    private static decimal Amount(FieldReader reader, string? value, string path) => value is null ? 0m : reader.Decimal(value, path) ?? 0m;
}
