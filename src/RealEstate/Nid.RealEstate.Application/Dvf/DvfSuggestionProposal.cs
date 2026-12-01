using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Nid.Core.Contracts;
using Nid.Platform.Contracts;
using Nid.RealEstate.Domain;
using NodaTime;
using NodaTime.Text;
using UnambitiousFx.Functional;
using UnambitiousFx.Functional.Failures;
using UnambitiousFx.Synapse.Abstractions;

namespace Nid.RealEstate.Application.Dvf;

/// <summary>
/// #11 §5.5: `{ asOf, amount { amount, currency }, dvf }` on a property; subject key: the property (one pending suggestion, a new
/// one supersedes it). The server recomputes `dvf` at every check, so a sent block is never trusted: a submission's date and amount are
/// today's computation; an approval keeps the date and the amount shown (the amount may be edited), with the fresh `dvf`.
/// </summary>
public sealed partial class DvfSuggestionProposal(
    DvfSuggestions suggestions, IHouseholdCalendar calendar, IValuations valuations, IInvoker invoker, IApprovingProposal approving) : IProposalHandler
{
    public const string KindName = "realestate.suggest_valuation";
    public const string Note = "Estimation DVF";

    public string Module => "realestate";
    public string Kind => KindName;
    public int PayloadVersion => 1;

    private sealed record DatedAmount(string AsOf, PropertyMoneyView Amount);

    /// <summary>The value recorded at the date, the one before it, the proposed one: what the web's value comparison reads.</summary>
    private sealed record Comparison(DatedAmount? Current, DatedAmount? Previous, DatedAmount? Proposed);

    [JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
    [JsonSerializable(typeof(Comparison))]
    [JsonSerializable(typeof(JsonObject))]
    private sealed partial class DvfSuggestionJson : JsonSerializerContext;

    public async Task<Result<ProposalCheck>> ValidateAsync(ItemId target, JsonElement payload, bool edited, CancellationToken ct)
    {
        var today = await calendar.TodayAsync(ct);
        var computed = await suggestions.ComputeAsync(target, today, ct);
        if (!computed.TryGetValue(out var suggestion))
            return Result.Failure<ProposalCheck>(computed.TryGetFailure(out var refused) ? refused! : throw new InvalidOperationException());
        var (asOf, amount) = (today, suggestion!.Value);
        // Core sets approving.Id before an approval's check: only then are the payload's date and amount read.
        if (approving.Id is not null)
        {
            var read = Read(payload);
            if (!read.TryGetValue(out var shown))
                return Result.Failure<ProposalCheck>(read.TryGetFailure(out var unreadable) ? unreadable! : throw new InvalidOperationException());
            if (shown.AsOf > today)
                return Result.Failure<ProposalCheck>(FieldErrors.At(new Failure(CoreFactCodes.DateInFuture, "A value is dated today or before.", null), "payload.asOf"));
            (asOf, amount) = shown;
        }
        return Result.Success(new ProposalCheck(target.Value.ToString(), [], Normalized(asOf, amount, suggestion)));
    }

    /// <summary>Only the amount is edited: the date and the comparables are the suggestion's.</summary>
    public Failure? RefuseEdit(JsonElement submitted, JsonElement edited)
    {
        var path = Raw(submitted, "asOf") is not { } before || Raw(edited, "asOf") != before ? "payload.asOf"
            : !submitted.TryGetProperty("dvf", out var was) || !edited.TryGetProperty("dvf", out var now) || !JsonElement.DeepEquals(was, now) ? "payload.dvf"
            : null;
        return path is null
            ? null
            : FieldErrors.Shape([new FieldError(path, FieldErrors.ShapeCode, "Only the amount is edited: reject this suggestion and recalculate.")]);
    }

    public async Task<JsonElement> PreviewAsync(ItemId target, JsonElement payload, CancellationToken ct)
    {
        if (!Read(payload).TryGetValue(out var p))
            return JsonSerializer.SerializeToElement(new Comparison(null, null, null), DvfSuggestionJson.Default.Comparison);
        async Task<Valuation?> LatestAsync(LocalDate on) => (await valuations.LatestAsync(target, on, ct)).TryGetValue(out var latest) ? latest!.Value : null;
        var atDate = await LatestAsync(p.AsOf);
        var current = atDate?.AsOf == p.AsOf ? atDate : null;
        var previous = current is null ? atDate : await LatestAsync(p.AsOf.PlusDays(-1));
        return JsonSerializer.SerializeToElement(
            new Comparison(View(current), View(previous), new DatedAmount(Iso(p.AsOf), new PropertyMoneyView(LoanReading.Amount(p.Amount), Euro))),
            DvfSuggestionJson.Default.Comparison);
    }

    public async Task<Result<IReadOnlyList<Guid>>> ApplyAsync(ItemId target, JsonElement payload, CancellationToken ct)
    {
        var read = Read(payload);
        if (!read.TryGetValue(out var p))
            return Result.Failure<IReadOnlyList<Guid>>(read.TryGetFailure(out var unreadable) ? unreadable! : throw new InvalidOperationException());
        var recorded = await invoker.InvokeAsync(new RecordPropertyValuationCommand(target, p.AsOf, p.Amount, Note), ct);
        return recorded.Map(id => (IReadOnlyList<Guid>)[id]);
    }

    private const string Euro = "EUR";

    private static DatedAmount? View(Valuation? v) => v is null ? null : new(Iso(v.AsOf), new PropertyMoneyView(LoanReading.Amount(v.Value.Amount), v.Value.Currency.Code));

    /// <summary>The date and the amount: an ISO date, a positive amount in euros with two decimals at most.</summary>
    internal static Result<(LocalDate AsOf, decimal Amount)> Read(JsonElement payload)
    {
        var errors = new List<FieldError>();
        LocalDate asOf = default;
        if (Text(payload, "asOf") is not { } date || LocalDatePattern.Iso.Parse(date) is not { Success: true } parsed)
            errors.Add(new FieldError("payload.asOf", FieldErrors.ShapeCode, "An ISO date (yyyy-mm-dd) is required."));
        else
            asOf = parsed.Value;
        var money = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("amount", out var m) ? m : default;
        decimal amount = 0;
        if (Text(money, "amount") is not { } text || !decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount)
            || PropertyRules.Positive(amount, "amount") is not null)
            errors.Add(new FieldError("payload.amount.amount", FieldErrors.ShapeCode, "A positive amount with two decimals at most (e.g. '173000.00')."));
        if (Text(money, "currency") != Euro)
            errors.Add(new FieldError("payload.amount.currency", FieldErrors.ShapeCode, "Public sales are in euros: 'EUR'."));
        return errors.Count > 0 ? Result.Failure<(LocalDate, decimal)>(FieldErrors.Shape(errors)) : Result.Success((asOf, amount));
    }

    /// <summary>The known fields only, `dvf` from the server's computation: what is fingerprinted, stored and applied.</summary>
    private static JsonElement Normalized(LocalDate asOf, decimal amount, DvfSuggestion s)
    {
        var reasons = new JsonArray();
        foreach (var r in s.Reasons)
        {
            var reason = new JsonObject { ["code"] = r.Code };
            if (r.Count is { } count) reason["count"] = count;
            if (r.Newest is { } newest) reason["newest"] = Iso(newest);
            if (r.Percent is { } percent) reason["percent"] = percent;
            reasons.Add(reason);
        }
        var comparables = new JsonArray();
        foreach (var c in s.Comparables)
            comparables.Add(new JsonObject
            {
                ["soldOn"] = Iso(c.SoldOn), ["surfaceM2"] = LoanReading.Amount(c.SurfaceM2), ["rooms"] = c.Rooms, ["price"] = LoanReading.Amount(c.Price),
                ["pricePerM2"] = LoanReading.Amount(c.PricePerM2), ["distanceM"] = c.DistanceM,
            });
        var body = new JsonObject
        {
            ["asOf"] = Iso(asOf),
            ["amount"] = new JsonObject { ["amount"] = LoanReading.Amount(amount), ["currency"] = Euro },
            ["dvf"] = new JsonObject
            {
                ["value"] = LoanReading.Amount(s.Value), ["low"] = LoanReading.Amount(s.Low), ["high"] = LoanReading.Amount(s.High),
                ["medianPerM2"] = LoanReading.Amount(s.MedianPerM2), ["surfaceM2"] = LoanReading.Amount(s.SurfaceM2),
                ["confidence"] = s.Confidence.ToString().ToLowerInvariant(), ["reasons"] = reasons, ["count"] = s.Count, ["discarded"] = s.Discarded,
                ["newestSale"] = Iso(s.NewestSale), ["radiusM"] = s.RadiusM, ["since"] = s.Since is { } since ? Iso(since) : null,
                ["comparables"] = comparables,
            },
        };
        return JsonSerializer.SerializeToElement(body, DvfSuggestionJson.Default.JsonObject);
    }

    private static string? Text(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string? Raw(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value.GetRawText() : null;

    private static string Iso(LocalDate date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
