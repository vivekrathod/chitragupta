using Chitragupta.Contracts;

namespace Chitragupta.Web.Tests;

public class BenefitViewTests
{
    private readonly Household _home = Household.Sample();

    private static string[] Names(IEnumerable<CardPeriodsDto> groups) =>
        [.. groups.SelectMany(group => group.Periods).Select(period => period.BenefitName)];

    [Fact]
    public void A_window_lists_the_cards_that_end_soonest_first_and_drops_the_rest()
    {
        var shown = BenefitView.InView(_home.Cards, 14, "");

        Assert.Equal(["Dining Card", "Travel Card"], shown.Select(group => group.Card.ProductName));
        Assert.Equal(["Cafe credit", "Dining credit", "Hotel credit", "Lounge passes"], Names(shown));
    }

    [Theory]
    [InlineData(4, 2)]
    [InlineData(5, 3)]
    [InlineData(12, 4)]
    public void A_window_includes_its_last_day(int days, int expected) =>
        Assert.Equal(expected, Names(BenefitView.InView(_home.Cards, days, "")).Length);

    [Fact]
    public void All_keeps_every_benefit_every_card_and_the_servers_order()
    {
        var shown = BenefitView.InView(_home.Cards, null, "");

        Assert.Equal(_home.Cards.Select(group => group.Card.Id), shown.Select(group => group.Card.Id));
        Assert.Equal(_home.Cards.Sum(group => group.Periods.Count), Names(shown).Length);
    }

    [Fact]
    public void Every_word_of_a_search_must_match_the_benefit_or_its_card()
    {
        Assert.Equal(["Hotel credit"], Names(BenefitView.InView(_home.Cards, null, "PORTAL alex")));
        Assert.Equal(["Streaming credit"], Names(BenefitView.InView(_home.Cards, null, "3333")));
        Assert.Empty(BenefitView.InView(_home.Cards, null, "portal blair"));
    }

    [Fact]
    public void A_status_keeps_only_its_benefits_and_partly_used_counts_as_to_use()
    {
        var all = BenefitView.InView(_home.Cards, null, "");

        Assert.Equal(["Dining credit"], Names(BenefitView.WithStatus(all, BenefitView.Used)));
        Assert.Contains("Cafe credit", Names(BenefitView.WithStatus(all, BenefitView.ToUse)));
        Assert.Same(all, BenefitView.WithStatus(all, BenefitView.AnyStatus));
    }

    [Fact]
    public void Dollars_left_leave_out_used_benefits_and_those_without_a_dollar_value() =>
        Assert.Equal(115m, BenefitView.DollarsLeft(BenefitView.InView(_home.Cards, 14, "").SelectMany(group => group.Periods)));

    [Fact]
    public void Miles_show_once_they_lapse_in_the_window_and_never_without_an_expiry_date()
    {
        Assert.Equal(["Sky Miles"], BenefitView.Lapsing(_home.Balances, 14, "").Select(balance => balance.Program));
        Assert.Equal(["Sky Miles", "Rail Points"], BenefitView.Lapsing(_home.Balances, null, "").Select(balance => balance.Program));
        Assert.Equal(["Rail Points"], BenefitView.Lapsing(_home.Balances, null, "blair rail").Select(balance => balance.Program));
        Assert.Empty(BenefitView.Lapsing([Household.Balance("Alex", "Gone", -1)], null, ""));
    }
}
