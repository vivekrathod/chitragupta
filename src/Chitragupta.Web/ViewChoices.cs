namespace Chitragupta.Web;

/// <summary>
/// What the person chose to see, kept while the app stays open so that moving between
/// screens or marking a benefit does not fold everything back up.
/// </summary>
internal sealed class ViewChoices
{
    /// <summary>How many days ahead Benefits looks. Null is everything current.</summary>
    public int? BenefitDays { get; set; } = 14;

    /// <summary>Which benefits are listed: all, to use, or used.</summary>
    public string BenefitStatus { get; set; } = BenefitView.AnyStatus;

    /// <summary>The cards opened on Benefits where they start folded.</summary>
    public HashSet<Guid> OpenCards { get; } = [];

    /// <summary>The cards folded on Benefits where they start open.</summary>
    public HashSet<Guid> FoldedCards { get; } = [];

    /// <summary>The benefit sections opened under By category, keyed by category and offer name.</summary>
    public HashSet<string> OpenBenefitOffers { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool GroupBenefitsByCategory { get; set; }

    public string BenefitCategory { get; set; } = "";

    /// <summary>What was typed in the search box on Benefits, kept when moving between screens.</summary>
    public string BenefitSearch { get; set; } = "";

    /// <summary>Whether cards with nothing recurring to track are listed too.</summary>
    public bool ShowCardsWithoutBenefits { get; set; }

    public void ToggleBenefitOffer(string key)
    {
        if (!OpenBenefitOffers.Remove(key))
        {
            OpenBenefitOffers.Add(key);
        }
    }
}
