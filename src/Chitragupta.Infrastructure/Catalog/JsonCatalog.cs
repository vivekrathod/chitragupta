using Chitragupta.Application.Ports;
using Chitragupta.Domain;

namespace Chitragupta.Infrastructure.Catalog;

/// <summary>The catalog built from a catalog file, once its corrections have been laid on top.</summary>
internal sealed class JsonCatalog : ICatalog
{
    private const string CombinedReserveDoorDash = "chase-sapphire-reserve:doordash-grocery";
    private const string ReserveDoorDashFirst = CombinedReserveDoorDash + "-1";
    private const string ReserveDoorDashSecond = CombinedReserveDoorDash + "-2";

    internal static string SourceBenefitId(string id) => id is ReserveDoorDashFirst or ReserveDoorDashSecond
        ? CombinedReserveDoorDash : id;

    private readonly Dictionary<string, CardProduct> _products = [];
    private readonly Dictionary<string, List<BenefitDefinition>> _benefitsByProduct = [];
    private readonly Dictionary<string, BenefitDefinition> _benefits = [];
    private readonly Dictionary<string, string> _notes = [];
    private readonly Dictionary<string, int> _graceDays = [];
    private readonly Dictionary<string, IReadOnlyList<string>> _aliases = [];
    private readonly List<MatchRule> _rules = [];

    public JsonCatalog(CatalogFile file, bool clarifySourceLabels = false)
    {
        IgnoreKeywords = file.IgnoreKeywords.ToArray();

        foreach (var product in file.Products)
        {
            _products.Add(product.Id, new CardProduct(
                product.Id, product.Issuer, product.Name, Money.FromDollars(product.AnnualFee), product.IsBusiness, product.PointsProgram));
            _benefitsByProduct.Add(product.Id, []);
            if (product.Aliases is { Count: > 0 })
            {
                _aliases.Add(product.Id, product.Aliases);
            }

            foreach (var entry in product.Benefits)
            {
                var benefit = clarifySourceLabels ? ClarifyDoorDash(entry) : entry;
                var split = clarifySourceLabels && benefit.Id == CombinedReserveDoorDash
                    && benefit.Detection == DetectionMode.Manual && benefit.Rules is null or { Count: 0 }
                    && benefit.Terms.All(term => term.Amount == 20m && term.Cadence == Cadence.Monthly && term.YearBasis == YearBasis.Calendar);
                AddBenefit(product.Id, benefit, historicalOnly: split);
                if (split)
                {
                    const string notes = "Select this promo at DoorDash checkout on a qualifying grocery, convenience, retail, or other non-restaurant order. Use the card that activated DashPass. Each promo requires a separate order; any unused portion is forfeited. Gift cards are excluded and unused promos do not roll over.";
                    var terms = benefit.Terms.Select(term => term with { Amount = 10m }).ToArray();
                    AddBenefit(product.Id, benefit with { Id = ReserveDoorDashFirst, Name = "DoorDash Non-Restaurant Promo 1", Terms = terms, Notes = notes }, replaces: benefit.Id);
                    AddBenefit(product.Id, benefit with { Id = ReserveDoorDashSecond, Name = "DoorDash Non-Restaurant Promo 2", Terms = terms, Notes = notes }, replaces: benefit.Id);
                }
            }
        }
    }

    private void AddBenefit(string productId, CatalogBenefit benefit, bool historicalOnly = false, string? replaces = null)
    {
        var definition = new BenefitDefinition(
            benefit.Id,
            productId,
            benefit.Name,
            benefit.Detection,
            benefit.Terms.Select(terms => new BenefitTerms(
                terms.EffectiveFrom, Money.FromDollars(terms.Amount), terms.Cadence, terms.YearBasis)),
            benefit.LastDay, replacesCombinedBenefitId: replaces);
        _benefits.Add(definition.Id, definition);
        if (!historicalOnly)
        {
            _benefitsByProduct[productId].Add(definition);
        }

        if (benefit.Notes is not null)
        {
            _notes.Add(benefit.Id, benefit.Notes);
        }

        if (benefit.GraceDays is not null)
        {
            _graceDays.Add(benefit.Id, benefit.GraceDays.Value);
        }

        _rules.AddRange((benefit.Rules ?? []).Select(rule => new MatchRule(
            benefit.Id,
            rule.Keyword,
            rule.AmountCeiling is null ? null : Money.FromDollars(rule.AmountCeiling.Value),
            rule.Verified)));
    }

    // Clarify the source's generic titles without changing benefit IDs, which tie them to recorded use.
    private static CatalogBenefit ClarifyDoorDash(CatalogBenefit benefit) => benefit switch
    {
        { Id: "chase-sapphire-reserve:doordash-restaurant", Name: "DoorDash $15 promo" }
            when benefit.Notes?.Contains("any qualifying DoorDash order", StringComparison.OrdinalIgnoreCase) == true
            => benefit with { Name = "DoorDash Any-Order Promo" },
        { Id: CombinedReserveDoorDash, Name: "DoorDash grocery" }
            => benefit with
            {
                Name = "DoorDash Non-Restaurant Promos",
                Notes = benefit.Notes?.Contains("one restaurant promo plus two $10 non-restaurant promos", StringComparison.Ordinal) == true
                    ? "Two $10 promos each calendar month on separate orders from eligible grocery, convenience, retail, or other non-restaurant merchants. Activate DashPass with this card and select a promo at DoorDash checkout. Unused promos do not roll over."
                    : benefit.Notes,
            },
        { Id: "chase-sapphire-reserve-business:doordash-promos", Name: "DoorDash promos" }
            when benefit.Notes?.Contains("$5 restaurant promo + two $10 non-restaurant promos", StringComparison.Ordinal) == true
            => benefit with { Name = "DoorDash Restaurant & Non-Restaurant Promos" },
        { Name: "DoorDash promo" } when benefit.Id.StartsWith("chase-", StringComparison.Ordinal)
            && benefit.Id.EndsWith(":doordash-promo", StringComparison.Ordinal)
            && benefit.Notes?.Contains("non-restaurant DoorDash order", StringComparison.OrdinalIgnoreCase) == true
            => benefit with { Name = "DoorDash Non-Restaurant Promo" },
        _ => benefit,
    };

    public IReadOnlyList<CardProduct> Products => _products.Values.ToArray();

    public IReadOnlyList<MatchRule> Rules => _rules;

    public IReadOnlyList<string> IgnoreKeywords { get; }

    public IReadOnlyDictionary<string, int> GraceDays => _graceDays;

    public CardProduct? FindProduct(string productId) => _products.GetValueOrDefault(productId);

    public IReadOnlyList<BenefitDefinition> BenefitsOf(string productId) =>
        _benefitsByProduct.TryGetValue(productId, out var benefits) ? benefits : [];

    public BenefitDefinition? FindBenefit(string benefitId) => _benefits.GetValueOrDefault(benefitId);

    public string? NotesOf(string benefitId) => _notes.GetValueOrDefault(benefitId);

    public IReadOnlyList<string> AliasesOf(string productId) => _aliases.GetValueOrDefault(productId) ?? [];

    /// <summary>The catalog shipped inside the app, with this project's corrections applied.</summary>
    public static JsonCatalog BuiltIn() => new(CatalogOverrides.BuiltIn().Apply(CatalogFile.BuiltIn()).Catalog, clarifySourceLabels: true);

    /// <summary>A catalog file on disk, taken exactly as it is.</summary>
    public static JsonCatalog Load(string path)
    {
        using var stream = File.OpenRead(path);
        return Read(stream);
    }

    public static JsonCatalog Read(Stream stream) => new(CatalogFile.Read(stream));
}
