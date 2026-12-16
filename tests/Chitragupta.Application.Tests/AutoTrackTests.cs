using Chitragupta.Application.Tests.Support;
using Chitragupta.Application.Views;
using Chitragupta.Contracts;
using Chitragupta.Domain;
using static Chitragupta.Application.Tests.Support.FakeFeed;

namespace Chitragupta.Application.Tests;

/// <summary>
/// A new feed account that is a recognised card becomes a tracked card at once, with no owner until a
/// person says and an opening date that is an estimate until a person sets or confirms it.
/// </summary>
public class AutoTrackTests
{
    private static CancellationToken Ct => Tracker.Ct;

    private static DateOnly D(string date) => DateOnly.Parse(date);

    private static Task<Tracker> StartAsync(string now = "2026-11-25 10:00") => Tracker.StartAsync(now, autoTrack: true);

    private static async Task<Card> OnlyCardAsync(Tracker tracker) => Assert.Single(await tracker.Store.GetCardsAsync(Ct));

    [Fact]
    public async Task A_recognised_account_becomes_a_card_and_its_stored_credits_count_at_once()
    {
        await using var tracker = await StartAsync();
        tracker.Feed.Account("acct-1", "Gold Card (1234)", "Amex",
            Posted("t0", "2026-11-03", -42, "COFFEE SHOP"),
            Posted("t1", "2026-11-10", 10, "AMEX DINING CREDIT"));

        await tracker.SyncAsync();

        var card = await OnlyCardAsync(tracker);
        Assert.Equal(TestCatalog.Gold, card.CurrentProductId);
        Assert.Equal("1234", card.LastFour);
        var account = Assert.Single(await tracker.Store.GetFeedAccountsAsync(Ct));
        Assert.Equal((FeedAccountStatus.Mapped, card.Id), (account.Status, account.CardId));
        Assert.Empty(await tracker.Cards.GetNewAccountsAsync(Ct));

        var november = await tracker.PeriodAsync(TestCatalog.Dining, "2026-11-10");
        Assert.Equal(Money.FromDollars(10), november.Used);
        Assert.Equal(UsageSource.Automatic, Assert.Single(november.Usage).Source);
    }

    [Fact]
    public async Task An_account_that_is_not_a_recognised_card_stays_in_the_queue()
    {
        await using var tracker = await StartAsync();
        tracker.Feed.Account("chk", "Everyday Checking (1111)", "Chase", Posted("t1", "2026-11-10", 2500, "PAYROLL"));
        tracker.Feed.Account("sav", "Savings (2222)", "Chase", Posted("t2", "2026-11-11", 5, "INTEREST"));
        // Looks like a card, but names no product the catalog knows.
        tracker.Feed.Account("visa", "Rewards Visa (4444)", "Chase", Posted("t3", "2026-11-12", -9, "LUNCH"));

        await tracker.SyncAsync();

        Assert.Empty(await tracker.Store.GetCardsAsync(Ct));
        var waiting = await tracker.Cards.GetNewAccountsAsync(Ct);
        Assert.Equal(3, waiting.Count);
        Assert.Equal(["Rewards Visa (4444)"], waiting.Where(account => account.LooksLikeCard).Select(account => account.Name));
        Assert.All(waiting, account => Assert.Null(account.SuggestedProductId));
    }

    [Fact]
    public async Task The_setting_can_turn_it_off_and_every_account_waits_as_before()
    {
        await using var tracker = await Tracker.StartAsync(autoTrack: false);
        tracker.Feed.Account("acct-1", "Gold Card (1234)", "Amex", Posted("t1", "2026-11-10", 10, "AMEX DINING CREDIT"));

        await tracker.SyncAsync();

        Assert.Empty(await tracker.Store.GetCardsAsync(Ct));
        Assert.Equal(TestCatalog.Gold, Assert.Single(await tracker.Cards.GetNewAccountsAsync(Ct)).SuggestedProductId);
    }

    [Fact]
    public async Task The_card_has_no_owner_and_says_so_until_a_person_picks_one()
    {
        await using var tracker = await StartAsync();
        var alex = await tracker.PersonAsync("Alex");
        await tracker.PersonAsync("Blair");
        tracker.Feed.Account("acct-1", "Gold Card (1234)", "Amex", Posted("t1", "2026-11-10", 10, "AMEX DINING CREDIT"));
        await tracker.SyncAsync();
        var card = await OnlyCardAsync(tracker);

        // Nothing guesses an owner, with two people in the household or one.
        Assert.Null(card.PersonId);
        var shown = Assert.Single(await tracker.Queries.GetCardsAsync(Ct));
        Assert.Equal((true, null, CardDto.NoOwnerName), (shown.NeedsOwner, shown.PersonId, shown.PersonName));
        var onBenefits = Assert.Single(await tracker.Queries.GetThisPeriodAsync(Ct));
        Assert.Equal(card.Id, onBenefits.Card.Id);
        Assert.NotEmpty(onBenefits.Periods);
        Assert.Equal(CardDto.NoOwnerName, onBenefits.Periods[0].PersonName);

        await Assert.ThrowsAsync<NotFoundException>(() => tracker.Cards.AssignOwnerAsync(card.Id, Guid.NewGuid(), Ct));
        Assert.True((await OnlyCardAsync(tracker)).NeedsOwner);

        await tracker.Cards.AssignOwnerAsync(card.Id, alex.Id, Ct);

        var owned = Assert.Single(await tracker.Queries.GetCardsAsync(Ct));
        Assert.Equal((false, alex.Id, "Alex"), (owned.NeedsOwner, owned.PersonId, owned.PersonName));
        // The tap does not disturb what was counted.
        Assert.Equal(Money.FromDollars(10), (await tracker.PeriodAsync(TestCatalog.Dining, "2026-11-10")).Used);
    }

    [Fact]
    public async Task A_card_without_an_owner_is_left_out_of_5_24_and_the_report_says_how_many()
    {
        await using var tracker = await StartAsync();
        var alex = await tracker.PersonAsync("Alex");
        tracker.Feed.Account("acct-1", "Sapphire Preferred (8469)", "Chase", Posted("t1", "2026-11-03", -12, "LUNCH"));
        await tracker.SyncAsync();
        var card = await OnlyCardAsync(tracker);
        var five24 = tracker.Get<FiveTwentyFourQuery>();

        var before = await five24.GetAsync(Ct);

        Assert.Equal(1, before.NeedsOwnerCount);
        Assert.Equal(0, Assert.Single(before.People).Count);

        await tracker.Cards.AssignOwnerAsync(card.Id, alex.Id, Ct);
        var after = await five24.GetAsync(Ct);

        Assert.Equal(0, after.NeedsOwnerCount);
        var counted = Assert.Single(Assert.Single(after.People).Counting);
        // Counted from its estimated date, and flagged so nobody takes that date for the real one.
        Assert.Equal((D("2026-11-03"), true), (counted.OpenedOn, counted.ApproxOpenDate));
    }

    [Fact]
    public async Task A_guess_at_the_owner_is_offered_but_never_applied()
    {
        await using var tracker = await StartAsync();
        var alex = await tracker.PersonAsync("Alex");
        var blair = await tracker.PersonAsync("Blair");
        // Alex already holds a Gold; the account that turns up has other digits, so it is a second card.
        await tracker.Cards.AddCardAsync(new AddCardRequest(alex.Id, TestCatalog.Gold, D("2024-05-06"), null, null, "1234", null), Ct);
        tracker.Feed.Account("acct-9", "Gold Card (9999)", "Amex", Posted("t1", "2026-11-10", 10, "AMEX DINING CREDIT"));

        await tracker.SyncAsync();

        var cards = await tracker.Queries.GetCardsAsync(Ct);
        Assert.Equal(2, cards.Count);
        var found = Assert.Single(cards, card => card.LastFour == "9999");
        Assert.Equal((true, blair.Id), (found.NeedsOwner, found.SuggestedOwnerId));
        Assert.Contains("Alex already has this card", found.SuggestedOwnerReason);
        Assert.Null(Assert.Single(await tracker.Store.GetCardsAsync(Ct), card => card.LastFour == "9999").PersonId);
        // The one that already has an owner is offered no guess.
        Assert.Null(cards.Single(card => card.LastFour == "1234").SuggestedOwnerId);
    }

    [Fact]
    public async Task No_guess_is_made_when_nobody_holds_the_product_or_both_do()
    {
        await using var tracker = await StartAsync();
        var alex = await tracker.PersonAsync("Alex");
        var blair = await tracker.PersonAsync("Blair");
        tracker.Feed.Account("acct-1", "Gold Card (1111)", "Amex", Posted("t1", "2026-11-10", 1, "A"));
        await tracker.SyncAsync();
        Assert.Null(Assert.Single(await tracker.Queries.GetCardsAsync(Ct)).SuggestedOwnerId);

        await tracker.Cards.AssignOwnerAsync((await OnlyCardAsync(tracker)).Id, alex.Id, Ct);
        await tracker.Cards.AddCardAsync(new AddCardRequest(blair.Id, TestCatalog.Gold, D("2024-05-06"), null, null, "2222", null), Ct);
        tracker.Feed.Account("acct-3", "Gold Card (3333)", "Amex", Posted("t3", "2026-11-11", 1, "B"));
        await tracker.SyncAsync();

        Assert.Null(Assert.Single(await tracker.Queries.GetCardsAsync(Ct), card => card.LastFour == "3333").SuggestedOwnerId);
    }

    [Fact]
    public async Task The_opening_date_defaults_to_the_first_transaction_posted_or_made_and_is_marked_an_estimate()
    {
        await using var tracker = await StartAsync();
        tracker.Feed.Account("acct-1", "Gold Card (1234)", "Amex",
            Posted("t1", "2026-11-10", 10, "AMEX DINING CREDIT"),
            // A pending charge was made earlier than anything has posted.
            Pending("p1", "2026-11-02", -30, "HOTEL"));

        await tracker.SyncAsync();

        var card = await OnlyCardAsync(tracker);
        Assert.Equal((D("2026-11-02"), true), (card.OpenedOn, card.OpenedOnEstimated));
        Assert.Equal(new Anniversary(11, 2), card.Anniversary);
        var shown = Assert.Single(await tracker.Queries.GetCardsAsync(Ct));
        Assert.Equal((D("2026-11-02"), true), (shown.OpenedOn, shown.OpenedOnEstimated));
        Assert.Equal(1, (await tracker.Queries.GetSummaryAsync("simplefin", Ct)).NewCards);
    }

    [Fact]
    public async Task A_person_can_replace_the_estimate_or_confirm_it_and_either_ends_the_note()
    {
        await using var tracker = await StartAsync();
        tracker.Feed.Account("acct-1", "Gold Card (1234)", "Amex", Posted("t1", "2026-11-10", 10, "AMEX DINING CREDIT"));
        await tracker.SyncAsync();
        var card = await OnlyCardAsync(tracker);

        await tracker.Cards.SetOpenedOnAsync(card.Id, D("2024-05-06"), Ct);

        var set = await OnlyCardAsync(tracker);
        Assert.Equal((D("2024-05-06"), false), (set.OpenedOn, set.OpenedOnEstimated));
        // The anniversary was only following the estimate, so it follows the real date.
        Assert.Equal(new Anniversary(5, 6), set.Anniversary);
        Assert.Equal(D("2024-05-06"), set.Products[0].From);
        Assert.Equal(Money.FromDollars(10), (await tracker.PeriodAsync(TestCatalog.Dining, "2026-11-10")).Used);

        // Older history no longer moves a date a person gave.
        tracker.Feed.Account("acct-1", "Gold Card (1234)", "Amex",
            Posted("t1", "2026-11-10", 10, "AMEX DINING CREDIT"), Posted("t0", "2026-01-05", -5, "OLDER"));
        await tracker.SyncAsync();
        Assert.Equal(D("2024-05-06"), (await OnlyCardAsync(tracker)).OpenedOn);
    }

    [Fact]
    public async Task Confirming_keeps_the_date_and_ends_the_estimate_for_good()
    {
        await using var tracker = await StartAsync();
        tracker.Feed.Account("acct-1", "Gold Card (1234)", "Amex", Posted("t1", "2026-11-10", 10, "AMEX DINING CREDIT"));
        await tracker.SyncAsync();
        var card = await OnlyCardAsync(tracker);

        await tracker.Cards.ConfirmOpenedOnAsync(card.Id, Ct);
        tracker.Feed.Account("acct-1", "Gold Card (1234)", "Amex",
            Posted("t1", "2026-11-10", 10, "AMEX DINING CREDIT"), Posted("t0", "2026-10-01", -5, "OLDER"));
        await tracker.SyncAsync();

        var confirmed = await OnlyCardAsync(tracker);
        Assert.Equal((D("2026-11-10"), false), (confirmed.OpenedOn, confirmed.OpenedOnEstimated));
        // It still needs an owner, so it is still counted among the new cards, but no longer for its date.
        Assert.Equal(1, (await tracker.Queries.GetSummaryAsync("simplefin", Ct)).NewCards);
    }

    [Fact]
    public async Task A_date_that_is_still_an_estimate_follows_older_history_as_it_arrives()
    {
        await using var tracker = await StartAsync();
        tracker.Feed.Account("acct-1", "Gold Card (1234)", "Amex", Posted("t1", "2026-11-10", 10, "AMEX DINING CREDIT"));
        await tracker.SyncAsync();
        Assert.Equal(D("2026-11-10"), (await OnlyCardAsync(tracker)).OpenedOn);

        tracker.Feed.Account("acct-1", "Gold Card (1234)", "Amex",
            Posted("t1", "2026-11-10", 10, "AMEX DINING CREDIT"), Posted("t0", "2026-11-02", -5, "EARLIER"));
        await tracker.SyncAsync();

        var card = await OnlyCardAsync(tracker);
        Assert.Equal((D("2026-11-02"), new Anniversary(11, 2), true), (card.OpenedOn, card.Anniversary, card.OpenedOnEstimated));
    }

    [Fact]
    public async Task A_csv_export_that_reaches_further_back_moves_an_estimated_date_and_counts_the_older_credit()
    {
        await using var tracker = await StartAsync();
        tracker.Feed.Account("acct-1", "Gold Card (1234)", "Amex", Posted("t1", "2026-11-09", 10, "AMEX DINING CREDIT"));
        await tracker.SyncAsync();
        var card = await OnlyCardAsync(tracker);

        await tracker.Statements.ImportAsync(
            card.Id,
            """
            Date,Description,Amount
            09/08/2026,AMEX Dining Credit,-10.00
            09/01/2026,RESTAURANT,54.20
            """,
            Ct);

        var revised = await OnlyCardAsync(tracker);
        Assert.Equal((D("2026-09-01"), true), (revised.OpenedOn, revised.OpenedOnEstimated));
        Assert.Equal(Money.FromDollars(10), (await tracker.PeriodAsync(TestCatalog.Dining, "2026-09-08")).Used);
    }

    [Fact]
    public async Task The_annual_fee_charge_still_decides_the_anniversary_and_the_first_transaction_decides_the_opening_date()
    {
        await using var tracker = await StartAsync();
        tracker.Feed.Account("acct-1", "Gold Card (1234)", "Amex",
            Posted("t0", "2026-09-20", -15, "GROCERY"),
            Posted("t1", "2026-10-03", -325, "ANNUAL MEMBERSHIP FEE"));

        await tracker.SyncAsync();

        var card = await OnlyCardAsync(tracker);
        Assert.Equal((D("2026-09-20"), new Anniversary(10, 3), true), (card.OpenedOn, card.Anniversary, card.OpenedOnEstimated));

        // Older history moves the estimated opening date; the fee keeps the cardmember year where it is.
        tracker.Feed.Account("acct-1", "Gold Card (1234)", "Amex",
            Posted("t00", "2026-09-01", -2, "OLDER"), Posted("t0", "2026-09-20", -15, "GROCERY"),
            Posted("t1", "2026-10-03", -325, "ANNUAL MEMBERSHIP FEE"));
        await tracker.SyncAsync();
        var later = await OnlyCardAsync(tracker);
        Assert.Equal((D("2026-09-01"), new Anniversary(10, 3)), (later.OpenedOn, later.Anniversary));
    }

    [Fact]
    public async Task A_fee_that_shows_up_later_replaces_an_anniversary_taken_from_the_estimated_date()
    {
        await using var tracker = await StartAsync();
        tracker.Feed.Account("acct-1", "Gold Card (1234)", "Amex", Posted("t0", "2026-10-20", -15, "GROCERY"));
        await tracker.SyncAsync();
        Assert.Equal(new Anniversary(10, 20), (await OnlyCardAsync(tracker)).Anniversary);

        tracker.Feed.Account("acct-1", "Gold Card (1234)", "Amex",
            Posted("t0", "2026-10-20", -15, "GROCERY"), Posted("t1", "2026-11-14", -325, "ANNUAL MEMBERSHIP FEE"));
        await tracker.SyncAsync();

        Assert.Equal(new Anniversary(11, 14), (await OnlyCardAsync(tracker)).Anniversary);
    }

    [Fact]
    public async Task An_account_with_nothing_in_it_yet_is_a_card_found_today()
    {
        await using var tracker = await StartAsync();
        tracker.Feed.Account("acct-1", "Gold Card (1234)", "Amex");

        await tracker.SyncAsync();

        var card = await OnlyCardAsync(tracker);
        Assert.Equal((D("2026-11-25"), true), (card.OpenedOn, card.OpenedOnEstimated));
    }

    [Fact]
    public async Task Syncing_again_neither_adds_a_card_nor_undoes_what_a_person_said()
    {
        await using var tracker = await StartAsync();
        var alex = await tracker.PersonAsync("Alex");
        tracker.Feed.Account("acct-1", "Gold Card (1234)", "Amex", Posted("t1", "2026-11-10", 10, "AMEX DINING CREDIT"));
        await tracker.SyncAsync();
        var first = await OnlyCardAsync(tracker);
        await tracker.Cards.AssignOwnerAsync(first.Id, alex.Id, Ct);
        await tracker.Cards.SetOpenedOnAsync(first.Id, D("2025-01-15"), Ct);

        for (var run = 0; run < 3; run++)
        {
            tracker.Clock.Advance(TimeSpan.FromHours(3));
            await tracker.SyncAsync();
        }

        var card = await OnlyCardAsync(tracker);
        Assert.Equal((first.Id, alex.Id, D("2025-01-15"), false), (card.Id, card.PersonId, card.OpenedOn, card.OpenedOnEstimated));
        Assert.Single(await tracker.Store.GetFeedAccountsAsync(Ct));
        Assert.Equal(Money.FromDollars(10), (await tracker.PeriodAsync(TestCatalog.Dining, "2026-11-10")).Used);
    }

    [Fact]
    public async Task A_dismissed_account_is_never_brought_back_even_when_it_later_looks_like_a_card()
    {
        await using var tracker = await StartAsync();
        tracker.Feed.Account("acct-1", "Everyday Checking", "Amex", Posted("t1", "2026-11-10", 10, "PAYROLL"));
        await tracker.SyncAsync();
        var account = Assert.Single(await tracker.Store.GetFeedAccountsAsync(Ct));
        await tracker.Cards.DismissAsync([account.Id], Ct);

        // The feed now calls the same account by a card's name.
        tracker.Feed.Account("acct-1", "Gold Card (1234)", "Amex", Posted("t1", "2026-11-10", 10, "AMEX DINING CREDIT"));
        await tracker.SyncAsync();
        await tracker.SyncAsync();

        Assert.Empty(await tracker.Store.GetCardsAsync(Ct));
        var after = Assert.Single(await tracker.Store.GetFeedAccountsAsync(Ct));
        Assert.Equal(FeedAccountStatus.Dismissed, after.Status);
        Assert.Empty(await tracker.Store.GetTransactionsAsync(after.Id, Ct));
        Assert.Empty(await tracker.Cards.GetNewAccountsAsync(Ct));
    }

    [Fact]
    public async Task A_card_a_person_removed_is_not_made_again_by_the_next_sync()
    {
        await using var tracker = await StartAsync();
        tracker.Feed.Account("acct-1", "Gold Card (1234)", "Amex", Posted("t1", "2026-11-10", 10, "AMEX DINING CREDIT"));
        await tracker.SyncAsync();

        await tracker.Cards.RemoveAsync((await OnlyCardAsync(tracker)).Id, Ct);
        await tracker.SyncAsync();
        await tracker.SyncAsync();

        Assert.Empty(await tracker.Store.GetCardsAsync(Ct));
        Assert.Equal(TestCatalog.Gold, Assert.Single(await tracker.Cards.GetNewAccountsAsync(Ct)).SuggestedProductId);
    }

    [Fact]
    public async Task An_account_that_can_only_be_a_card_already_held_is_linked_to_it_and_no_new_card_is_made()
    {
        await using var tracker = await StartAsync();
        var alex = await tracker.PersonAsync("Alex");
        var held = await tracker.Cards.AddCardAsync(new AddCardRequest(alex.Id, TestCatalog.Gold, D("2024-05-06"), null, null, null, null), Ct);
        tracker.Feed.Account("acct-1", "Gold Card (1234)", "Amex", Posted("t1", "2026-11-10", 10, "AMEX DINING CREDIT"));

        await tracker.SyncAsync();

        var card = await OnlyCardAsync(tracker);
        Assert.Equal((held.Id, alex.Id, "1234", D("2024-05-06"), false), (card.Id, card.PersonId, card.LastFour, card.OpenedOn, card.OpenedOnEstimated));
        Assert.Equal(card.Id, Assert.Single(await tracker.Store.GetFeedAccountsAsync(Ct)).CardId);
        Assert.Equal(Money.FromDollars(10), (await tracker.PeriodAsync(TestCatalog.Dining, "2026-11-10")).Used);
    }

    [Fact]
    public async Task An_account_that_could_be_either_of_two_cards_waits_for_a_person_instead_of_making_a_third()
    {
        await using var tracker = await StartAsync();
        var alex = await tracker.PersonAsync("Alex");
        var blair = await tracker.PersonAsync("Blair");
        await tracker.Cards.AddCardAsync(new AddCardRequest(alex.Id, TestCatalog.Gold, D("2024-05-06"), null, null, null, null), Ct);
        await tracker.Cards.AddCardAsync(new AddCardRequest(blair.Id, TestCatalog.Gold, D("2024-06-07"), null, null, null, null), Ct);
        tracker.Feed.Account("acct-1", "Gold Card (1234)", "Amex", Posted("t1", "2026-11-10", 10, "AMEX DINING CREDIT"));

        await tracker.SyncAsync();

        Assert.Equal(2, (await tracker.Store.GetCardsAsync(Ct)).Count);
        Assert.Equal(2, Assert.Single(await tracker.Cards.GetNewAccountsAsync(Ct)).SuggestedCardIds.Count);
    }

    [Fact]
    public async Task Two_new_accounts_of_one_product_are_two_cards_as_when_both_people_hold_one()
    {
        await using var tracker = await StartAsync();
        tracker.Feed.Account("acct-1", "Gold Card (1111)", "Amex", Posted("t1", "2026-11-10", 10, "AMEX DINING CREDIT"));
        tracker.Feed.Account("acct-2", "Gold Card (2222)", "Amex", Posted("t2", "2026-11-11", 10, "AMEX DINING CREDIT"));

        await tracker.SyncAsync();

        var cards = await tracker.Store.GetCardsAsync(Ct);
        Assert.Equal(["1111", "2222"], cards.Select(card => card.LastFour).Order());
        Assert.All(cards, card => Assert.True(card.NeedsOwner));
        Assert.Empty(await tracker.Cards.GetNewAccountsAsync(Ct));
    }

    [Fact]
    public async Task A_csv_import_still_maps_to_the_card_it_was_made_for_and_makes_no_card_of_its_own()
    {
        await using var tracker = await StartAsync();
        var alex = await tracker.PersonAsync("Alex");
        var held = await tracker.Cards.AddCardAsync(new AddCardRequest(alex.Id, TestCatalog.Gold, D("2024-05-06"), null, null, null, null), Ct);

        await tracker.Statements.ImportAsync(held.Id, "Date,Description,Amount\n11/09/2026,AMEX Dining Credit,-10.00\n", Ct);

        Assert.Equal(held.Id, (await OnlyCardAsync(tracker)).Id);
        var account = Assert.Single(await tracker.Store.GetFeedAccountsAsync(Ct));
        Assert.Equal((FeedAccountStatus.Mapped, held.Id), (account.Status, account.CardId));
    }

    [Fact]
    public async Task The_manual_confirm_flow_still_works_for_an_account_left_in_the_queue()
    {
        await using var tracker = await StartAsync();
        tracker.Feed.Account("acct-1", "Gold Card (1234)", "Amex", Posted("t1", "2026-11-10", 10, "AMEX DINING CREDIT"));
        await tracker.SyncAsync();
        // A person put the account back (as after removing a card) and decides it by hand.
        await tracker.Cards.RemoveAsync((await OnlyCardAsync(tracker)).Id, Ct);
        var alex = await tracker.PersonAsync("Alex");
        var account = Assert.Single(await tracker.Store.GetFeedAccountsAsync(Ct));

        var card = await tracker.Cards.ConfirmCardAsync(account.Id, new ConfirmCardRequest(alex.Id, TestCatalog.Gold, 5, 6, null, null), Ct);

        // What a person enters is theirs: an owner, and no estimate. Without a date, the old two-year default stands.
        Assert.Equal((alex.Id, false, D("2024-05-06")), (card.PersonId, card.OpenedOnEstimated, card.OpenedOn));
        Assert.Equal(Money.FromDollars(10), (await tracker.PeriodAsync(TestCatalog.Dining, "2026-11-10")).Used);
    }

    [Fact]
    public async Task The_amex_business_platinum_in_the_feed_is_tracked_with_its_credits_and_asks_whose_it_is()
    {
        await using var tracker = await Tracker.StartAsync("2026-12-16 10:00", useBuiltInCatalog: true, autoTrack: true);
        await tracker.PersonAsync("Vivek");
        var sukanya = await tracker.PersonAsync("Sukanya");
        tracker.Feed.Account("amex-bp", "Business Platinum Card (1002)", "American Express",
            Posted("t0", "2026-11-04", -88.12m, "AMAZON MARKETPLACE"),
            Posted("t1", "2026-11-20", -895, "ANNUAL MEMBERSHIP FEE"),
            Posted("t2", "2026-12-10", 120, "CLEAR PLUS CREDIT"));
        tracker.Feed.Account("chk", "TOTAL CHECKING (7978)", "Chase Bank", Posted("c1", "2026-12-01", 3000, "PAYROLL"));

        await tracker.SyncAsync();

        var card = await OnlyCardAsync(tracker);
        Assert.Equal("amex-business-platinum", card.CurrentProductId);
        Assert.Equal("1002", card.LastFour);
        Assert.Null(card.PersonId);
        Assert.Equal((D("2026-11-04"), new Anniversary(11, 20), true), (card.OpenedOn, card.Anniversary, card.OpenedOnEstimated));
        var clear = await tracker.PeriodAsync("amex-business-platinum:clear-plus-credit", "2026-12-10");
        Assert.Equal(Money.FromDollars(120), clear.Used);

        // The checking account waits, as before.
        Assert.Equal(["TOTAL CHECKING (7978)"], (await tracker.Cards.GetNewAccountsAsync(Ct)).Select(account => account.Name));

        // The notice has what it needs: the card, no owner, the estimate, a picker and the badge count.
        var shown = Assert.Single(await tracker.Queries.GetCardsAsync(Ct));
        Assert.Equal((true, true, CardDto.NoOwnerName), (shown.NeedsOwner, shown.OpenedOnEstimated, shown.PersonName));
        Assert.Equal(1, (await tracker.Queries.GetSummaryAsync("simplefin", Ct)).NewCards);

        await tracker.Cards.AssignOwnerAsync(card.Id, sukanya.Id, Ct);
        await tracker.Cards.SetOpenedOnAsync(card.Id, D("2023-02-17"), Ct);

        var settled = Assert.Single(await tracker.Queries.GetCardsAsync(Ct));
        Assert.Equal(("Sukanya", false, D("2023-02-17")), (settled.PersonName, settled.OpenedOnEstimated, settled.OpenedOn));
        // The anniversary came from the fee charge, so entering the date leaves it there.
        Assert.Equal((11, 20), (settled.AnniversaryMonth, settled.AnniversaryDay));
        Assert.Equal(0, (await tracker.Queries.GetSummaryAsync("simplefin", Ct)).NewCards);
    }
}
