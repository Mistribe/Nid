using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Nid.Banking.Domain;

/// <summary>Spec §6.2: a bank label as rules and fingerprints read it, upper-case, accents and bank prefixes gone.</summary>
public static partial class TransactionLabel
{
    /// <summary>Removed when they open the label, longest first.</summary>
    internal static readonly string[] Prefixes =
    [
        "PRLV SEPA ", "PRELEVEMENT EUROPEEN ", "PRELEVEMENT ", "VIR SEPA ", "VIR INST ", "VIREMENT ", "VIR ",
        "PAIEMENT PAR CARTE ", "PAIEMENT CB ", "CB ",
    ];

    // « CARTE X1234 », a leading date (12/10, 12/10/26, 12/10/2026) and a leading card number.
    [GeneratedRegex(@"^(CARTE X\d{4} |\d{2}/\d{2}(/\d{2,4})? |X\d{4} )")]
    private static partial Regex LeadingPattern();

    [GeneratedRegex(@"\bX\d{4}\b")]
    private static partial Regex CardNumber();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    public static string Normalize(string label)
    {
        var decomposed = label.ToUpperInvariant().Normalize(NormalizationForm.FormD);
        var text = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                text.Append(c);

        var result = Spaces().Replace(text.ToString().Normalize(NormalizationForm.FormC), " ").TrimStart();
        for (bool changed = true; changed;)
        {
            changed = false;
            foreach (var prefix in Prefixes)
                if (result.StartsWith(prefix, StringComparison.Ordinal))
                {
                    result = result[prefix.Length..];
                    changed = true;
                }

            if (LeadingPattern().Match(result) is { Success: true } m)
            {
                result = result[m.Length..];
                changed = true;
            }
        }

        return Spaces().Replace(CardNumber().Replace(result, " "), " ").Trim();
    }

    /// <summary>What a recurring debit keeps from one month to the next: the normalized label without its numbers, references and dates.</summary>
    public static string Stem(string normalizedLabel)
        => string.Join(' ', Tokens(normalizedLabel).Where(t => !t.Any(char.IsDigit)));

    [GeneratedRegex(@"^\d{2}/\d{2}(/\d{2,4})?$")]
    private static partial Regex DateToken();

    /// <summary>
    /// #826: the stem a link rule made from a line keeps, its <see cref="Stem"/> plus the tokens holding a digit that also open
    /// <paramref name="earlier"/> (the normalized labels of the account's other lines of the same stem, booked another day): a loan or
    /// contract number, which tells two loans of one creditor apart (« REMB PRET 111111A » and « REMB PRET 222222B »). A reference
    /// that changes every month never recurs and is dropped, as a date always is.
    /// </summary>
    public static string RuleStem(string normalizedLabel, IEnumerable<string> earlier)
    {
        var stem = Stem(normalizedLabel);
        var seen = earlier.Where(l => Stem(l) == stem).SelectMany(Tokens).ToHashSet(StringComparer.Ordinal);
        return string.Join(' ', Tokens(normalizedLabel).Where(t => !t.Any(char.IsDigit) || (!DatePart(t) && seen.Contains(t))));
    }

    // « PAYPAL *ACME » names the merchant, so it is a label like another.
    [GeneratedRegex(@"^(PAYPAL|STRIPE|SUMUP|KLARNA|ALMA|LYDIA)\b(?! ?\*)")]
    private static partial Regex Intermediary();

    /// <summary>#885: a payment intermediary's label that does not name the merchant: it says nothing of what it paid.</summary>
    public static bool IsIntermediary(string normalizedLabel) => Intermediary().IsMatch(normalizedLabel);

    // A date written with slashes (05/11/26) or with spaces (« DU 05 11 26 », OFX): a short number is a day, a month or a year.
    private static bool DatePart(string token) => DateToken().IsMatch(token) || (token.Length <= 4 && token.All(char.IsAsciiDigit));

    /// <summary>Whether a link rule of <paramref name="ruleStem"/> (<see cref="RuleStem"/>) reads the line: the same stem, and every number it keeps.</summary>
    public static bool RuleMatches(string ruleStem, string normalizedLabel)
    {
        if (Stem(ruleStem) != Stem(normalizedLabel))
            return false;
        var tokens = Tokens(normalizedLabel).ToHashSet(StringComparer.Ordinal);
        return Tokens(ruleStem).Where(t => t.Any(char.IsDigit)).All(tokens.Contains);
    }

    private static string[] Tokens(string normalizedLabel) => normalizedLabel.Split(' ', StringSplitOptions.RemoveEmptyEntries);
}
