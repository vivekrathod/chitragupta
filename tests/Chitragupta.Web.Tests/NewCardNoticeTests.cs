using Bunit;
using Chitragupta.Contracts;
using Chitragupta.Web.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Chitragupta.Web.Tests;

public sealed class NewCardNoticeTests : IDisposable
{
    private readonly BunitContext _app = new();
    private readonly Household _home = Household.Sample();
    private int _changes;

    public NewCardNoticeTests()
    {
        _app.Services.AddSingleton(new HttpClient(_home) { BaseAddress = new Uri("http://localhost/") });
        _app.Services.AddSingleton<TrackerClient>();
    }

    public void Dispose() => _app.Dispose();

    private IRenderedComponent<NewCardNotice> Show(CardDto card) => _app.Render<NewCardNotice>(parameters => parameters
        .Add(notice => notice.Card, card)
        .Add(notice => notice.People, _home.Persons)
        .Add(notice => notice.OnChanged, () => _changes++));

    [Fact]
    public void It_says_what_was_found_that_it_is_tracked_and_asks_the_two_questions()
    {
        var card = _home.NeedsOwner("Amex Business Platinum", "1002");

        var notice = Show(card);

        Assert.Contains("New card found: Amex Business Platinum (1002)", notice.Markup);
        Assert.Contains("tracked automatically", notice.Markup);
        Assert.Contains("Whose card is it?", notice.Markup);
        Assert.Contains("Opened date estimated from the first transaction on Feb 20, 2026. Change?", notice.Find(".estimate").TextContent);
        Assert.Equal(["Alex", "Blair"], notice.FindAll(".owner-picker button").Select(button => button.TextContent.Trim()));
    }

    [Fact]
    public void Tapping_a_person_names_the_owner_and_tells_the_page_to_reload()
    {
        var card = _home.NeedsOwner("Amex Business Platinum", "1002");
        var notice = Show(card);

        notice.FindAll(".owner-picker button")[1].Click();

        Assert.Equal([$"POST /api/cards/{card.Id}/owner"], _home.Sent);
        Assert.Equal(1, _changes);
    }

    [Fact]
    public void The_estimated_date_can_be_changed_or_confirmed()
    {
        var card = _home.NeedsOwner("Amex Business Platinum", "1002");
        var notice = Show(card);
        Assert.True(notice.Find("button.primary").HasAttribute("disabled"));

        notice.Find("input[type=date]").Change("2023-02-17");
        notice.Find("button.primary").Click();
        notice.FindAll("button").First(button => button.TextContent == "That date is right").Click();

        Assert.Equal([$"POST /api/cards/{card.Id}/opened-on", $"POST /api/cards/{card.Id}/confirm-opened"], _home.Sent);
    }

    [Fact]
    public void A_card_with_an_owner_and_a_confirmed_date_shows_nothing_to_answer()
    {
        var card = _home.NeedsOwner("Amex Business Platinum", "1002", estimated: false) with
        {
            NeedsOwner = false, PersonId = Guid.NewGuid(), PersonName = "Blair",
        };

        var notice = Show(card);

        Assert.Contains("Owner: Blair", notice.Markup);
        Assert.Empty(notice.FindAll(".owner-picker"));
        Assert.Empty(notice.FindAll(".estimate"));
    }
}
