namespace Chitragupta.Web;

/// <summary>
/// What the person chose to see, kept while the app stays open so that moving between
/// screens or marking a benefit does not fold everything back up.
/// </summary>
internal sealed class ViewChoices
{
    /// <summary>The cards opened on This period.</summary>
    public HashSet<Guid> OpenCards { get; } = [];

    /// <summary>The benefit sections opened under By category, keyed by category and offer name.</summary>
    public HashSet<string> OpenBenefitOffers { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool GroupBenefitsByCategory { get; set; } = true;

    public string BenefitCategory { get; set; } = "";

    /// <summary>What was typed in the search box on This period, kept when moving between screens.</summary>
    public string BenefitSearch { get; set; } = "";

    /// <summary>Whether cards with nothing recurring to track are listed too.</summary>
    public bool ShowCardsWithoutBenefits { get; set; }

    public void Toggle(Guid cardId)
    {
        if (!OpenCards.Remove(cardId))
        {
            OpenCards.Add(cardId);
        }
    }

    public void ToggleBenefitOffer(string key)
    {
        if (!OpenBenefitOffers.Remove(key))
        {
            OpenBenefitOffers.Add(key);
        }
    }
}
