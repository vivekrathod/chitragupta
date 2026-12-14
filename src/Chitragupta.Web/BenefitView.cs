using Chitragupta.Contracts;

namespace Chitragupta.Web;

/// <summary>
/// Which benefits and balances the Benefits screen shows: how far ahead it looks, what was searched
/// for, and whether used ones are wanted. The server sends every current period once, so changing
/// any of these never waits for it.
/// </summary>
internal static class BenefitView
{
    public const string AnyStatus = "All";
    public const string ToUse = "To use";
    public const string Used = "Used";

    /// <summary>How many days ahead can be asked for. Null is everything current, however late it ends.</summary>
    public static readonly int?[] Windows = [7, 14, 30, 60, null];

    public static readonly string[] Statuses = [AnyStatus, ToUse, Used];

    /// <summary>Whether cards start open. A near window is a short list to act on; a longer one is for looking through.</summary>
    public static bool StartsOpen(int? days) => days <= 14;

    /// <summary>
    /// Each card with the periods that end in the window and match the search, unused and soonest first.
    /// Cards left with none are dropped, except when everything is asked for, where a card shows even
    /// with nothing to track.
    /// </summary>
    public static IReadOnlyList<CardPeriodsDto> InView(IReadOnlyList<CardPeriodsDto> groups, int? days, string? query)
    {
        var keepEmpty = days is null && !BenefitSearch.IsActive(query);
        var cards = BenefitSearch.Filter(groups, query)
            .Select(group => group with
            {
                Periods = [.. group.Periods
                    .Where(period => days is null || period.DaysLeft <= days)
                    .OrderBy(IsUsed)
                    .ThenBy(period => period.End)
                    .ThenBy(period => period.BenefitName, StringComparer.OrdinalIgnoreCase)],
            })
            .Where(group => keepEmpty || group.Periods.Count > 0);

        // Everything is grouped by person, so it keeps the server's order. A window is about what ends next.
        return days is null
            ? [.. cards]
            : [.. cards
                .OrderBy(group => group.Periods.Where(period => !IsUsed(period)).Select(period => period.End).DefaultIfEmpty(DateOnly.MaxValue).Min())
                .ThenBy(group => group.Card.PersonName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(group => group.Card.ProductName, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The periods with the chosen status. Asking for one drops the cards that have none.</summary>
    public static IReadOnlyList<CardPeriodsDto> WithStatus(IReadOnlyList<CardPeriodsDto> groups, string status) =>
        status == AnyStatus
            ? groups
            : [.. groups
                .Select(group => group with { Periods = [.. group.Periods.Where(period => IsUsed(period) == (status == Used))] })
                .Where(group => group.Periods.Count > 0)];

    /// <summary>Miles and points that lapse in the window, soonest first. Those with no expiry date never show.</summary>
    public static IReadOnlyList<BalanceDto> Lapsing(IReadOnlyList<BalanceDto> balances, int? days, string? query) =>
        [.. balances
            .Where(balance => balance.DaysUntilExpiry is >= 0 and var left && (days is null || left <= days))
            .Where(balance => BenefitSearch.Matches(query, balance))
            .OrderBy(balance => balance.DaysUntilExpiry)];

    public static bool IsUsed(PeriodDto period) => period.Status == "Used";

    /// <summary>The dollars still to use. Benefits without a dollar value add nothing.</summary>
    public static decimal DollarsLeft(IEnumerable<PeriodDto> periods) =>
        periods.Where(period => !IsUsed(period) && period.HasDollarValue).Sum(period => period.Remaining);
}
