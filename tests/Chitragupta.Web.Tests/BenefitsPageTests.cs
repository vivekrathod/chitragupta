using AngleSharp.Dom;
using Bunit;
using Bunit.TestDoubles;
using Chitragupta.Contracts;
using Chitragupta.Web.Layout;
using Chitragupta.Web.Pages;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Chitragupta.Web.Tests;

public sealed class BenefitsPageTests : IDisposable
{
    private readonly BunitContext _app = new();
    private readonly Household _home = Household.Sample();

    public BenefitsPageTests()
    {
        _app.Services.AddSingleton(new HttpClient(_home) { BaseAddress = new Uri("http://localhost/") });
        _app.Services.AddSingleton<TrackerClient>();
        _app.Services.AddSingleton<ViewChoices>();
    }

    public void Dispose() => _app.Dispose();

    private IRenderedComponent<Benefits> Open()
    {
        var page = _app.Render<Benefits>();
        page.WaitForElement(".five24");
        return page;
    }

    private static IElement Button(IRenderedComponent<Benefits> page, string label) =>
        page.FindAll("button").First(button => (button.GetAttribute("aria-label") ?? button.TextContent.Trim()) == label);

    private static string[] Cards(IRenderedComponent<Benefits> page) =>
        [.. page.FindAll(".soon-card .fold-name .name").Select(name => name.TextContent)];

    private static string[] Rows(IRenderedComponent<Benefits> page) =>
        [.. page.FindAll(".soon-card .soon-benefit-main strong").Select(name => name.TextContent.Trim())];

    [Fact]
    public void It_opens_on_the_next_14_days_with_the_cards_open_soonest_first()
    {
        var page = Open();

        Assert.Equal("true", Button(page, "14 days").GetAttribute("aria-pressed"));
        Assert.Equal("true", Button(page, "By card").GetAttribute("aria-pressed"));
        Assert.Equal(["Dining Card ···2222", "Travel Card ···1111"], Cards(page));
        Assert.Equal(["Cafe credit", "Dining credit", "Hotel credit", "Lounge passes"], Rows(page));
        Assert.Equal("3 to use · 1 used · $115 left", page.Find(".soon-summary").TextContent);
        Assert.Contains("Fee $95", page.Markup);
        Assert.Contains("Sky Miles", page.Markup);
        Assert.DoesNotContain("Rail Points", page.Markup);
    }

    [Fact]
    public void All_shows_every_current_benefit_folded_under_each_person()
    {
        var page = Open();
        Button(page, "All dates").Click();

        Assert.Equal(["Alex", "Blair", "Miles and points expiring"], page.FindAll("h2").Select(heading => heading.TextContent));
        Assert.Equal(3, Cards(page).Length);
        Assert.Empty(Rows(page));

        page.FindAll(".soon-card .fold-head")[0].Click();
        Assert.Equal(["Hotel credit", "Lounge passes", "Airline fee credit · calendar year, Jan–Dec"], Rows(page));

        Button(page, "Show 1 card without recurring benefits").Click();
        Assert.Contains("Plain Card ···4444", Cards(page));
    }

    [Fact]
    public void The_status_filter_hides_benefits_but_keeps_the_totals_whole()
    {
        var page = Open();
        page.Find(".benefit-status button:nth-child(3)").Click();

        Assert.Equal(["Dining credit"], Rows(page));
        Assert.Contains("1 to use · 1 used", page.Find(".soon-card").TextContent);
        Assert.StartsWith("3 to use", page.Find(".soon-summary").TextContent);
    }

    [Fact]
    public void Search_counts_its_matches_covers_miles_and_clears()
    {
        var page = Open();
        page.Find("input[type=search]").Input("alex hotel");
        Assert.Contains("1 benefit on 1 card match.", page.Find("[role=status]").TextContent);
        Assert.Equal(["Hotel credit"], Rows(page));

        page.Find("input[type=search]").Input("sky");
        Assert.Empty(Cards(page));
        Assert.Contains("Sky Miles", page.Markup);

        Button(page, "Clear").Click();
        Assert.Equal(2, Cards(page).Length);
    }

    [Fact]
    public void A_search_with_nothing_in_the_window_points_to_a_longer_window()
    {
        var page = Open();
        page.Find("input[type=search]").Input("streaming");

        Assert.Contains("Try a longer window", page.Find(".empty").TextContent);
        Button(page, "All dates").Click();
        Assert.Equal(["Streaming credit"], Rows(page));
    }

    [Fact]
    public void By_category_uses_the_same_window_and_expands_all()
    {
        var page = Open();
        Button(page, "By category").Click();

        Assert.Equal(["Dining & groceries", "Travel & rides", "Other"], page.FindAll(".benefit-category-tabs button").Select(tab => tab.TextContent));
        Button(page, "Travel & rides").Click();
        Assert.DoesNotContain("Airline fee credit", page.Markup);
        Button(page, "Expand all").Click();
        Assert.Equal(2, page.FindAll(".benefit-option-card").Count);
        Assert.Contains("Not used · Ends", page.Find(".benefit-option-card").TextContent);

        Button(page, "All dates").Click();
        Assert.Contains("Airline fee credit", page.Markup);
    }

    [Fact]
    public void A_benefit_opens_to_its_instructions_and_every_action()
    {
        var page = Open();
        page.FindAll(".soon-benefit-trigger")[0].Click();

        Assert.Contains("How to use it", page.Markup);
        Assert.Contains("This benefit period:", page.Markup);
        Assert.NotNull(Button(page, "Add part"));
        Assert.NotNull(Button(page, "Undo what I marked"));

        Button(page, "Mark used").Click();
        var period = _home.Cards[1].Periods.Single(row => row.BenefitName == "Cafe credit");
        Assert.Equal([$"POST /api/periods/{period.Id}/use"], _home.Sent);
    }

    [Fact]
    public void Choices_and_folded_cards_are_kept_when_coming_back()
    {
        var page = Open();
        page.Find(".soon-card .fold-head").Click();
        Assert.Equal(["Hotel credit", "Lounge passes"], Rows(page));
        Assert.Equal(["Hotel credit", "Lounge passes"], Rows(Open()));

        Button(page, "All dates").Click();
        Assert.Equal("true", Button(Open(), "All dates").GetAttribute("aria-pressed"));
    }

    [Fact]
    public void Chase_524_is_one_line_that_opens_to_each_person()
    {
        var page = Open();
        Assert.Contains("Alex 5 · Blair 2", page.Find(".five24").TextContent);
        Assert.DoesNotContain("Chase-safe from", page.Markup);

        page.Find(".five24 .fold-head").Click();
        Assert.Contains("Chase-safe from", page.Markup);
        Assert.Contains("3 more cards before 5/24", page.Markup);
        Assert.Contains("A caveat.", page.Markup);
    }

    [Fact]
    public void A_household_without_cards_is_told_where_to_add_one()
    {
        _home.Cards.Clear();
        _home.Balances.Clear();

        Assert.Contains("No cards yet", Open().Find(".empty").TextContent);
    }

    [Fact]
    public void Old_links_to_Cards_go_to_Benefits()
    {
        var navigation = _app.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo("cards");
        _app.Render<Cards>();

        Assert.Equal("http://localhost/", navigation.Uri);
    }

    [Fact]
    public void The_bottom_bar_has_six_tabs_and_Benefits_carries_the_count()
    {
        var layout = _app.Render<MainLayout>();
        layout.WaitForElement(".badge");

        Assert.Equal(["Benefits 4", "Value", "Points", "Review", "Sync", "Manage"], layout.FindAll("nav a").Select(link => link.TextContent.Trim()));
    }

    [Fact]
    public void Googles_sign_in_still_lands_on_Manage()
    {
        var navigation = _app.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo("?state=abc&code=def");
        _app.Render<MainLayout>();

        Assert.Equal("http://localhost/manage?state=abc&code=def", navigation.Uri);
    }

    [Fact]
    public void A_card_nobody_owns_yet_asks_whose_it_is_and_one_tap_answers()
    {
        var blair = _home.Persons[1];
        var card = _home.NeedsOwner("Business Platinum", "1002", blair.Id, "Alex already has this card");

        var page = Open();

        var banner = page.Find($"section[aria-label='Needs an owner: Business Platinum']");
        Assert.Contains("needs owner", banner.TextContent);
        var taps = banner.QuerySelectorAll(".owner-picker button").Select(button => button.TextContent.Trim()).ToArray();
        // The guess comes first and is marked; the other person is one tap away too.
        Assert.Equal(["Blair (probably)", "Alex"], taps);
        Assert.Contains("It stays unassigned until you tap.", banner.TextContent);
        Assert.DoesNotContain(_home.Sent, sent => sent.Contains("/owner"));

        banner.QuerySelectorAll(".owner-picker button").First(button => button.TextContent.Contains("Alex")).Click();

        Assert.Equal([$"POST /api/cards/{card.Id}/owner"], _home.Sent);
    }

    [Fact]
    public void Chase_524_says_how_many_cards_wait_for_an_owner()
    {
        _home.NeedsOwner("Business Platinum", "1002");
        _home.NeedsOwnerCount = 1;

        var page = Open();
        page.Find(".five24 .fold-head").Click();

        Assert.Contains("1 card is not counted for anyone until you say whose it is", page.Find(".five24").TextContent);
    }

    [Fact]
    public void An_ownerless_card_is_listed_under_its_own_heading_when_everything_is_shown()
    {
        // The same card is in the owner prompt at the top and in the list below, which keys both by its id.
        _home.NeedsOwner("Business Platinum", "1002", periods: Household.Period("Clear credit", 40, 100m));

        var page = Open();
        Button(page, "All dates").Click();

        Assert.Contains(CardDto.NoOwnerName, page.FindAll("h2").Select(heading => heading.TextContent));
        Assert.Contains("Business Platinum", Cards(page).Single(name => name.StartsWith("Business")));
        Assert.Single(page.FindAll(".owner-picker"));
    }
}
