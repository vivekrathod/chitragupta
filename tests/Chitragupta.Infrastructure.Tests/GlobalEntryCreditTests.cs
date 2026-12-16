using Chitragupta.Domain;
using Chitragupta.Infrastructure.Catalog;

namespace Chitragupta.Infrastructure.Tests;

/// <summary>
/// The Global Entry / TSA PreCheck application-fee credit of the Platinum cards. The source has it
/// as a 48-month cycle the conversion cannot carry, so it comes from catalog/overrides.json.
/// </summary>
public class GlobalEntryCreditTests
{
    private const string Business = "amex-business-platinum:global-entry-credit";
    private const string Consumer = "amex-platinum:global-entry-credit";

    private static readonly string[] Both = [Business, Consumer];

    private static DateOnly D(string date) => DateOnly.Parse(date);

    [Fact]
    public void The_credit_is_added_to_the_two_platinum_cards_and_to_no_other_product()
    {
        var catalog = JsonCatalog.BuiltIn();

        var holders = catalog.Products
            .SelectMany(product => catalog.BenefitsOf(product.Id))
            .Where(benefit => benefit.Name == "Global Entry / TSA PreCheck credit")
            .Select(benefit => benefit.Id)
            .Order()
            .ToArray();
        Assert.Equal(Both.Order(), holders);
        Assert.Contains(catalog.BenefitsOf("amex-business-platinum"), benefit => benefit.Id == Business);
        Assert.Contains(catalog.BenefitsOf("amex-platinum"), benefit => benefit.Id == Consumer);
        Assert.Equal(13, catalog.BenefitsOf("amex-business-platinum").Count);
        Assert.Equal(12, catalog.BenefitsOf("amex-platinum").Count);
    }

    [Fact]
    public void The_source_is_left_alone_and_the_overlay_fits_it_without_flags()
    {
        var source = CatalogFile.BuiltIn();
        Assert.DoesNotContain(source.Products.SelectMany(product => product.Benefits), benefit => Both.Contains(benefit.Id));

        var (_, flags) = CatalogOverrides.BuiltIn().Apply(source);
        Assert.Empty(flags);
    }

    [Theory]
    [InlineData(Business)]
    [InlineData(Consumer)]
    public void The_credit_is_120_dollars_on_the_cardmember_year_and_says_how_to_get_it(string id)
    {
        var catalog = JsonCatalog.BuiltIn();

        var benefit = catalog.FindBenefit(id)!;
        Assert.Equal(DetectionMode.Automatic, benefit.Detection);
        Assert.Equal(
            new BenefitTerms(new DateOnly(2000, 1, 1), Money.FromDollars(120), Cadence.Annual, YearBasis.Cardmember),
            benefit.Terms.Single());

        var notes = catalog.NotesOf(id)!;
        Assert.Contains("$120", notes);
        Assert.Contains("$85", notes);
        Assert.Contains("TSA PreCheck", notes);
        Assert.Contains("4-year", notes);
        Assert.Contains("americanexpress.com/en-us/benefits/travel/expedite-your-travel", notes);
    }

    [Fact]
    public void One_slot_a_cardmember_year_opens_on_each_anniversary()
    {
        var catalog = JsonCatalog.BuiltIn();
        var benefit = catalog.FindBenefit(Business)!;
        var card = new Card(Guid.NewGuid(), Guid.NewGuid(), "amex-business-platinum", D("2025-03-10"), new Anniversary(3, 10));

        var periods = PeriodGenerator.Generate(card, benefit, new DateRange(D("2025-03-10"), D("2028-12-31")));

        Assert.Equal(
            [(D("2025-03-10"), D("2026-03-09")), (D("2026-03-10"), D("2027-03-09")), (D("2027-03-10"), D("2028-03-09")), (D("2028-03-10"), D("2029-03-09"))],
            periods.Select(period => (period.Range.Start, period.Range.End)));
        Assert.All(periods, period => Assert.Equal(Money.FromDollars(120), period.Amount));
    }

    [Fact]
    public void A_credit_for_either_program_is_suggested_for_a_person_to_confirm_but_never_counted_unasked()
    {
        var catalog = JsonCatalog.BuiltIn();
        var card = new Card(Guid.NewGuid(), Guid.NewGuid(), "amex-business-platinum", D("2025-03-10"), new Anniversary(3, 10));
        var period = BenefitPeriod.From(
            PeriodGenerator.Generate(card, catalog.FindBenefit(Business)!, new DateRange(D("2026-03-10"), D("2026-03-10")))[0],
            card.Id, Business);

        CardTransaction Posted(string date, decimal dollars, string description) =>
            new(Guid.NewGuid(), card.Id, "t1", D(date), Money.FromDollars(dollars), description, false);

        var global = Posted("2026-06-02", 120, "TSA Global Entry Fee Credit");
        var precheck = Posted("2026-06-03", 85, "TSA PRECHECK APPLICATION CREDIT");
        var fee = Posted("2026-05-12", -120, "USCUSTOMS TRUSTEDTRAVELER");
        var precheckFee = Posted("2026-05-13", -85, "IDEMIA TSA PRECHECK");
        var tooBig = Posted("2026-06-04", 300, "GLOBAL ENTRY ADJUSTMENT");

        var result = Matcher.Match(
            [fee, precheckFee, global, precheck, tooBig], [period], catalog.Rules,
            new MatchOptions { IgnoreKeywords = catalog.IgnoreKeywords });

        // The descriptors are not seen on a real statement yet, so the rules suggest and a person confirms.
        Assert.Empty(result.Allocations);
        Assert.Equal(
            [
                new ReviewFlag(global.Id, ReviewReason.Suggested, Money.FromDollars(120), Business),
                new ReviewFlag(precheck.Id, ReviewReason.Suggested, Money.FromDollars(85), Business),
                new ReviewFlag(tooBig.Id, ReviewReason.Unmatched, Money.FromDollars(300), null),
            ],
            result.Review);

        // Confirming the suggestion attributes the whole credit to the slot it posted in.
        var confirmed = Matcher.Match(
            [global], [period], catalog.Rules,
            new MatchOptions { IgnoreKeywords = catalog.IgnoreKeywords, Pins = { [global.Id] = Business } });
        Assert.Equal([new Allocation(global.Id, period.Id, Money.FromDollars(120))], confirmed.Allocations);
        Assert.Empty(confirmed.Review);
    }

    [Fact]
    public void A_credit_posting_on_a_card_without_the_benefit_is_not_matched_to_it()
    {
        var catalog = JsonCatalog.BuiltIn();
        var card = new Card(Guid.NewGuid(), Guid.NewGuid(), "amex-gold", D("2025-03-10"), new Anniversary(3, 10));
        var other = catalog.BenefitsOf("amex-gold")[0];
        var gold = BenefitPeriod.From(
            PeriodGenerator.Generate(card, other, new DateRange(D("2026-03-10"), D("2026-03-10")))[0], card.Id, other.Id);
        var credit = new CardTransaction(Guid.NewGuid(), card.Id, "t1", D("2026-06-02"), Money.FromDollars(120), "TSA Global Entry Fee Credit", false);

        var result = Matcher.Match([credit], [gold], catalog.Rules, new MatchOptions());

        Assert.Empty(result.Allocations);
        Assert.Equal([ReviewReason.Unmatched], result.Review.Select(flag => flag.Reason));
    }
}
