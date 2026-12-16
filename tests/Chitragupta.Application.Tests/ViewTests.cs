using Chitragupta.Application.Tests.Support;
using Chitragupta.Application.Views;
using Chitragupta.Contracts;
using Chitragupta.Domain;
using static Chitragupta.Application.Tests.Support.FakeFeed;

namespace Chitragupta.Application.Tests;

public class ViewTests
{
    private static CancellationToken Ct => Tracker.Ct;
    private const string Reserve = "chase-sapphire-reserve";
    private const string CombinedDoorDash = Reserve + ":doordash-grocery";

    [Fact]
    public async Task DoorDash_non_restaurant_orders_can_be_marked_used_independently()
    {
        await using var tracker = await Tracker.StartAsync(useBuiltInCatalog: true);
        var owner = await tracker.PersonAsync();
        var card = await tracker.Cards.AddCardAsync(new(owner.Id, Reserve, new DateOnly(2026, 1, 1), null, null, null, null), Ct);

        var rows = await DoorDashRows(tracker, card.Id);
        Assert.Equal([10m, 10m], rows.Select(row => row.Amount));
        Assert.DoesNotContain(rows, row => row.BenefitId == CombinedDoorDash);
        Assert.All(rows, row => Assert.True(row.SingleRedemption));
        await Assert.ThrowsAsync<Chitragupta.Application.RequestRejectedException>(
            () => tracker.Usage.MarkUsedAsync(rows[0].Id, 7m, null, Ct));

        await tracker.Usage.MarkUsedAsync(rows[0].Id, null, null, Ct);

        var updated = await DoorDashRows(tracker, card.Id);
        Assert.Equal(("Used", 0m), (updated[0].Status, updated[0].Remaining));
        Assert.Equal(("Open", 10m), (updated[1].Status, updated[1].Remaining));
        await tracker.Usage.MarkUsedAsync(updated[1].Id, null, null, Ct);
        await tracker.Usage.UndoManualAsync(updated[0].Id, Ct);
        Assert.Equal(["Open", "Used"], (await DoorDashRows(tracker, card.Id)).Select(row => row.Status));
    }

    [Fact]
    public async Task DoorDash_split_preserves_existing_combined_usage_without_counting_both()
    {
        await using var tracker = await Tracker.StartAsync(useBuiltInCatalog: true);
        var owner = await tracker.PersonAsync();
        var card = await tracker.Cards.AddCardAsync(new(owner.Id, Reserve, new DateOnly(2026, 1, 1), null, null, null, null), Ct);
        var start = new DateOnly(2026, 11, 1);
        var combined = (await tracker.Store.GetPeriodsAsync(card.Id, Ct))
            .SingleOrDefault(period => period.BenefitId == CombinedDoorDash && period.Range.Start == start)
            ?? new BenefitPeriod(Guid.NewGuid(), card.Id, CombinedDoorDash,
                new DateRange(start, new DateOnly(2026, 11, 30)), Money.FromDollars(20));
        combined.Use(Money.FromDollars(7), UsageSource.Manual, note: "Recorded before the split");
        await tracker.Store.SavePeriodsAsync([combined], Ct);

        await tracker.Rematcher.RematchCardAsync(card.Id, Ct);

        var row = Assert.Single(await DoorDashRows(tracker, card.Id));
        Assert.Equal((combined.Id, 20m, 7m, 13m), (row.Id, row.Amount, row.Used, row.Remaining));
        var stored = await tracker.Store.FindPeriodAsync(combined.Id, Ct);
        Assert.Equal("Recorded before the split", Assert.Single(stored!.Usage).Note);

        tracker.Clock.Set("2026-12-01 10:00");
        await tracker.Rematcher.RematchCardAsync(card.Id, Ct);

        Assert.Equal([10m, 10m], (await DoorDashRows(tracker, card.Id)).Select(period => period.Amount));
        Assert.Equal(Money.FromDollars(7), (await tracker.Store.FindPeriodAsync(combined.Id, Ct))!.Used);
    }

    private static async Task<PeriodDto[]> DoorDashRows(Tracker tracker, Guid cardId) =>
        (await tracker.Queries.GetSoonAsync(60, Ct)).Single(group => group.Card.Id == cardId).Periods
            .Where(period => period.BenefitId.StartsWith(CombinedDoorDash, StringComparison.Ordinal))
            .OrderBy(period => period.BenefitId)
            .ToArray();

    [Fact]
    public async Task Expiring_soon_lists_unused_and_partly_used_periods_of_both_people_by_end_date()
    {
        await using var tracker = await Tracker.StartAsync("2026-11-25 10:00");
        await tracker.CardAsync(person: "Alex", transactions: Posted("t1", "2026-11-09", 4, "AMEX DINING CREDIT"));
        await tracker.CardAsync(
            person: "Sam", accountId: "acct-2", accountName: "Gold Card (5678)", anniversary: "12-03", openedOn: "2025-12-03");
        var sam = (await tracker.Queries.GetCardsAsync(Ct)).Single(card => card.PersonName == "Sam");
        var samsUber = (await tracker.Store.GetPeriodsAsync(sam.Id, Ct))
            .Single(period => period.BenefitId == TestCatalog.Uber && period.Range.Contains(tracker.Clock.Today));
        await tracker.Usage.MarkUsedAsync(samsUber.Id, null, null, Ct);

        var expiring = await tracker.Queries.GetExpiringSoonAsync(14, Ct);

        // November's monthly credits end in 5 days; Sam's cardmember year ends Dec 2, in 7.
        Assert.Equal(
            [
                ("Alex", "Dining credit", 6m, 5), ("Alex", "Uber Cash", 10m, 5), ("Sam", "Dining credit", 10m, 5),
                ("Sam", "Hotel credit", 100m, 7), ("Sam", "Lounge passes", 0m, 7),
            ],
            expiring
                .OrderBy(period => period.DaysLeft).ThenBy(period => period.PersonName).ThenBy(period => period.BenefitName)
                .Select(period => (period.PersonName, period.BenefitName, period.Remaining, period.DaysLeft)));
        Assert.Equal(expiring.Select(period => period.End).Order(), expiring.Select(period => period.End));
        Assert.Equal("PartlyUsed", expiring.First(period => period.Remaining == 6m).Status);
        Assert.True(expiring.Single(period => period.BenefitName == "Lounge passes").Manual);
    }

    [Fact]
    public async Task Soon_groups_current_benefits_by_card_and_keeps_used_periods_visible()
    {
        await using var tracker = await Tracker.StartAsync("2026-11-25 10:00");
        await tracker.CardAsync(person: "Alex", transactions: Posted("t1", "2026-11-09", 4, "AMEX DINING CREDIT"));
        await tracker.CardAsync(person: "Sam", accountId: "acct-2", accountName: "Gold Card (5678)");
        var sam = (await tracker.Queries.GetCardsAsync(Ct)).Single(card => card.PersonName == "Sam");
        var uber = (await tracker.Store.GetPeriodsAsync(sam.Id, Ct))
            .Single(period => period.BenefitId == TestCatalog.Uber && period.Range.Contains(tracker.Clock.Today));
        await tracker.Usage.MarkUsedAsync(uber.Id, null, null, Ct);

        var groups = await tracker.Queries.GetSoonAsync(7, Ct);

        Assert.Equal(2, groups.Count);
        Assert.Equal(["Alex", "Sam"], groups.Select(group => group.Card.PersonName));
        Assert.All(groups, group => Assert.All(group.Periods, period =>
            Assert.InRange(period.DaysLeft, 0, 7)));
        Assert.Equal("PartlyUsed", groups[0].Periods.Single(period => period.BenefitName == "Dining credit").Status);
        Assert.Equal("Used", groups[1].Periods.Single(period => period.BenefitName == "Uber Cash").Status);
        Assert.Equal(10m, groups[0].Periods.Single(period => period.BenefitName == "Uber Cash").Remaining);
    }

    [Fact]
    public async Task This_period_shows_every_benefit_of_every_open_card_with_used_and_remaining()
    {
        await using var tracker = await Tracker.StartAsync();
        await tracker.CardAsync(transactions: Posted("t1", "2026-11-09", 4, "AMEX DINING CREDIT"));

        var group = Assert.Single(await tracker.Queries.GetThisPeriodAsync(Ct));

        Assert.Equal("Amex Gold", group.Card.ProductName);
        Assert.Equal("Membership Rewards", group.Card.PointsProgram);
        Assert.Equal(
            ["Dining credit", "Uber Cash", "Resy credit", "Hotel credit", "Lounge passes"],
            group.Periods.Select(period => period.BenefitName));
        var dining = group.Periods[0];
        Assert.Equal((10m, 4m, 6m), (dining.Amount, dining.Used, dining.Remaining));
    }

    [Fact]
    public async Task Each_benefit_says_which_clock_its_year_runs_on()
    {
        await using var tracker = await Tracker.StartAsync("2026-11-25 10:00");
        // Opened on the 1st of May, so this cardmember year runs from May to April.
        await tracker.CardAsync(
            product: TestCatalog.Reserve, accountName: "Sapphire Reserve (4820)", anniversary: "05-01", openedOn: "2024-05-01", person: "Sam");
        await tracker.CardAsync(
            product: TestCatalog.Preferred, accountId: "acct-2", accountName: "Sapphire Preferred (1234)", anniversary: "05-06", openedOn: "2025-05-06");
        await tracker.CardAsync(accountId: "acct-3", accountName: "Gold Card (5678)");

        var periods = (await tracker.Queries.GetThisPeriodAsync(Ct)).SelectMany(group => group.Periods).ToArray();

        var travel = Assert.Single(periods, period => period.BenefitId == TestCatalog.Travel);
        Assert.Equal((DateOnly.Parse("2026-05-01"), DateOnly.Parse("2027-04-30")), (travel.Start, travel.End));
        Assert.Equal("cardmember year, May–Apr", travel.Basis);
        // The label is display only: the same period, the same amount, nothing used.
        Assert.Equal((300m, 0m, 300m), (travel.Amount, travel.Used, travel.Remaining));

        var edit = Assert.Single(periods, period => period.BenefitId == TestCatalog.Edit);
        Assert.Equal((DateOnly.Parse("2026-01-01"), DateOnly.Parse("2026-12-31")), (edit.Start, edit.End));
        Assert.Equal("calendar year, Jan–Dec", edit.Basis);

        Assert.Equal("monthly", Assert.Single(periods, period => period.BenefitId == TestCatalog.Dining).Basis);
        // Twice a year is not a clock the screens name, so that title stays as it was.
        Assert.Null(Assert.Single(periods, period => period.BenefitId == TestCatalog.Resy).Basis);
    }

    [Fact]
    public void A_four_year_credit_names_its_years_so_it_does_not_read_as_a_yearly_one()
    {
        var cycle = new DateRange(DateOnly.Parse("2025-03-10"), DateOnly.Parse("2029-03-09"));

        Assert.Equal("every 4 years, Mar 2025–Mar 2029", BenefitBasis.Of(Cadence.Quadrennial, YearBasis.Cardmember, cycle));
        Assert.Null(BenefitBasis.Of(Cadence.Quadrennial, null, cycle));
    }

    [Fact]
    public void A_term_whose_year_is_unknown_gets_no_label()
    {
        var year = new DateRange(DateOnly.Parse("2026-05-01"), DateOnly.Parse("2027-04-30"));

        Assert.Null(BenefitBasis.Of(Cadence.Annual, null, year));
        Assert.Equal("cardmember year, May–Apr", BenefitBasis.Of(Cadence.Annual, YearBasis.Cardmember, year));
        // The months come from the period, so a calendar year that is ever partial says what it covers.
        Assert.Equal(
            "calendar year, Jun–Dec",
            BenefitBasis.Of(Cadence.Annual, YearBasis.Calendar, new DateRange(DateOnly.Parse("2026-06-01"), DateOnly.Parse("2026-12-31"))));
    }

    [Fact]
    public async Task Card_value_compares_what_was_used_this_cardmember_year_with_the_fee()
    {
        await using var tracker = await Tracker.StartAsync();
        await tracker.CardAsync(anniversary: "05-06", transactions:
        [
            Posted("t0", "2026-04-10", 10, "AMEX DINING CREDIT"),   // before this cardmember year
            Posted("t1", "2026-06-09", 10, "AMEX DINING CREDIT"),
            Posted("t2", "2026-07-09", 10, "AMEX DINING CREDIT"),
            Posted("t3", "2026-09-15", 50, "RESY CREDIT"),
        ]);

        var value = Assert.Single(await tracker.Queries.GetCardValueAsync(Ct));

        Assert.Equal((DateOnly.Parse("2026-05-06"), DateOnly.Parse("2027-05-05")), (value.YearStart, value.YearEnd));
        Assert.Equal(70m, value.Used);
        Assert.Equal(325m, value.AnnualFee);
        Assert.Equal(-255m, value.Net);
        Assert.Equal(DateOnly.Parse("2027-05-06"), value.Card.NextFeeDate);
    }

    [Fact]
    public async Task A_card_says_whether_it_has_recurring_benefits_so_the_benefit_views_can_leave_it_out()
    {
        await using var tracker = await Tracker.StartAsync();
        await tracker.CardAsync();
        await tracker.CardAsync(product: TestCatalog.Plain, accountId: "acct-2", accountName: "Freedom Flex (5678)");

        var cards = await tracker.Queries.GetCardsAsync(Ct);
        var period = await tracker.Queries.GetThisPeriodAsync(Ct);
        var value = await tracker.Queries.GetCardValueAsync(Ct);

        (string, bool)[] expected = [("Amex Gold", true), ("Chase Freedom Flex", false)];
        Assert.Equal(expected, cards.OrderBy(card => card.ProductName).Select(card => (card.ProductName, card.HasBenefits)));
        Assert.Equal(expected, period.Select(group => (group.Card.ProductName, group.Card.HasBenefits)));
        Assert.Equal(expected, value.Select(row => (row.Card.ProductName, row.Card.HasBenefits)));
        Assert.Empty(period.Single(group => !group.Card.HasBenefits).Periods);
    }

    [Fact]
    public async Task The_summary_counts_what_needs_attention()
    {
        await using var tracker = await Tracker.StartAsync();
        await tracker.CardAsync(transactions: Posted("t1", "2026-11-18", 31.07m, "AMAZON REFUND"));
        tracker.Feed.Account("chk", "Everyday Checking", "Chase");
        tracker.Feed.Errors.Add(new Feeds.FeedError("con.auth", "Sign in again.", "Citi"));
        tracker.Clock.Advance(TimeSpan.FromHours(1));
        await tracker.SyncAsync();

        var summary = await tracker.Queries.GetSummaryAsync("simplefin", Ct);

        Assert.Equal(new SummaryDto(ExpiringSoon: 2, ReviewItems: 1, NewAccounts: 1, SyncProblems: 1), summary);
    }

    [Fact]
    public async Task An_institution_that_recovers_stops_showing_its_error()
    {
        await using var tracker = await Tracker.StartAsync();
        tracker.Feed.Account("acct-1", "Gold Card (1234)", "Amex");
        tracker.Feed.Errors.Add(new Feeds.FeedError("con.auth", "Sign in again.", "Amex"));
        await tracker.SyncAsync();
        Assert.Equal("Sign in again.", (await tracker.Queries.GetSyncHealthAsync("simplefin", true, null, Ct)).Connections.Single().LastError);

        tracker.Feed.Errors.Clear();
        tracker.Clock.Advance(TimeSpan.FromDays(1));
        await tracker.SyncAsync();

        var amex = (await tracker.Queries.GetSyncHealthAsync("simplefin", true, null, Ct)).Connections.Single();
        Assert.Null(amex.LastError);
        Assert.Equal(tracker.Clock.Now, amex.LastOkAt);
    }
}
