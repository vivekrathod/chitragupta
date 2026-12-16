namespace Chitragupta.Domain;

/// <summary>How often a benefit renews.</summary>
public enum Cadence
{
    Monthly,
    Quarterly,
    Semiannual,
    Annual,

    /// <summary>Once in four years, for a credit like Global Entry that Amex pays once per four-year period.</summary>
    Quadrennial,
}

public static class CadenceExtensions
{
    public static int Months(this Cadence cadence) => cadence switch
    {
        Cadence.Monthly => 1,
        Cadence.Quarterly => 3,
        Cadence.Semiannual => 6,
        Cadence.Annual => 12,
        Cadence.Quadrennial => 48,
        _ => throw new ArgumentOutOfRangeException(nameof(cadence), cadence, null),
    };
}
