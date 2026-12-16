using Chitragupta.Application.Ports;
using Chitragupta.Contracts;
using Chitragupta.Domain;

namespace Chitragupta.Application.Views;

/// <summary>
/// Chase's 5/24 rule, as data points describe it (Chase has never published it): Chase declines most
/// applicants who opened five or more personal cards, with any issuer, in the last 24 months.
/// Business cards are left out, except from issuers that report them to personal credit reports.
/// This is a read of the stored cards only; it changes nothing.
/// </summary>
public sealed class FiveTwentyFourQuery(ITrackerStore store, ICatalog catalog, IClock clock)
{
    /// <summary>At this many counted cards Chase declines; one fewer is "under 5/24".</summary>
    public const int Limit = 5;

    public static readonly IReadOnlyList<string> Caveats =
    [
        "Chase has never published 5/24; this follows crowdsourced data points.",
        "Counts personal cards opened in the last 24 months, closed ones included; business cards only from Capital One, Discover and TD, which report to personal credit.",
        "Drop-off is conservative: a card stops counting on the 1st of the month after its opening month, two years later.",
        "Authorized-user cards are not included; the tracker does not know which cards are authorized-user cards.",
    ];

    // Issuers whose business cards appear on the owner's personal credit report, so they count.
    private static readonly HashSet<string> ReportingBusinessIssuers = ["capitalone", "discover", "td", "tdbank"];

    public async Task<FiveTwentyFourReportDto> GetAsync(CancellationToken cancellationToken)
    {
        var people = await store.GetPeopleAsync(cancellationToken);
        var cards = await store.GetCardsAsync(cancellationToken);
        return Compute(people, cards, catalog, clock.Today);
    }

    public static FiveTwentyFourReportDto Compute(
        IEnumerable<Person> people, IEnumerable<Card> cards, ICatalog catalog, DateOnly today)
    {
        // A card nobody has claimed yet is in no one's count; the report says how many wait for an owner.
        var owned = cards.Where(card => card.PersonId is not null).ToArray();
        var byPerson = owned.ToLookup(card => card.PersonId!.Value);
        return new FiveTwentyFourReportDto(
            today,
            Caveats,
            people
                .OrderBy(person => person.Name, StringComparer.OrdinalIgnoreCase)
                .Select(person => ForPerson(person, byPerson[person.Id], catalog, today))
                .ToArray(),
            cards.Count(card => card.NeedsOwner));
    }

    /// <summary>The first day a card opened on the given date no longer counts.</summary>
    public static DateOnly DropsOffOn(DateOnly openedOn) => new DateOnly(openedOn.Year, openedOn.Month, 1).AddMonths(25);

    private static FiveTwentyFourDto ForPerson(Person person, IEnumerable<Card> cards, ICatalog catalog, DateOnly today)
    {
        var inWindow = cards
            .Where(card => card.OpenedOn <= today && today < DropsOffOn(card.OpenedOn))
            .Select(card => Describe(card, catalog))
            .OrderBy(card => card.OpenedOn)
            .ThenBy(card => card.ProductName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var counting = inWindow.Where(card => card.Counts).Select(card => card.Dto).ToArray();
        var excluded = inWindow.Where(card => !card.Counts).Select(card => card.Dto).ToArray();
        var notes = inWindow
            .Where(card => card.Dto.ClassifiedBy == "name")
            .Select(card => $"{card.Dto.ProductName} is not in the catalog, so it was classified by its name.")
            .ToArray();

        var count = counting.Length;
        var dropOffs = counting.Select(card => card.DropsOffOn).Order().ToArray();
        // Over the limit, the count falls to Limit - 1 when the (count - Limit + 1)th card drops off.
        DateOnly? nextEligible = count >= Limit ? dropOffs[count - Limit] : null;

        return new FiveTwentyFourDto(
            person.Id,
            person.Name,
            count,
            count < Limit,
            Math.Max(0, Limit - count),
            nextEligible,
            dropOffs.Length > 0 ? dropOffs[0] : null,
            counting,
            excluded,
            notes);
    }

    private static (bool Counts, DateOnly OpenedOn, string ProductName, FiveTwentyFourCardDto Dto) Describe(Card card, ICatalog catalog)
    {
        // A product change keeps the account, so the product the card was opened as decides whether it is business.
        var openedAs = card.Products[0].ProductId;
        var original = catalog.FindProduct(openedAs);
        var current = catalog.FindProduct(card.CurrentProductId);

        bool isBusiness;
        string issuer;
        string classifiedBy;
        if (original is not null)
        {
            isBusiness = original.IsBusiness;
            issuer = original.Issuer;
            classifiedBy = "catalog";
        }
        else
        {
            // Not in the catalog: fall back to the product id, which carries the issuer and name.
            isBusiness = openedAs.Contains("business", StringComparison.OrdinalIgnoreCase)
                || openedAs.StartsWith("chase-ink", StringComparison.OrdinalIgnoreCase);
            issuer = openedAs.Split('-')[0];
            classifiedBy = "name";
        }

        var counts = !isBusiness || ReportingBusinessIssuers.Contains(Normalize(issuer));
        var name = current?.DisplayName ?? original?.DisplayName ?? card.CurrentProductId;
        var dto = new FiveTwentyFourCardDto(
            card.Id,
            card.CurrentProductId,
            name,
            issuer,
            card.LastFour,
            card.OpenedOn,
            card.ClosedOn,
            DropsOffOn(card.OpenedOn),
            isBusiness,
            // A January 1 is usually a placeholder, and so is a date taken from the first transaction a feed
            // showed. Both are flagged as approximate and used as they stand. An estimate is never earlier
            // than the real date, so it can only keep a card counted longer than needed, never shorter.
            card.OpenedOn is { Month: 1, Day: 1 } || card.OpenedOnEstimated,
            classifiedBy);
        return (counts, card.OpenedOn, name, dto);
    }

    private static string Normalize(string issuer) =>
        new([.. issuer.Where(char.IsAsciiLetterOrDigit).Select(char.ToLowerInvariant)]);
}
