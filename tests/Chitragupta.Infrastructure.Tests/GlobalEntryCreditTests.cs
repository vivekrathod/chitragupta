using System.Text;
using Chitragupta.Domain;
using Chitragupta.Infrastructure.Catalog;

namespace Chitragupta.Infrastructure.Tests;

/// <summary>
/// The Global Entry / TSA PreCheck credit of the Platinum cards. The community source lists it as a
/// 48-month cycle; the conversion carries it as a four-year cadence, so no correction is needed.
/// The row below is the source's own, as read on 2026-12-16.
/// </summary>
public class GlobalEntryCreditTests
{
    private const string Business = "amex-business-platinum:global-entry-credit";

    private const string Dataset = """
        {
          "schemaVersion": 2,
          "cards": [
            { "id": "amex-business-platinum", "name": "Business Platinum", "issuer": "AMERICAN_EXPRESS", "isBusiness": true, "currency": "USD", "annualFee": 895,
              "benefits": [
                { "id": "global-entry-credit", "name": "Global Entry / TSA PreCheck", "type": "credit", "value": 120, "frequency": "custom",
                  "intervalMonths": 48, "alignment": "anniversary", "inApp": false, "matchKeywords": ["global", "entry", "tsa"], "matchVerified": true,
                  "descriptorExamples": ["TSA Global Entry Fee Credit"],
                  "notes": "Up to $120 for Global Entry or up to $85 for TSA PreCheck; one credit every 4 years across both programs per Amex terms." }
              ] },
            { "id": "amex-gold", "name": "Gold", "issuer": "AMERICAN_EXPRESS", "isBusiness": false, "currency": "USD", "annualFee": 325,
              "benefits": [
                { "id": "dining-credit", "name": "Dining credit", "type": "credit", "value": 10, "frequency": "monthly", "alignment": "calendar",
                  "matchKeywords": ["dining"], "matchVerified": true }
              ] }
          ]
        }
        """;

    private static DateOnly D(string date) => DateOnly.Parse(date);

    private static JsonCatalog Catalog()
    {
        var json = DatasetImporter.Convert(new MemoryStream(Encoding.UTF8.GetBytes(Dataset)));
        return JsonCatalog.Read(new MemoryStream(Encoding.UTF8.GetBytes(json)));
    }

    [Fact]
    public void The_credit_comes_through_the_conversion_as_120_dollars_every_four_years()
    {
        var benefit = Catalog().FindBenefit(Business)!;

        Assert.Equal(DetectionMode.Automatic, benefit.Detection);
        Assert.Equal(
            new BenefitTerms(new DateOnly(2000, 1, 1), Money.FromDollars(120), Cadence.Quadrennial, YearBasis.Cardmember),
            benefit.Terms.Single());
    }

    [Fact]
    public void One_slot_covers_the_four_years_from_the_day_the_card_opened()
    {
        var benefit = Catalog().FindBenefit(Business)!;
        var card = new Card(Guid.NewGuid(), Guid.NewGuid(), "amex-business-platinum", D("2025-03-10"), new Anniversary(3, 10));

        var periods = PeriodGenerator.Generate(card, benefit, new DateRange(D("2025-03-10"), D("2032-12-31")));

        // Amex pays once per card in four years, so a new $120 opens only every fourth anniversary.
        Assert.Equal(
            [(D("2025-03-10"), D("2029-03-09")), (D("2029-03-10"), D("2033-03-09"))],
            periods.Select(period => (period.Range.Start, period.Range.End)));
        Assert.All(periods, period => Assert.Equal(Money.FromDollars(120), period.Amount));
    }

    [Fact]
    public void A_posted_credit_is_counted_against_the_four_year_slot_and_the_fee_charge_is_not()
    {
        var catalog = Catalog();
        var card = new Card(Guid.NewGuid(), Guid.NewGuid(), "amex-business-platinum", D("2025-03-10"), new Anniversary(3, 10));
        var period = BenefitPeriod.From(
            PeriodGenerator.Generate(card, catalog.FindBenefit(Business)!, new DateRange(D("2027-06-01"), D("2027-06-01")))[0],
            card.Id, Business);

        CardTransaction Posted(string date, decimal dollars, string description) =>
            new(Guid.NewGuid(), card.Id, "t1", D(date), Money.FromDollars(dollars), description, false);

        var fee = Posted("2027-05-12", -120, "USCUSTOMS TRUSTEDTRAVELER");
        var credit = Posted("2027-06-02", 120, "TSA Global Entry Fee Credit");

        var result = Matcher.Match([fee, credit], [period], catalog.Rules, new MatchOptions { IgnoreKeywords = catalog.IgnoreKeywords });

        // The credit lands in the slot that has been open since the card did, whichever year it posts in.
        Assert.Equal([new Allocation(credit.Id, period.Id, Money.FromDollars(120))], result.Allocations);
        Assert.Equal(new DateOnly(2025, 3, 10), period.Range.Start);
        Assert.Equal(new DateOnly(2029, 3, 9), period.Range.End);
    }

    [Fact]
    public void A_credit_posting_on_a_card_without_the_benefit_is_not_matched_to_it()
    {
        var catalog = Catalog();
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
