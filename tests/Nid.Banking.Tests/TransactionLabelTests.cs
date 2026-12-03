using Nid.Banking.Domain;

namespace Nid.Banking.Tests;

public class TransactionLabelTests
{
    [Theory]
    [InlineData("PRLV SEPA NETFLIX.COM 0123", "NETFLIX.COM 0123")]
    [InlineData("PAIEMENT PAR CARTE X1234 12/10 Café Hélène", "CAFE HELENE")]
    [InlineData("VIR INST Loyer   Octobre", "LOYER OCTOBRE")]
    [InlineData("CB  AMAZON", "AMAZON")]
    [InlineData("ASSURANCE HABITATION", "ASSURANCE HABITATION")]
    [InlineData("NETFLIX CB MENSUEL", "NETFLIX CB MENSUEL")]
    [InlineData("LOYER VIR 12/10", "LOYER VIR 12/10")]
    [InlineData("CB\u00A0AMAZON", "AMAZON")]
    [InlineData("PRLV SEPA\tNETFLIX", "NETFLIX")]
    [InlineData("CARTE X9876 05/11/2026 BOULANGERIE", "BOULANGERIE")]
    public void Normalizes_the_label(string label, string expected) => Assert.Equal(expected, TransactionLabel.Normalize(label));

    [Fact]
    public void Every_listed_prefix_is_removed()
        => Assert.All(TransactionLabel.Prefixes, p => Assert.Equal("ACME", TransactionLabel.Normalize(p + "acme")));

    [Theory]
    [InlineData("NETFLIX.COM 866-579-7172 NL", "NETFLIX.COM NL")]
    [InlineData("ECHEANCE PRET 00012345 ECH 05/10/26", "ECHEANCE PRET ECH")]
    [InlineData("FREE MOBILE FM12345678", "FREE MOBILE")]
    [InlineData("12345", "")]
    public void Stem_drops_tokens_with_digits(string normalized, string expected) => Assert.Equal(expected, TransactionLabel.Stem(normalized));

    [Theory]
    // The loan number recurs, the date does not: two loans of one creditor get two rules.
    [InlineData("REMB PRET 111111A DU 05/11/26", "REMB PRET 111111A DU")]
    // A reference that changes every month is dropped, as the plain stem drops it.
    [InlineData("ACME ASSURANCES 1111111A11111111", "ACME ASSURANCES")]
    // A date-shaped token is never kept, even when an earlier line holds it.
    [InlineData("REMB PRET 333333C DU 05/10/26", "REMB PRET DU")]
    // A date written with spaces (OFX) is dropped too: its day and year recur, they name no loan.
    [InlineData("REMB PRET 111111A DU 05 11 26", "REMB PRET 111111A DU")]
    public void A_rule_stem_keeps_the_numbers_that_recur(string normalized, string expected)
        => Assert.Equal(expected, TransactionLabel.RuleStem(normalized, [
            "REMB PRET 111111A DU 05/10/26", "REMB PRET 222222B DU 05/10/26", "ACME ASSURANCES 2222222B22222222", "OTHER 05/10/26",
            "REMB PRET 111111A DU 05 10 26",
        ]));

    [Theory]
    [InlineData("REMB PRET 111111A DU", "REMB PRET 111111A DU 05/12/26", true)]
    [InlineData("REMB PRET 111111A DU", "REMB PRET 222222B DU 05/12/26", false)]
    [InlineData("REMB PRET DU", "REMB PRET 222222B DU 05/12/26", true)]
    [InlineData("REMB PRET 111111A DU", "REMB 111111A", false)]
    public void A_rule_reads_a_line_of_its_stem_holding_its_numbers(string ruleStem, string normalized, bool expected)
        => Assert.Equal(expected, TransactionLabel.RuleMatches(ruleStem, normalized));

    [Theory]
    [InlineData("PRLV SEPA PayPal Europe S.a.r.l. et Cie 123/PAYPAL 123", true)]
    [InlineData("PRLV SEPA KLARNA BANK AB", true)]
    [InlineData("LYDIA", true)]
    [InlineData("CB PAYPAL *ACME", false)] // it names the merchant
    [InlineData("CB SUMUP*ACME", false)]
    [InlineData("PRLV SEPA ALMANACH ACME", false)]
    [InlineData("PRLV SEPA ACME PAYPAL", false)]
    public void A_payment_intermediary_opens_the_label_without_a_merchant(string label, bool expected)
        => Assert.Equal(expected, TransactionLabel.IsIntermediary(TransactionLabel.Normalize(label)));
}
