using Chitragupta.Application.Review;
using Chitragupta.Application.Tests.Support;
using Chitragupta.Contracts;
using Chitragupta.Domain;
using static Chitragupta.Application.Tests.Support.FakeFeed;

namespace Chitragupta.Application.Tests;

public class ReviewBulkTests
{
    private static CancellationToken Ct => Tracker.Ct;

    [Theory]
    [InlineData("AMAZON MKTPLACE PMTS     Amzn.com/billWA ", "AMAZON MKTPLACE")]
    [InlineData("ALASKA AIR  0272167062714SEATTLE      WA ", "ALASKA AIR")]
    [InlineData("UNITED      0162136836586", "UNITED")]
    [InlineData("BESTBUY807328845240      888-BESTBUY  MN ", "BESTBUY")]
    [InlineData("AMERICAN0012395327131 United States AZ", "AMERICAN")]
    [InlineData("SQ *BLUE BOTTLE COFFEE", "BLUE BOTTLE")]
    [InlineData("Amazon refund", "AMAZON REFUND")]
    [InlineData("12345", "12345")]
    public void A_description_comes_down_to_its_merchant(string description, string key) =>
        Assert.Equal(key, MerchantKey.Of(description));

    [Fact]
    public void Ticket_refunds_are_remembered_by_their_airline_code_and_shops_by_name()
    {
        Assert.Equal("UNITED 016", MerchantKey.KeywordFor("UNITED", ["UNITED      0162136836586", "UNITED 0162136836591"]));
        Assert.Equal("AMERICAN001", MerchantKey.KeywordFor("AMERICAN", ["AMERICAN0012395327131 United States AZ", "AMERICAN0012395327134 X"]));
        Assert.Equal("ALASKA AIR 027", MerchantKey.KeywordFor("ALASKA AIR", ["ALASKA AIR  0272167062714SEATTLE  WA", "ALASKA AIR 0272167063606SEATTLE WA"]));
        Assert.Equal("AMAZON MKTPLACE", MerchantKey.KeywordFor("AMAZON MKTPLACE", ["AMAZON MKTPLACE PMTS A", "AMAZON MKTPLACE PMTS B"]));
        // One line alone says nothing about which digits are the merchant's.
        Assert.Equal("UNITED", MerchantKey.KeywordFor("UNITED", ["UNITED 0162136836586"]));
        Assert.Equal("UNITED", MerchantKey.KeywordFor("UNITED", ["UNITED 0162136836586", "UNITED 0172136836586"]));
    }

    [Fact]
    public async Task The_queue_is_grouped_by_merchant_and_only_credits_that_matched_nothing_are_offered_together()
    {
        await using var tracker = await HouseholdAsync();

        var queue = await tracker.Review.GetGroupedQueueAsync(Ct);

        Assert.Equal(["AMAZON MKTPLACE", "ALASKA AIR", "MARRIOTT HOTEL"], queue.Groups.Select(group => group.Key));
        var amazon = queue.Groups[0];
        Assert.Equal((3, 3, 43.50m), (amazon.Count, amazon.UnmatchedCount, amazon.Total));
        Assert.Equal(2, amazon.Items.Select(item => item.CardId).Distinct().Count());
        Assert.Equal("AMAZON MKTPLACE", amazon.Keyword);
        Assert.Equal("ALASKA AIR 027", queue.Groups[1].Keyword);

        // The hotel credit under the rule's cap waits for a confirmation, and is never part of a sweep.
        var hotel = queue.Groups[2];
        Assert.Equal((2, 1), (hotel.Count, hotel.UnmatchedCount));
        Assert.Contains(hotel.Items, item => item.Reason == "Suggested");
        Assert.Null(hotel.Keyword);
        Assert.Contains("HOTEL", hotel.KeywordNote);

        Assert.Equal((6, 43.50m + 233.98m + 400m), (queue.UnmatchedCount, queue.UnmatchedTotal));
        Assert.Null(queue.LastDismissal);
    }

    [Fact]
    public async Task Dismissing_every_unmatched_credit_leaves_the_suggestion_and_the_usage_and_learns_each_merchant_once()
    {
        await using var tracker = await HouseholdAsync();
        var usage = await UsageAsync(tracker);
        var queue = await tracker.Review.GetGroupedQueueAsync(Ct);
        var groups = queue.Groups.Where(group => group.UnmatchedCount > 0).Select(Unmatched).ToList();
        // The same merchant asked for twice is still one keyword.
        groups.Add(new BulkDismissGroup([queue.Groups[0].Items[0].Id], "amazon   mktplace"));

        var result = await tracker.Review.DismissManyAsync(new BulkDismissRequest(groups), Ct);

        Assert.NotNull(result.BatchId);
        Assert.Equal(6, result.Dismissed);
        Assert.Equal(0, result.AlsoCleared);
        Assert.Equal(["AMAZON MKTPLACE", "ALASKA AIR 027"], result.KeywordsAdded);
        Assert.Equal(["ALASKA AIR 027", "AMAZON MKTPLACE"], await tracker.Store.GetLearnedIgnoreKeywordsAsync(Ct));

        var left = Assert.Single(await tracker.Review.GetQueueAsync(Ct));
        Assert.Equal("Suggested", left.Reason);
        Assert.Equal(usage, await UsageAsync(tracker));
        Assert.Equal(6, (await tracker.Store.GetPinsAsync(Ct)).Count(pin => pin.Value is null));
        Assert.DoesNotContain(left.TransactionId, (await tracker.Store.GetPinsAsync(Ct)).Keys);

        // The merchant is skipped on the next sync and on every card.
        tracker.Feed.Account("acct-2", "Gold Card (5678)", "Amex",
            Posted("b1", "2026-11-02", 12.00m, "AMAZON MKTPLACE PMTS Amzn.com/billWA"),
            Posted("b9", "2026-11-20", 9.99m, "Amazon Mktplace Pmts Amzn.com/bill WA"));
        await tracker.SyncAsync();
        Assert.Equal("Suggested", Assert.Single(await tracker.Review.GetQueueAsync(Ct)).Reason);
    }

    [Fact]
    public async Task A_suggested_match_or_a_keyword_that_would_skip_it_is_refused_and_nothing_changes()
    {
        await using var tracker = await HouseholdAsync();
        var queue = await tracker.Review.GetGroupedQueueAsync(Ct);
        var hotel = queue.Groups.Single(group => group.Key == "MARRIOTT HOTEL");
        var suggested = hotel.Items.Single(item => item.Reason == "Suggested");
        var unmatched = hotel.Items.Single(item => item.Reason == "Unmatched");

        var withSuggestion = await Assert.ThrowsAsync<RequestRejectedException>(() =>
            tracker.Review.DismissManyAsync(new BulkDismissRequest([new BulkDismissGroup([unmatched.Id, suggested.Id], null)]), Ct));
        Assert.Contains("Suggested", withSuggestion.Message);

        var skipsSuggestion = await Assert.ThrowsAsync<RequestRejectedException>(() =>
            tracker.Review.DismissManyAsync(new BulkDismissRequest([new BulkDismissGroup([unmatched.Id], "MARRIOTT")]), Ct));
        Assert.Contains("another credit waiting for review", skipsSuggestion.Message);

        var catchesBenefit = await Assert.ThrowsAsync<RequestRejectedException>(() =>
            tracker.Review.DismissManyAsync(new BulkDismissRequest([new BulkDismissGroup([unmatched.Id], "MARRIOTT HOTEL")]), Ct));
        Assert.Contains("\"HOTEL\"", catchesBenefit.Message);

        Assert.Empty(await tracker.Store.GetPinsAsync(Ct));
        Assert.Empty(await tracker.Store.GetLearnedIgnoreKeywordsAsync(Ct));
        Assert.Equal(7, (await tracker.Review.GetQueueAsync(Ct)).Count);

        // Without a keyword the unmatched one goes alone, and the suggestion stays.
        var result = await tracker.Review.DismissManyAsync(new BulkDismissRequest([new BulkDismissGroup([unmatched.Id], null)]), Ct);
        Assert.Equal((1, 0), (result.Dismissed, result.KeywordsAdded.Count));
        Assert.Contains(await tracker.Review.GetQueueAsync(Ct), item => item.Id == suggested.Id);
    }

    [Fact]
    public async Task A_keyword_shared_with_a_counted_credit_is_not_offered_or_accepted()
    {
        await using var tracker = await Tracker.StartAsync();
        await tracker.CardAsync(transactions:
        [
            Posted("t1", "2026-11-12", 10, "DOORDASH DINING CREDIT"),
            Posted("t2", "2026-11-05", 22.40m, "DOORDASH 8812 SAN FRANCISCO CA"),
            Posted("t3", "2026-11-09", 14.10m, "DOORDASH 4471 SAN FRANCISCO CA"),
        ]);
        var usage = await UsageAsync(tracker);

        var doordash = Assert.Single((await tracker.Review.GetGroupedQueueAsync(Ct)).Groups);
        Assert.Equal(("DOORDASH", 2), (doordash.Key, doordash.UnmatchedCount));
        Assert.Null(doordash.Keyword);
        Assert.Contains("already counted", doordash.KeywordNote);

        await Assert.ThrowsAsync<RequestRejectedException>(() =>
            tracker.Review.DismissManyAsync(new BulkDismissRequest([Unmatched(doordash) with { Keyword = "DOORDASH" }]), Ct));

        var result = await tracker.Review.DismissManyAsync(new BulkDismissRequest([Unmatched(doordash)]), Ct);
        Assert.Equal(2, result.Dismissed);
        Assert.Empty(await tracker.Review.GetQueueAsync(Ct));
        Assert.Equal(usage, await UsageAsync(tracker));
        Assert.Equal(Money.FromDollars(10), (await tracker.PeriodAsync(TestCatalog.Dining, "2026-11-12")).Used);
    }

    [Fact]
    public async Task A_dry_run_answers_without_changing_anything()
    {
        await using var tracker = await HouseholdAsync();
        var queue = await tracker.Review.GetGroupedQueueAsync(Ct);

        var result = await tracker.Review.DismissManyAsync(
            new BulkDismissRequest([Unmatched(queue.Groups[0])], DryRun: true), Ct);

        Assert.Equal((true, 3, (Guid?)null), (result.DryRun, result.Dismissed, result.BatchId));
        Assert.Equal(["AMAZON MKTPLACE"], result.KeywordsAdded);
        Assert.Empty(await tracker.Store.GetPinsAsync(Ct));
        Assert.Empty(await tracker.Store.GetLearnedIgnoreKeywordsAsync(Ct));
        Assert.Equal(7, (await tracker.Review.GetQueueAsync(Ct)).Count);
    }

    [Fact]
    public async Task A_sweep_can_be_undone_and_undo_keeps_what_was_decided_before_it()
    {
        await using var tracker = await HouseholdAsync();
        var before = await tracker.Review.GetQueueAsync(Ct);
        var usage = await UsageAsync(tracker);

        // Decided earlier, one at a time: this stays after the sweep is undone.
        var alaska = before.Where(item => item.Description.StartsWith("ALASKA", StringComparison.Ordinal)).ToArray();
        await tracker.Review.DismissAsync(alaska[0].Id, "ALASKA AIR 027", Ct);

        var queue = await tracker.Review.GetGroupedQueueAsync(Ct);
        var result = await tracker.Review.DismissManyAsync(
            new BulkDismissRequest(queue.Groups.Where(group => group.UnmatchedCount > 0).Select(Unmatched).ToArray()), Ct);
        Assert.Equal(["AMAZON MKTPLACE"], result.KeywordsAdded);
        Assert.Equal(4, result.Dismissed);
        var last = (await tracker.Review.GetGroupedQueueAsync(Ct)).LastDismissal;
        Assert.Equal((result.BatchId, 4), (last?.Id, last?.Dismissed));
        // Shown in the household's time, as stored instants come back in UTC.
        Assert.Equal((tracker.Clock.Now, tracker.Clock.Now.Offset), (last!.At, last.At.Offset));

        var undone = await tracker.Review.UndoDismissalAsync(result.BatchId!.Value, Ct);

        Assert.Equal(4, undone.Restored);
        Assert.Equal(["AMAZON MKTPLACE"], undone.KeywordsRemoved);
        Assert.Equal(["ALASKA AIR 027"], await tracker.Store.GetLearnedIgnoreKeywordsAsync(Ct));
        var after = await tracker.Review.GetQueueAsync(Ct);
        // A replay gives a returning question a new id, so the same questions are compared by their credits.
        Assert.Equal(
            before.Where(item => !item.Description.StartsWith("ALASKA", StringComparison.Ordinal))
                .Select(item => (item.TransactionId, item.Reason)).Order(),
            after.Select(item => (item.TransactionId, item.Reason)).Order());
        Assert.Equal(usage, await UsageAsync(tracker));
        Assert.Null((await tracker.Review.GetGroupedQueueAsync(Ct)).LastDismissal);
        await Assert.ThrowsAsync<NotFoundException>(() => tracker.Review.UndoDismissalAsync(result.BatchId.Value, Ct));
    }

    /// <summary>
    /// Two people with the same card. Amazon and Alaska refunds match nothing; a $50 Marriott
    /// credit matches the unchecked hotel rule and waits as a suggestion, a $400 one is above
    /// the rule's cap and matched nothing. One dining credit counts.
    /// </summary>
    private static async Task<Tracker> HouseholdAsync()
    {
        var tracker = await Tracker.StartAsync();
        await tracker.CardAsync(transactions:
        [
            Posted("a1", "2026-11-03", 10, "AMEX DINING CREDIT"),
            Posted("a2", "2026-11-04", 16.40m, "AMAZON MKTPLACE PMTS     Amzn.com/billWA "),
            Posted("a3", "2026-11-06", 18.54m, "AMAZON MKTPLACE PMTS     Amzn.com/billWA "),
            Posted("a4", "2026-11-07", 116.99m, "ALASKA AIR  0272167062714SEATTLE      WA "),
            Posted("a5", "2026-11-08", 116.99m, "ALASKA AIR  0272167062721SEATTLE      WA "),
            Posted("a6", "2026-11-10", 50, "MARRIOTT HOTEL 0001 BOSTON MA"),
            Posted("a7", "2026-11-11", 400, "MARRIOTT HOTEL 0002 BOSTON MA"),
        ]);
        await tracker.CardAsync(accountId: "acct-2", accountName: "Gold Card (5678)", person: "Sam", transactions:
        [
            Posted("b1", "2026-11-02", 8.56m, "AMAZON MKTPLACE PMTS Amzn.com/billWA"),
        ]);
        return tracker;
    }

    private static BulkDismissGroup Unmatched(ReviewGroupDto group) =>
        new(group.Items.Where(item => item.Reason == "Unmatched").Select(item => item.Id).ToArray(), group.Keyword);

    private static async Task<string> UsageAsync(Tracker tracker) => string.Join('\n',
        (await tracker.Store.GetPeriodsAsync(null, Ct))
            .OrderBy(period => period.Id)
            .Select(period => $"{period.Id} {period.BenefitId} {period.Range.Start} {period.Used} "
                + string.Join(',', period.Usage.Select(entry => $"{entry.Source}:{entry.Amount}:{entry.TransactionId}"))));
}
