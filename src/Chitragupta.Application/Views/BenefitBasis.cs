using System.Globalization;
using Chitragupta.Domain;

namespace Chitragupta.Application.Views;

/// <summary>
/// Which clock a benefit runs on, in the words the screens show beside its name: "cardmember year,
/// May–Apr", "calendar year, Jan–Dec" or "monthly". Null when the terms do not say, so nothing is
/// claimed about a benefit whose year is unknown.
/// </summary>
public static class BenefitBasis
{
    /// <param name="cadence">How often the benefit renews, from the terms in force for the period.</param>
    /// <param name="yearBasis">What its year is counted from, from the same terms.</param>
    /// <param name="period">The period itself, whose months name the span of a yearly benefit.</param>
    public static string? Of(Cadence cadence, YearBasis? yearBasis, DateRange period) => (cadence, yearBasis) switch
    {
        (Cadence.Annual, YearBasis.Cardmember) => $"cardmember year, {Months(period)}",
        (Cadence.Annual, YearBasis.Calendar) => $"calendar year, {Months(period)}",
        (Cadence.Monthly, _) => "monthly",
        (Cadence.Quadrennial, YearBasis.Cardmember) => $"every 4 years, {Years(period)}",
        (Cadence.Quadrennial, YearBasis.Calendar) => $"every 4 calendar years, {Years(period)}",
        _ => null,
    };

    // The months are read from the period rather than assumed to be a whole year, so a partial
    // period says what it really covers. Same short month names the screens use for dates.
    private static string Months(DateRange period) => $"{Month(period.Start.Month)}–{Month(period.End.Month)}";

    // A four-year period is named by its years as well, since the months alone would read as one year.
    private static string Years(DateRange period) => $"{Month(period.Start.Month)} {period.Start.Year}–{Month(period.End.Month)} {period.End.Year}";

    private static string Month(int month) => CultureInfo.InvariantCulture.DateTimeFormat.GetAbbreviatedMonthName(month);
}
