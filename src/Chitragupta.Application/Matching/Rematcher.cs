using Chitragupta.Application.Ports;
using Chitragupta.Domain;

namespace Chitragupta.Application.Matching;

/// <summary>
/// Brings a card's periods and matched usage up to date from scratch: regenerate the
/// periods, clear what the matcher did last time, and replay every stored transaction.
/// Running it twice changes nothing, so anything that might have affected matching
/// simply calls it.
/// </summary>
public sealed class Rematcher(ITrackerStore store, ICatalog catalog, IClock clock, TrackerSettings settings)
{
    public async Task RematchAllAsync(CancellationToken cancellationToken)
    {
        var inputs = await LoadSharedInputsAsync(cancellationToken);
        foreach (var card in await store.GetCardsAsync(cancellationToken))
        {
            await RematchAsync(card, inputs, cancellationToken);
        }
    }

    public async Task RematchCardAsync(Guid cardId, CancellationToken cancellationToken)
    {
        var card = await store.FindCardAsync(cardId, cancellationToken) ?? throw new NotFoundException("The card");
        await RematchAsync(card, await LoadSharedInputsAsync(cancellationToken), cancellationToken);
    }

    /// <summary>The days periods are kept for: from the tracking start to a little ahead of today.</summary>
    public DateRange Window()
    {
        var today = clock.Today;
        return new DateRange(settings.TrackingStart ?? today.AddYears(-1), today.AddDays(settings.HorizonDays));
    }

    /// <summary>
    /// What matching would give across every card with some more "not a benefit" decisions and
    /// ignore keywords, without saving anything: for checking a change before making it. Usage is
    /// named by benefit and period start, so a period not stored yet compares equal between runs.
    /// </summary>
    public async Task<MatchPreview> PreviewAsync(
        IReadOnlyCollection<Guid> notABenefit, IReadOnlyCollection<string> moreIgnoreKeywords, CancellationToken cancellationToken)
    {
        var shared = await LoadSharedInputsAsync(cancellationToken);
        var pins = new Dictionary<Guid, string?>(shared.Options.Pins);
        foreach (var transactionId in notABenefit)
        {
            pins[transactionId] = null;
        }

        var inputs = shared with
        {
            Options = new MatchOptions
            {
                IgnoreKeywords = [.. shared.Options.IgnoreKeywords, .. moreIgnoreKeywords],
                GraceDays = shared.Options.GraceDays,
                Pins = pins,
            },
        };

        var counted = new HashSet<(Guid, string, DateOnly, Money)>();
        var open = new HashSet<ReviewFlag>();
        foreach (var card in await store.GetCardsAsync(cancellationToken))
        {
            var (periods, _, result) = await MatchAsync(card, inputs, cancellationToken);
            var byId = periods.ToDictionary(period => period.Id);
            counted.UnionWith(result.Allocations.Select(allocation =>
                (allocation.TransactionId, byId[allocation.PeriodId].BenefitId, byId[allocation.PeriodId].Range.Start, allocation.Amount)));
            open.UnionWith(result.Review.Where(flag => !inputs.Acknowledged.Contains((flag.TransactionId, flag.Reason))));
        }

        return new MatchPreview(counted, open);
    }

    private async Task RematchAsync(Card card, SharedInputs inputs, CancellationToken cancellationToken)
    {
        var (periods, obsolete, result) = await MatchAsync(card, inputs, cancellationToken);

        var byId = periods.ToDictionary(period => period.Id);
        foreach (var allocation in result.Allocations)
        {
            byId[allocation.PeriodId].Use(allocation.Amount, UsageSource.Automatic, allocation.TransactionId);
        }

        var open = result.Review
            .Where(flag => !inputs.Acknowledged.Contains((flag.TransactionId, flag.Reason)))
            .ToArray();

        await store.DeletePeriodsAsync(obsolete, cancellationToken);
        await store.SavePeriodsAsync(periods, cancellationToken);
        await store.ReplaceReviewItemsAsync(card.Id, open, cancellationToken);
    }

    private async Task<(IReadOnlyList<BenefitPeriod> Periods, IReadOnlyList<Guid> Obsolete, MatchResult Result)> MatchAsync(
        Card card, SharedInputs inputs, CancellationToken cancellationToken)
    {
        var stored = await store.GetPeriodsAsync(card.Id, cancellationToken);
        var (periods, obsolete, manualOnly) = Reconcile(card, stored);

        var sources = new List<(FeedAccount, IReadOnlyList<StoredTransaction>)>();
        foreach (var account in inputs.Accounts.Where(account => account.CardId == card.Id))
        {
            sources.Add((account, await store.GetTransactionsAsync(account.Id, cancellationToken)));
        }

        var transactions = FeedPrecedence.Merge(card.Id, sources, clock.Today);
        var matchable = periods.Where(period => !manualOnly.Contains(period.Id));
        return (periods, obsolete, Matcher.Match(transactions, matchable, inputs.Rules, inputs.Options));
    }

    /// <summary>
    /// Lines the stored periods up with what the generator says they should be now.
    /// A period keeps its identity and its manual usage while its benefit and first day
    /// stay the same; matched usage is always dropped, because the replay rebuilds it.
    /// </summary>
    private (IReadOnlyList<BenefitPeriod> Periods, IReadOnlyList<Guid> Obsolete, HashSet<Guid> ManualOnly) Reconcile(
        Card card, IReadOnlyList<BenefitPeriod> stored)
    {
        var window = Window();
        var existing = stored.ToDictionary(period => (period.BenefitId, period.Range.Start));
        var periods = new List<BenefitPeriod>();
        var keptCombined = new HashSet<(string, DateOnly)>();
        var manualOnly = new HashSet<Guid>();

        var benefits = card.Products
            .Select(assignment => assignment.ProductId)
            .Distinct()
            .SelectMany(catalog.BenefitsOf);

        foreach (var benefit in benefits)
        {
            foreach (var spec in PeriodGenerator.Generate(card, benefit, window))
            {
                // Recorded aggregate usage doesn't identify which orders redeemed which offers.
                // Keep it rather than guessing or counting the new slots as extra credit.
                if (benefit.ReplacesCombinedBenefitId is { } parent)
                {
                    var key = (parent, spec.Range.Start);
                    if (keptCombined.Contains(key))
                    {
                        continue;
                    }
                    if (existing.TryGetValue(key, out var combined) && combined.Usage.Count > 0)
                    {
                        existing.Remove(key);
                        keptCombined.Add(key);
                        periods.Add(combined);
                        manualOnly.Add(combined.Id);
                        continue;
                    }
                }
                var period = existing.Remove((benefit.Id, spec.Range.Start), out var match)
                    ? BenefitPeriod.Restore(match.Id, card.Id, benefit.Id, spec.Range, spec.Amount, ManualUsageWithin(match, spec.Amount))
                    : BenefitPeriod.From(spec, card.Id, benefit.Id);
                periods.Add(period);
                if (benefit.ReplacesCombinedBenefitId is not null)
                {
                    manualOnly.Add(period.Id);
                }
            }
        }

        return (periods, existing.Values.Select(period => period.Id).ToArray(), manualOnly);
    }

    private static IEnumerable<UsageEntry> ManualUsageWithin(BenefitPeriod period, Money amount)
    {
        var total = Money.Zero;
        foreach (var entry in period.Usage.Where(entry => entry.Source == UsageSource.Manual))
        {
            if (total + entry.Amount > amount)
            {
                yield break;
            }

            total += entry.Amount;
            yield return entry;
        }
    }

    private async Task<SharedInputs> LoadSharedInputsAsync(CancellationToken cancellationToken)
    {
        var learnedRules = await store.GetLearnedRulesAsync(cancellationToken);
        var learnedIgnores = await store.GetLearnedIgnoreKeywordsAsync(cancellationToken);
        var pins = await store.GetPinsAsync(cancellationToken);

        var options = new MatchOptions
        {
            IgnoreKeywords = [.. catalog.IgnoreKeywords, .. learnedIgnores],
            GraceDays = new Dictionary<string, int>(catalog.GraceDays),
            Pins = new Dictionary<Guid, string?>(pins),
        };

        return new SharedInputs(
            await store.GetFeedAccountsAsync(cancellationToken),
            // Learned rules come first: the matcher keeps this order between rules that tie, so a
            // rule a person confirmed outranks the unverified catalog rule it was confirmed from.
            [.. learnedRules, .. catalog.Rules],
            options,
            await store.GetAcknowledgedFlagsAsync(cancellationToken));
    }

    private sealed record SharedInputs(
        IReadOnlyList<FeedAccount> Accounts,
        IReadOnlyList<MatchRule> Rules,
        MatchOptions Options,
        IReadOnlySet<(Guid, ReviewReason)> Acknowledged);
}

/// <summary>A replay's outcome: each credit counted (transaction, benefit, period start, amount) and each open question.</summary>
public sealed record MatchPreview(
    IReadOnlySet<(Guid TransactionId, string BenefitId, DateOnly PeriodStart, Money Amount)> Counted,
    IReadOnlySet<ReviewFlag> Open);
