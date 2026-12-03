using Nid.Banking.Domain;
using NodaTime;

namespace Nid.Banking.Tests;

/// <summary>#416: an immediate card's line and its echo on the checking account.</summary>
public class CardEchoesTests
{
    private static readonly Guid Courant = Guid.NewGuid(), Carte = Guid.NewGuid();

    private static Line L(Guid account, int day, decimal amount, string currency = "EUR")
        => new(Guid.NewGuid(), account, new LocalDate(2026, 3, day), amount, currency, "CB");

    [Fact]
    public void The_same_debit_within_three_days_is_an_echo()
    {
        var (echo, card) = (L(Courant, 14, -42m), L(Carte, 12, -42m));

        Assert.Equal([(echo.Id, card.Id)], CardEchoes.Pair([echo, L(Courant, 20, -42m), L(Courant, 13, -41m)], [card]));
    }

    [Fact]
    public void A_debit_too_far_another_currency_or_a_credit_is_none()
        => Assert.Empty(CardEchoes.Pair([L(Courant, 16, -42m), L(Courant, 12, -42m, "USD"), L(Courant, 12, 42m)], [L(Carte, 12, -42m)]));

    /// <summary>#831: a refund on the card echoes on the checking account as a credit.</summary>
    [Fact]
    public void The_same_credit_within_three_days_is_an_echo()
    {
        var (echo, card) = (L(Courant, 15, 42m), L(Carte, 12, 42m));

        Assert.Equal([(echo.Id, card.Id)], CardEchoes.Pair([echo, L(Courant, 13, -42m)], [card]));
    }

    [Fact]
    public void A_debit_never_echoes_a_credit()
    {
        Assert.Empty(CardEchoes.Pair([L(Courant, 12, -42m)], [L(Carte, 12, 42m)]));
        Assert.Empty(CardEchoes.Pair([L(Courant, 12, 42m)], [L(Carte, 12, -42m)]));
    }

    [Fact]
    public void Each_line_pairs_once_nearest_first()
    {
        var (first, second) = (L(Carte, 10, -42m), L(Carte, 12, -42m));
        var (echoFirst, echoSecond) = (L(Courant, 10, -42m), L(Courant, 13, -42m));

        Assert.Equal([(echoFirst.Id, first.Id), (echoSecond.Id, second.Id)],
            CardEchoes.Pair([echoFirst, echoSecond], [first, second]).OrderBy(p => p.Echo == echoSecond.Id).ToList());
    }

    /// <summary>#830: identical purchases the same day are interchangeable, so as many echoes as card lines pair one to one.</summary>
    [Fact]
    public void Identical_purchases_the_same_day_pair_one_to_one()
    {
        List<Line> echoes = [L(Courant, 13, -42m), L(Courant, 13, -42m), L(Courant, 13, -42m)];
        List<Line> card = [L(Carte, 12, -42m), L(Carte, 12, -42m), L(Carte, 12, -42m)];

        var pairs = CardEchoes.Pair(echoes, card);

        Assert.Equal(3, pairs.Count);
        Assert.Equal(echoes.Select(l => l.Id).Order(), pairs.Select(p => p.Echo).Order());
        Assert.Equal(card.Select(l => l.Id).Order(), pairs.Select(p => p.CardLine).Order());
    }

    [Fact]
    public void More_card_lines_than_echoes_the_same_day_are_a_tie()
        => Assert.Empty(CardEchoes.Pair([L(Courant, 12, -42m)], [L(Carte, 12, -42m), L(Carte, 12, -42m)]));

    [Fact]
    public void Identical_echoes_of_card_lines_of_two_days_are_a_tie()
        => Assert.Empty(CardEchoes.Pair([L(Courant, 12, -42m), L(Courant, 12, -42m)], [L(Carte, 11, -42m), L(Carte, 13, -42m)]));

    [Fact]
    public void A_tied_line_does_not_fall_back_on_a_farther_one()
        => Assert.Empty(CardEchoes.Pair([L(Courant, 12, -42m)], [L(Carte, 11, -42m), L(Carte, 13, -42m)]));
}
