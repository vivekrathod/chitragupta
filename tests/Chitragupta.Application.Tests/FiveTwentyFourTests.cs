using Chitragupta.Application.Ports;
using Chitragupta.Application.Tests.Support;
using Chitragupta.Application.Views;
using Chitragupta.Domain;

namespace Chitragupta.Application.Tests;

public class FiveTwentyFourTests
{
    private static readonly DateOnly Today = new(2026, 12, 7);

    private static readonly Person Vivek = new(Guid.NewGuid(), "Vivek");

    [Fact]
    public void Vivek_real_cards_put_him_at_five_and_chase_safe_from_march_1_2027()
    {
        var cards = new[]
        {
            // Old enough to have dropped off, or business: none of these count.
            Open("amex-everyday", "2001-10-24", "2001"),
            Open("chase-freedom-flex", "2016-09-16"),
            Open("chase-ink-business-cash", "2018-01-01", "6293"),
            Open("chase-ink-business-preferred", "2022-12-30", "0924"),
            Open("chase-sapphire-preferred", "2011-10-25", "9894"),
            Open("chase-united-explorer", "2023-12-23"),
            // The five that count.
            Open("barclays-jetblue-plus", "2025-02-26"),
            Open("amex-gold", "2025-05-06", "1005"),
            Open("boa-atmos-rewards-summit", "2026-01-01"),
            Open("citi-at-t-points-plus", "2026-08-01", "5503"),
            Open("usbank-altitude-connect", "2026-08-15"),
        };

        var vivek = Single(cards);

        Assert.Equal(5, vivek.Count);
        Assert.False(vivek.Under);
        Assert.Equal(0, vivek.SlotsLeft);
        Assert.Equal(new DateOnly(2027, 3, 1), vivek.NextEligibleOn);
        Assert.Equal(new DateOnly(2027, 3, 1), vivek.NextDropOffOn);
        Assert.Equal(
            [
                ("barclays-jetblue-plus", "2027-03-01"), ("amex-gold", "2027-06-01"), ("boa-atmos-rewards-summit", "2028-02-01"),
                ("citi-at-t-points-plus", "2028-09-01"), ("usbank-altitude-connect", "2028-09-01"),
            ],
            vivek.Counting.Select(card => (card.ProductId, card.DropsOffOn.ToString("yyyy-MM-dd"))));
        Assert.Empty(vivek.ExcludedBusiness);
        Assert.Empty(vivek.Notes);
        // A January 1 open date is flagged as approximate, not hidden.
        Assert.True(vivek.Counting.Single(card => card.ProductId == "boa-atmos-rewards-summit").ApproxOpenDate);
        Assert.False(vivek.Counting.Single(card => card.ProductId == "amex-gold").ApproxOpenDate);
    }

    [Fact]
    public void A_closed_card_opened_within_the_window_still_counts()
    {
        var closed = Open("amex-gold", "2025-06-10");
        closed.Close(new DateOnly(2026, 3, 1));

        var person = Single([closed, Open("chase-freedom-flex", "2026-02-02")]);

        Assert.Equal(2, person.Count);
        Assert.Equal(new DateOnly(2026, 3, 1), person.Counting.Single(card => card.ProductId == "amex-gold").ClosedOn);
        Assert.True(person.Under);
        Assert.Equal(3, person.SlotsLeft);
        Assert.Null(person.NextEligibleOn);
        Assert.Equal(new DateOnly(2027, 7, 1), person.NextDropOffOn);
    }

    [Fact]
    public void Chase_and_amex_business_cards_are_left_out_but_capital_one_business_counts()
    {
        var person = Single(
        [
            Open("chase-ink-business-preferred", "2026-01-15"),
            Open("amex-business-platinum", "2025-09-01"),
            Open("capitalone-spark-cash-plus", "2025-11-20"),
            Open("chase-sapphire-preferred", "2025-05-06"),
        ]);

        Assert.Equal(2, person.Count);
        Assert.Equal(["chase-sapphire-preferred", "capitalone-spark-cash-plus"], person.Counting.Select(card => card.ProductId));
        Assert.True(person.Counting.Single(card => card.ProductId == "capitalone-spark-cash-plus").IsBusiness);
        Assert.Equal(["amex-business-platinum", "chase-ink-business-preferred"], person.ExcludedBusiness.Select(card => card.ProductId));
        Assert.All(person.Counting.Concat(person.ExcludedBusiness), card => Assert.Equal("catalog", card.ClassifiedBy));
    }

    [Fact]
    public void A_card_opened_24_months_ago_in_this_month_counts_until_the_1st_of_next_month()
    {
        var card = Open("amex-gold", "2024-12-20");

        Assert.Equal(1, Single([card], today: new DateOnly(2026, 12, 7)).Count);
        Assert.Equal(1, Single([card], today: new DateOnly(2026, 12, 31)).Count);
        Assert.Equal(0, Single([card], today: new DateOnly(2027, 1, 1)).Count);
        Assert.Equal(new DateOnly(2027, 1, 1), FiveTwentyFourQuery.DropsOffOn(new DateOnly(2024, 12, 1)));
        // A card opened the month before has already dropped off.
        Assert.Equal(0, Single([Open("amex-gold", "2024-11-30")]).Count);
    }

    [Fact]
    public void Six_cards_become_eligible_when_the_second_one_drops_off()
    {
        var person = Single(
        [
            Open("amex-gold", "2025-01-10"), Open("chase-freedom-flex", "2025-03-03"), Open("barclays-jetblue-plus", "2025-04-04"),
            Open("boa-atmos-rewards-summit", "2025-07-07"), Open("citi-at-t-points-plus", "2025-08-08"),
            Open("usbank-altitude-connect", "2026-08-15"),
        ]);

        Assert.Equal(6, person.Count);
        Assert.Equal(new DateOnly(2027, 2, 1), person.NextDropOffOn);
        Assert.Equal(new DateOnly(2027, 4, 1), person.NextEligibleOn);
    }

    [Fact]
    public void A_product_missing_from_the_catalog_is_classified_by_its_name_and_says_so()
    {
        var person = Single([Open("chase-ink-business-premier", "2026-02-02"), Open("bilt-mastercard", "2026-03-03")]);

        Assert.Equal(1, person.Count);
        Assert.Equal("bilt-mastercard", Assert.Single(person.Counting).ProductId);
        Assert.Equal("name", Assert.Single(person.ExcludedBusiness).ClassifiedBy);
        Assert.Equal(2, person.Notes.Count);
    }

    [Fact]
    public async Task The_query_reads_the_stored_cards_of_every_person()
    {
        await using var tracker = await Tracker.StartAsync("2026-12-07 10:00");
        await tracker.CardAsync(person: "Alex", openedOn: "2025-05-06");
        await tracker.PersonAsync("Sam");

        var report = await tracker.Get<FiveTwentyFourQuery>().GetAsync(Tracker.Ct);

        Assert.Equal(new DateOnly(2026, 12, 7), report.AsOf);
        Assert.Contains(report.Caveats, caveat => caveat.Contains("Authorized-user", StringComparison.Ordinal));
        Assert.Equal([("Alex", 1), ("Sam", 0)], report.People.Select(person => (person.PersonName, person.Count)));
        Assert.Equal(new DateOnly(2027, 6, 1), report.People[0].Counting[0].DropsOffOn);
    }

    private static Card Open(string productId, string openedOn, string? lastFour = null)
    {
        var day = DateOnly.Parse(openedOn);
        return new Card(Guid.NewGuid(), Vivek.Id, productId, day, Anniversary.Of(day), lastFour);
    }

    private static Contracts.FiveTwentyFourDto Single(IEnumerable<Card> cards, DateOnly? today = null) =>
        Assert.Single(FiveTwentyFourQuery.Compute([Vivek], cards, new RealProducts(), today ?? Today).People);

    /// <summary>The real catalog's entries for the products these tests use.</summary>
    private sealed class RealProducts : ICatalog
    {
        public IReadOnlyList<CardProduct> Products { get; } =
        [
            new("amex-everyday", "Amex", "Everyday", Money.Zero),
            new("amex-gold", "Amex", "Gold", Money.FromDollars(325)),
            new("amex-business-platinum", "Amex", "Business Platinum", Money.FromDollars(895), IsBusiness: true),
            new("barclays-jetblue-plus", "Barclays", "JetBlue Plus", Money.FromDollars(99)),
            new("boa-atmos-rewards-summit", "Bank of America", "Atmos Rewards Summit", Money.FromDollars(395)),
            new("capitalone-spark-cash-plus", "Capital One", "Spark Cash Plus", Money.FromDollars(150), IsBusiness: true),
            new("chase-freedom-flex", "Chase", "Freedom Flex", Money.Zero),
            new("chase-ink-business-cash", "Chase", "Ink Business Cash", Money.Zero, IsBusiness: true),
            new("chase-ink-business-preferred", "Chase", "Ink Business Preferred", Money.FromDollars(95), IsBusiness: true),
            new("chase-sapphire-preferred", "Chase", "Sapphire Preferred", Money.FromDollars(95)),
            new("chase-united-explorer", "Chase", "United Explorer", Money.FromDollars(150)),
            new("citi-at-t-points-plus", "Citi", "AT&T Points Plus", Money.Zero),
            new("usbank-altitude-connect", "U.S. Bank", "Altitude Connect", Money.Zero),
        ];

        public IReadOnlyList<MatchRule> Rules { get; } = [];

        public IReadOnlyList<string> IgnoreKeywords { get; } = [];

        public IReadOnlyDictionary<string, int> GraceDays { get; } = new Dictionary<string, int>();

        public CardProduct? FindProduct(string productId) => Products.FirstOrDefault(product => product.Id == productId);

        public IReadOnlyList<BenefitDefinition> BenefitsOf(string productId) => [];

        public BenefitDefinition? FindBenefit(string benefitId) => null;

        public IReadOnlyList<string> AliasesOf(string productId) => [];

        public string? NotesOf(string benefitId) => null;
    }
}
