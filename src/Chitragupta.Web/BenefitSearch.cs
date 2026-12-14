using Chitragupta.Contracts;

namespace Chitragupta.Web;

/// <summary>
/// The search box on Benefits. Every word typed must appear somewhere in the benefit's own words
/// (name, category, how-to notes, which clock it runs on) or its card's (product, last four, person),
/// in any order and case, so "uber vivek" finds Vivek's Uber credits and "dining" a whole category.
/// </summary>
internal static class BenefitSearch
{
    public static bool IsActive(string? query) => Words(query).Length > 0;

    public static bool Matches(string? query, CardDto card, PeriodDto period)
    {
        var words = Words(query);
        if (words.Length == 0)
        {
            return true;
        }

        string?[] fields =
        [
            period.BenefitName,
            BenefitCategory.OfferName(period.BenefitId, period.BenefitName),
            BenefitCategory.For(period.BenefitId),
            period.Notes,
            period.Basis,
            card.ProductName,
            card.LastFour,
            card.PersonName,
        ];

        return AllFound(words, fields);
    }

    /// <summary>The same rule for miles and points: the program's name and whose they are.</summary>
    public static bool Matches(string? query, BalanceDto balance) =>
        AllFound(Words(query), [balance.Program, balance.PersonName]);

    /// <summary>Each card with only its periods that match; cards left with none are dropped.</summary>
    public static IReadOnlyList<CardPeriodsDto> Filter(IReadOnlyList<CardPeriodsDto> groups, string? query) =>
        !IsActive(query)
            ? groups
            : [.. groups
                .Select(group => group with { Periods = [.. group.Periods.Where(period => Matches(query, group.Card, period))] })
                .Where(group => group.Periods.Count > 0)];

    private static bool AllFound(string[] words, string?[] fields) =>
        words.All(word => fields.Any(field => field?.Contains(word, StringComparison.OrdinalIgnoreCase) ?? false));

    private static string[] Words(string? query) =>
        (query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
