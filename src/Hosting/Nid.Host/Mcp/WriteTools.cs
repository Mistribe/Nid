using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Nid.Host.Mcp;

/// <summary>An amount as the document prints it, copied as a decimal string.</summary>
public sealed record MoneyArgument(
    [property: Description("A decimal string with a point, e.g. '1234.56'.")] string? Amount,
    [property: Description("ISO 4217 code, e.g. 'EUR'.")] string? Currency);

/// <summary>One line of a statement, as printed.</summary>
public sealed record StatementMovement(
    [property: Description("The line's date, ISO (yyyy-mm-dd).")] string? On,
    [property: Description("'contribution', 'withdrawal', 'income' or 'expense'.")] string? Kind,
    [property: Description("A positive decimal string with a point, in the envelope's currency.")] string? Amount,
    [property: Description("The line's text as printed, 200 characters at most.")] string? Label,
    [property: Description("The bank's reference for the line, if printed, 100 characters at most.")] string? Ref,
    [property: Description("'dividend', 'interest' or 'distribution' for money the envelope paid out directly (a brokerage account's "
        + "dividend, a coupon), on a 'withdrawal' or an 'income' only, never on a savings account (livret). A plain withdrawal from a "
        + "PEA stays a withdrawal: leave it empty. On an employee savings plan (PEE, collective PER), a 'contribution' the employer paid: "
        + "'employer_match' (abondement), 'profit_sharing' (intéressement) or 'participation'; the employee's own payment stays empty.")] string? Category = null);

/// <summary>#185: a tranche of an employee savings plan, as the plan keeper's statement prints it.</summary>
public sealed record StatementTranche(
    [property: Description("The date the tranche becomes available, ISO (yyyy-mm-dd).")] string? AvailableOn,
    [property: Description("The tranche's amount on the statement, a positive decimal string with a point.")] string? Amount);

/// <summary>One line of a holdings statement, as printed (issue #34 §6).</summary>
public sealed record HoldingsLine(
    [property: Description("The holding's name as printed, e.g. 'R-Co Valor C EUR'.")] string? Name,
    [property: Description("The ISIN, if printed (12 characters).")] string? Isin,
    [property: Description("Only for a holding Nid does not have yet: 'euro_fund', 'fund', 'etf', 'equity', 'bond', 'structured', 'cash', 'scpi' or 'other'.")] string? Kind,
    [property: Description("The units, if printed, a decimal string with a point; none for a euro fund or cash.")] string? Units,
    [property: Description("The unit price, if printed, a decimal string with a point; none for a euro fund or cash.")] string? UnitPrice,
    [property: Description("The line's value as printed, a decimal string with a point, in the envelope's currency.")] string? Value,
    [property: Description("The average cost per unit (PRU), if printed.")] string? CostBasisPerUnit);

/// <summary>One movement on a holding, as printed.</summary>
public sealed record HoldingsMovement(
    [property: Description("The holding's ISIN or name, as a line or the envelope names it.")] string? Holding,
    [property: Description("The value date, ISO (yyyy-mm-dd).")] string? On,
    [property: Description("'allocation_in' (a payment's share), 'allocation_out' (a withdrawal's share), 'maturity', 'fee' (taken in units), "
        + "'interest' (profit sharing) or 'income' (a dividend). Switches are left out.")] string? Kind,
    [property: Description("The units, if printed, a decimal string with a point; Nid gives them the kind's sign.")] string? Units,
    [property: Description("The unit price, if printed.")] string? UnitPrice,
    [property: Description("A positive decimal string with a point, in the envelope's currency.")] string? Amount,
    [property: Description("The line's text as printed, 200 characters at most.")] string? Label,
    [property: Description("The insurer's reference for the line, if printed, 200 characters at most.")] string? Ref);

/// <summary>One share of a breakdown, as the factsheet prints it.</summary>
public sealed record BreakdownShare(
    [property: Description("The region or sector code.")] string? Code,
    [property: Description("The share in percent, above 0, one decimal at most, e.g. 62.5.")] decimal? Pct);

/// <summary>One row of a bank's amortisation table, as printed (spec 4D2 §2, 3F2's <c>BankRow</c>).</summary>
public sealed record AmortizationRow(
    [property: Description("The due date, ISO (yyyy-mm-dd).")] string? DueDate,
    [property: Description("The payment without insurance, a decimal string with a point, e.g. '1159.92'.")] string? Payment,
    [property: Description("The interest, a decimal string with a point.")] string? Interest,
    [property: Description("The principal repaid, a decimal string with a point.")] string? Principal,
    [property: Description("The insurance, only if the table gives it, a decimal string with a point.")] string? Insurance,
    [property: Description("The remaining balance right after the payment (capital restant dû), a decimal string with a point.")] string? Crd);

/// <summary>Spec 4D1 D1: one tool per document; a proposal by default, a direct write with `apply` and `write:direct` (D2).</summary>
[McpServerToolType]
public sealed partial class WriteTools
{
    private sealed record StatementArguments(string AsOf, MoneyArgument? Value, StatementMovement[]? Movements, StatementTranche[]? Availability);

    private sealed record HoldingsSnapshotArguments(
        string AsOf, string? SourceLabel, HoldingsLine[] Lines, HoldingsMovement[]? Movements, bool RecordValuation);

    private sealed record BreakdownArguments(string Isin, string AsOf, BreakdownShare[] Regions, BreakdownShare[]? Sectors);

    private sealed record PayslipArguments(string PaidOn, MoneyArgument Net, MoneyArgument? Gross, MoneyArgument? Taxable, string? PhaseLabel);

    private sealed record InvoiceArguments(string ChargedOn, MoneyArgument Amount);

    private sealed record AmortizationArguments(AmortizationRow[] Rows);

    private sealed record BankLinkArguments(Guid TransactionId, string Module, Guid ItemId, string? Key, string? Category);

    public sealed record BankCategoryLine(Guid TransactionId, Guid CategoryId);

    private sealed record BankCategoriesArguments(BankCategoryLine[] Lines);

    /// <summary>A tool's arguments as a proposal payload: camelCase, absent fields left out (the handler normalizes the rest).</summary>
    [JsonSourceGenerationOptions(JsonSerializerDefaults.Web, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonSerializable(typeof(StatementArguments))]
    [JsonSerializable(typeof(HoldingsSnapshotArguments))]
    [JsonSerializable(typeof(BreakdownArguments))]
    [JsonSerializable(typeof(PayslipArguments))]
    [JsonSerializable(typeof(InvoiceArguments))]
    [JsonSerializable(typeof(AmortizationArguments))]
    [JsonSerializable(typeof(BankLinkArguments))]
    [JsonSerializable(typeof(BankCategoriesArguments))]
    [JsonSerializable(typeof(BankCategoryLine[]))]
    [JsonSerializable(typeof(Guid[]))] // get_spending's accounts
    // The tools' parameters: under NativeAOT the SDK finds no metadata for them by reflection.
    [JsonSerializable(typeof(string))]
    [JsonSerializable(typeof(bool))]
    [JsonSerializable(typeof(int?))]
    [JsonSerializable(typeof(uint))]
    [JsonSerializable(typeof(Guid?))]
    [JsonSerializable(typeof(MoneyArgument))]
    [JsonSerializable(typeof(StatementMovement[]))]
    [JsonSerializable(typeof(StatementTranche[]))]
    [JsonSerializable(typeof(HoldingsLine[]))]
    [JsonSerializable(typeof(HoldingsMovement[]))]
    [JsonSerializable(typeof(BreakdownShare[]))]
    [JsonSerializable(typeof(AmortizationRow[]))]
    [JsonSerializable(typeof(Nid.Core.Application.Projection.ProjectionOverridesView))]
    [JsonSerializable(typeof(IReadOnlyList<Nid.Core.Application.Projection.ProjectionEventView>))]
    [JsonSerializable(typeof(IReadOnlyList<Nid.Core.Application.Projection.ScenarioRetirementView>))]
    [JsonSerializable(typeof(IReadOnlyList<Api.RealEstateEndpoints.InsuranceQuoteBody>))]
    [JsonSerializable(typeof(IReadOnlyList<Api.RealEstateEndpoints.LoanPenaltyBody>))]
    private sealed partial class ArgumentsJson : JsonSerializerContext;

    /// <summary>The tools' own parameter types, for the SDK's options (McpSetup).</summary>
    internal static JsonSerializerContext Arguments => ArgumentsJson.Default;

    /// <summary>What every write tool's description ends with (spec 4D1 §5): no « Untrusted » sentence, a rule on copying.</summary>
    public const string Rules = "Copy the document as written and invent nothing: leave out what it does not show. "
        + "By default this creates a proposal that an adult approves in Nid" + ApplyClause;

    /// <summary>Left out of the assistant's descriptions, which never apply (#499).</summary>
    public const string ApplyClause = "; apply=true writes directly and needs the 'write:direct' scope.";

    /// <summary>Tranche 3 design §4.2: the source document, which the hand-written tools alone take.</summary>
    private const string DocumentArgument = "The id of the document this was read from, if it is in Nid (list_documents): it is linked to the element, "
        + "so whoever decides can open it. One you cannot read is refused as not found.";

    [McpServerTool(Name = "propose_statement", ReadOnly = false, Destructive = false, Idempotent = true)]
    [Description("An account statement for one envelope: its value on the statement's date and the movements it lists. One call per "
        + "envelope; the envelopes of one statement share a sourceLabel. Movements already in Nid are flagged and left out. A plan "
        + "keeper's statement of an employee savings plan also gives each contribution's category and "
        + "the plan's availability dates, which replace the plan's own. " + Rules)]
    public static Task<CallToolResult> ProposeStatement(IServiceProvider services,
        [Description("The envelope's id (list_envelopes).")] Guid envelopeId,
        [Description("The statement's date, ISO (yyyy-mm-dd).")] string asOf,
        [Description("The envelope's value on asOf, in its currency.")] MoneyArgument? value = null,
        [Description("The statement's movements for this envelope, at most 200.")] StatementMovement[]? movements = null,
        [Description("An employee savings plan (PEE) only: every tranche the statement prints by availability date (each date once, "
            + "at most 120), the amounts as printed.")] StatementTranche[]? availability = null,
        [Description("The document's name, e.g. 'Relevé PEA septembre 2025', 200 characters at most.")] string? sourceLabel = null,
        [Description(DocumentArgument)] Guid? documentId = null,
        [Description("true: write directly instead of proposing.")] bool apply = false,
        CancellationToken ct = default)
        => McpCalls.ProposeAsync(services, "investments.record_statement", envelopeId, JsonSerializer.SerializeToElement(new StatementArguments(asOf, value, movements, availability), ArgumentsJson.Default.StatementArguments), sourceLabel, apply, documentId, ct);

    [McpServerTool(Name = "propose_holdings_snapshot", ReadOnly = false, Destructive = false, Idempotent = true)]
    [Description("A statement's holdings for one envelope: each holding's line on the statement's date and the movements it lists per "
        + "holding. One call per envelope and statement. Holdings are matched by ISIN, then by exact name; any other line is proposed as a "
        + "new holding. A snapshot of the same date is replaced. Movements already in Nid are flagged and left out. " + Rules)]
    public static Task<CallToolResult> ProposeHoldingsSnapshot(IServiceProvider services,
        [Description("The envelope's id (list_envelopes).")] Guid envelopeId,
        [Description("The statement's date, ISO (yyyy-mm-dd).")] string asOf,
        [Description("Every holding line of the statement, at most 100.")] HoldingsLine[] lines,
        [Description("The statement's movements per holding, at most 200.")] HoldingsMovement[]? movements = null,
        [Description("true: also record the lines' sum as the envelope's value on asOf. Done anyway when asOf is after the envelope's last value.")] bool recordValuation = false,
        [Description("The document's name, e.g. 'Information trimestrielle 30/06/2026', 200 characters at most.")] string? sourceLabel = null,
        [Description(DocumentArgument)] Guid? documentId = null,
        [Description("true: write directly instead of proposing.")] bool apply = false,
        CancellationToken ct = default)
        => McpCalls.ProposeAsync(services, "investments.record_holdings_snapshot", envelopeId,
            JsonSerializer.SerializeToElement(new HoldingsSnapshotArguments(asOf, sourceLabel, lines, movements, recordValuation), ArgumentsJson.Default.HoldingsSnapshotArguments), sourceLabel, apply, documentId, ct);

    [McpServerTool(Name = "propose_breakdown", ReadOnly = false, Destructive = false, Idempotent = true)]
    [Description("A security's breakdown by region, and by sector if given, copied from its factsheet (DIC, fund sheet, issuer's page), "
        + "for the holding of that ISIN in one envelope; it applies to every holding of that ISIN. A euro fund or cash has none. Regions, each "
        + "share adding up to exactly 100: north_america (United States and Canada), europe_ex_france (United Kingdom, Switzerland and the "
        + "euro-area countries other than France, and the rest of Europe), france, japan, asia_pacific_ex_japan (Australia, Hong Kong, "
        + "Singapore, New Zealand), emerging (China, India, Brazil, Taiwan, Korea and the other emerging markets), other. Sectors (GICS): "
        + "information_technology, health_care, financials, industrials, consumer_discretionary, consumer_staples, energy, materials, "
        + "communication_services, utilities, real_estate, other. A breakdown of the same ISIN and date is replaced. " + Rules)]
    public static Task<CallToolResult> ProposeBreakdown(IServiceProvider services,
        [Description("The envelope's id (list_envelopes) holding the security.")] Guid envelopeId,
        [Description("The security's ISIN (12 characters).")] string isin,
        [Description("The factsheet's date, ISO (yyyy-mm-dd).")] string asOf,
        [Description("The regions, the shares adding up to exactly 100.")] BreakdownShare[] regions,
        [Description("The sectors, if the factsheet gives them, adding up to exactly 100.")] BreakdownShare[]? sectors = null,
        [Description("The document's name, e.g. 'Fiche Amundi MSCI World', 200 characters at most.")] string? sourceLabel = null,
        [Description(DocumentArgument)] Guid? documentId = null,
        [Description("true: write directly instead of proposing.")] bool apply = false,
        CancellationToken ct = default)
        => McpCalls.ProposeAsync(services, "investments.record_breakdown", envelopeId,
            JsonSerializer.SerializeToElement(new BreakdownArguments(isin, asOf, regions, sectors), ArgumentsJson.Default.BreakdownArguments), sourceLabel, apply, documentId, ct);

    [McpServerTool(Name = "propose_payslip", ReadOnly = false, Destructive = false, Idempotent = true)]
    [Description("A payslip for one income source. Nid compares its net with the expected pay: within the tolerance (2 % by default), "
        + "with the same gross when both are known, and with the same net taxable income when the payslip gives one, it answers 'conforme' and records nothing; otherwise the expected pay "
        + "changes from that month's payment date. A payslip paid when no period of the source runs (before its first period, or "
        + "after it ended) is refused at paidOn: Nid never creates a period, propose_add_income_phase adds one first. " + Rules)]
    public static Task<CallToolResult> ProposePayslip(IServiceProvider services,
        [Description("The income source's id (list_income_sources).")] Guid incomeSourceId,
        [Description("The payment date printed on the payslip, ISO (yyyy-mm-dd).")] string paidOn,
        [Description("The net paid.")] MoneyArgument net,
        [Description("The gross, if printed.")] MoneyArgument? gross = null,
        [Description("The net taxable income (« net imposable »), if printed.")] MoneyArgument? taxable = null,
        [Description("The period's label (get_income_source), needed when several run at once.")] string? phaseLabel = null,
        [Description("The document's name, e.g. 'Bulletin de paie septembre 2025', 200 characters at most.")] string? sourceLabel = null,
        [Description(DocumentArgument)] Guid? documentId = null,
        [Description("true: write directly instead of proposing.")] bool apply = false,
        CancellationToken ct = default)
        => McpCalls.ProposeAsync(services, "income.change_pay", incomeSourceId, JsonSerializer.SerializeToElement(new PayslipArguments(paidOn, net, gross, taxable, phaseLabel), ArgumentsJson.Default.PayslipArguments), sourceLabel, apply, documentId, ct);

    [McpServerTool(Name = "propose_bank_link", ReadOnly = false, Destructive = false, Idempotent = true)]
    [Description("Link one bank line (list_bank_transactions) to the charge it pays: a subscription, a loan or a property (list_expected_charges), a credit line to an income source's payment (module 'income'), or an expense line to the vehicle whose running cost it is (module 'assets'; the cost is then recorded with the line, never typed twice). "
        + "The proposal shows the line and the charge, and the gap between their amounts. " + Rules)]
    public static Task<CallToolResult> ProposeBankLink(IServiceProvider services,
        [Description("The bank line's id (list_bank_transactions).")] Guid transactionId,
        [Description("'subscriptions' (a subscription), 'realestate' (a loan or a property), 'income' (an income source, for a credit line) or 'assets' (a vehicle, for an expense line).")] string module,
        [Description("The item's id: the subscription, loan, property or income source the line pays.")] Guid itemId,
        [Description("The charge's key (list_expected_charges), when the item has several; else the nearest charge is taken.")] string? key = null,
        [Description("For a vehicle ('assets') only: the cost's category, one of service, inspection, repair, tyres, fuel, other (other when left out).")] string? category = null,
        [Description("The document's name, e.g. 'Relevé octobre 2026', 200 characters at most.")] string? sourceLabel = null,
        [Description("true: write directly instead of proposing.")] bool apply = false,
        CancellationToken ct = default)
        => McpCalls.ProposeAsync(services, "banking.link_transaction", itemId,
            JsonSerializer.SerializeToElement(new BankLinkArguments(transactionId, module, itemId, key, category), ArgumentsJson.Default.BankLinkArguments), sourceLabel, apply, null, ct);

    [McpServerTool(Name = "propose_bank_categories", ReadOnly = false, Destructive = false, Idempotent = true)]
    [Description("Give a category to bank lines (list_uncategorised_bank_transactions): 1 to 100 lines, each with the id of a category in use. "
        + "Use only the line and category ids the tools gave, and invent nothing: leave out a line no category fits. "
        + "Nothing changes until an adult approves it in « À valider »; a line a person already categorised keeps its category.")]
    public static Task<CallToolResult> ProposeBankCategories(IServiceProvider services,
        [Description("The lines and their categories: { transactionId, categoryId }, 100 at most, each line once.")] BankCategoryLine[] lines,
        CancellationToken ct = default)
        => McpCalls.ProposeAsync(services, "banking.categorise_transactions", null,
            JsonSerializer.SerializeToElement(new BankCategoriesArguments(lines), ArgumentsJson.Default.BankCategoriesArguments), null, false, null, ct);

    [McpServerTool(Name = "propose_invoice", ReadOnly = false, Destructive = false, Idempotent = true)]
    [Description("An invoice for one subscription, all taxes included. Nid compares it with the price on that date: the same, to the "
        + "cent, answers 'conforme' and records nothing; otherwise the price changes from chargedOn. " + Rules)]
    public static Task<CallToolResult> ProposeInvoice(IServiceProvider services,
        [Description("The subscription's id (list_subscriptions).")] Guid subscriptionId,
        [Description("The date charged, ISO (yyyy-mm-dd).")] string chargedOn,
        [Description("The amount charged, all taxes included.")] MoneyArgument amount,
        [Description("The document's name, e.g. 'Facture Netflix septembre 2025', 200 characters at most.")] string? sourceLabel = null,
        [Description(DocumentArgument)] Guid? documentId = null,
        [Description("true: write directly instead of proposing.")] bool apply = false,
        CancellationToken ct = default)
        => McpCalls.ProposeAsync(services, "subscriptions.change_price", subscriptionId, JsonSerializer.SerializeToElement(new InvoiceArguments(chargedOn, amount), ArgumentsJson.Default.InvoiceArguments), sourceLabel, apply, documentId, ct);

    [McpServerTool(Name = "propose_amortization", ReadOnly = false, Destructive = true, Idempotent = true)]
    [Description("A bank's amortisation table for one loan: every row as printed, in date order, 1200 rows at most, the whole table in "
        + "one call. Nid checks it against the loan and compares it with its own schedule; the answer's summary gives the largest gap "
        + "and the date the remaining balance diverges by more than 1, to tell the adult. The same table already the loan's reference "
        + "answers 'conforme'. Approved, it replaces the stored table and, unless the adult says otherwise, becomes the loan's "
        + "reference; applied directly, it becomes the reference. " + Rules)]
    public static Task<CallToolResult> ProposeAmortization(IServiceProvider services,
        [Description("The loan's id (list_loans).")] Guid loanId,
        [Description("Every row of the table, as printed: payment excludes insurance; crd is the balance after the payment.")] AmortizationRow[] rows,
        [Description("The document's name, e.g. 'Tableau d’amortissement prêt maison', 200 characters at most.")] string? sourceLabel = null,
        [Description(DocumentArgument)] Guid? documentId = null,
        [Description("true: write directly instead of proposing.")] bool apply = false,
        CancellationToken ct = default)
        => McpCalls.ProposeAsync(services, "realestate.import_amortization", loanId, JsonSerializer.SerializeToElement(new AmortizationArguments(rows), ArgumentsJson.Default.AmortizationArguments), sourceLabel, apply, documentId, ct);
}
