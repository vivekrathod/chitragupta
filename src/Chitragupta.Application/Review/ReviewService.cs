using Chitragupta.Application.Cards;
using Chitragupta.Application.Matching;
using Chitragupta.Application.Ports;
using Chitragupta.Contracts;
using Chitragupta.Domain;

namespace Chitragupta.Application.Review;

/// <summary>
/// The queue of credits the matcher could not settle. Every answer is stored as a
/// decision about the transaction, so a replay gives the same result, and an answer
/// can teach a rule so the same question is not asked twice.
/// </summary>
public sealed class ReviewService(ITrackerStore store, ICatalog catalog, Rematcher rematcher, IClock clock)
{
    /// <summary>How long after a bulk dismissal the review page still offers to undo it.</summary>
    public static readonly TimeSpan UndoOffered = TimeSpan.FromDays(1);

    private const int ShortestKeyword = 5;

    public async Task<IReadOnlyList<ReviewItemDto>> GetQueueAsync(CancellationToken cancellationToken)
    {
        var people = (await store.GetPeopleAsync(cancellationToken)).ToDictionary(person => person.Id);
        var cards = (await store.GetCardsAsync(cancellationToken)).ToDictionary(card => card.Id);
        var queue = new List<ReviewItemDto>();

        foreach (var item in await store.GetReviewItemsAsync(cancellationToken))
        {
            var transaction = await store.FindTransactionAsync(item.TransactionId, cancellationToken);
            if (transaction is null || !cards.TryGetValue(item.CardId, out var card))
            {
                continue;
            }

            var choices = card.Products
                .Select(assignment => assignment.ProductId)
                .Distinct()
                .SelectMany(catalog.BenefitsOf)
                .Select(benefit => new BenefitChoiceDto(benefit.Id, benefit.Name))
                .ToArray();

            queue.Add(new ReviewItemDto(
                item.Id,
                item.Reason.ToString(),
                card.Id,
                catalog.FindProduct(card.CurrentProductId)?.DisplayName ?? card.CurrentProductId,
                CardOwner.NameOf(card, people),
                transaction.Id,
                transaction.PostedOn ?? transaction.TransactedOn,
                item.Amount.Dollars,
                transaction.Amount.Dollars,
                transaction.Description,
                item.BenefitId,
                item.BenefitId is null ? null : catalog.FindBenefit(item.BenefitId)?.Name,
                choices));
        }

        return queue
            .OrderByDescending(item => item.PostedOn)
            .ThenBy(item => item.Description, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>The credit belongs to this benefit. With a keyword, similar credits are matched from now on.</summary>
    public async Task AssignAsync(Guid reviewItemId, string benefitId, string? keyword, CancellationToken cancellationToken)
    {
        var item = await FindAsync(reviewItemId, cancellationToken);
        var benefit = catalog.FindBenefit(benefitId)
            ?? throw new RequestRejectedException($"The catalog has no benefit '{benefitId}'.");

        await store.SavePinAsync(item.TransactionId, benefit.Id, cancellationToken);
        if (!string.IsNullOrWhiteSpace(keyword))
        {
            // The ceiling keeps a learned keyword from swallowing a large refund from the same merchant.
            var ceiling = benefit.Terms.Max(terms => terms.Amount);
            await store.AddLearnedRuleAsync(
                new MatchRule(benefit.Id, keyword.Trim(), ceiling > Money.Zero ? ceiling : null), cancellationToken);
        }

        await rematcher.RematchAllAsync(cancellationToken);
    }

    /// <summary>The credit is not a benefit. With a keyword, similar descriptions are ignored from now on.</summary>
    public async Task DismissAsync(Guid reviewItemId, string? ignoreKeyword, CancellationToken cancellationToken)
    {
        var item = await FindAsync(reviewItemId, cancellationToken);
        await store.SavePinAsync(item.TransactionId, null, cancellationToken);
        if (!string.IsNullOrWhiteSpace(ignoreKeyword))
        {
            await store.AddLearnedIgnoreKeywordAsync(ignoreKeyword.Trim(), cancellationToken);
        }

        await rematcher.RematchAllAsync(cancellationToken);
    }

    /// <summary>
    /// Seen and accepted as it stands, for the flags that are information more than a
    /// question: a credit above the cap, a reversal, a credit outside every period.
    /// </summary>
    public async Task AcknowledgeAsync(Guid reviewItemId, CancellationToken cancellationToken)
    {
        var item = await FindAsync(reviewItemId, cancellationToken);
        await store.AcknowledgeFlagAsync(item.TransactionId, item.Reason, cancellationToken);
        await rematcher.RematchCardAsync(item.CardId, cancellationToken);
    }

    /// <summary>
    /// The queue grouped by merchant, biggest group first. Each group offers the words to skip
    /// from now on when that is safe: words that no counted credit, no other open question and
    /// no benefit rule share.
    /// </summary>
    public async Task<ReviewQueueDto> GetGroupedQueueAsync(CancellationToken cancellationToken)
    {
        var queue = await GetQueueAsync(cancellationToken);
        var guard = await KeywordGuardAsync(queue, cancellationToken);

        var groups = queue
            .GroupBy(item => MerchantKey.Of(item.Description))
            .Select(group =>
            {
                var items = group.ToArray();
                var unmatched = items.Where(IsUnmatched).ToArray();
                string? keyword = null;
                string? note = null;
                if (unmatched.Length > 0)
                {
                    var candidate = MerchantKey.KeywordFor(group.Key, unmatched.Select(item => item.Description).ToArray());
                    note = unmatched.All(item => MerchantKey.Normalize(item.Description).Contains(candidate, StringComparison.Ordinal))
                        ? guard(candidate, unmatched.Select(item => item.TransactionId).ToHashSet())
                        : "the descriptions do not share it word for word.";
                    keyword = note is null ? candidate : null;
                }

                return new ReviewGroupDto(
                    group.Key,
                    items.Length,
                    items.Sum(item => item.Amount),
                    unmatched.Length,
                    unmatched.Sum(item => item.Amount),
                    keyword,
                    note,
                    items);
            })
            .OrderByDescending(group => group.UnmatchedCount)
            .ThenByDescending(group => group.Count)
            .ThenByDescending(group => group.Total)
            .ThenBy(group => group.Key, StringComparer.Ordinal)
            .ToArray();

        var latest = await store.GetLatestDismissalAsync(cancellationToken);
        var offered = latest is not null && clock.Now - latest.At <= UndoOffered
            ? new DismissalBatchDto(latest.Id, clock.ToLocal(latest.At), latest.TransactionIds.Count, latest.Keywords)
            : null;

        var open = queue.Where(IsUnmatched).ToArray();
        return new ReviewQueueDto(groups, open.Length, open.Sum(item => item.Amount), offered);
    }

    /// <summary>
    /// Says several credits are not benefits at once. Only credits that matched nothing are
    /// accepted: a suggested match waits for its own answer, and the other flags are about
    /// credits that did count. Before anything is saved, matching is replayed with the change;
    /// if the counted usage or any other open question would move, nothing is saved.
    /// </summary>
    public async Task<BulkDismissResultDto> DismissManyAsync(BulkDismissRequest request, CancellationToken cancellationToken)
    {
        if (request.Groups is not { Count: > 0 } || request.Groups.All(group => group.ItemIds is not { Count: > 0 }))
        {
            throw new RequestRejectedException("Say which credits are not benefits.");
        }

        var queue = await GetQueueAsync(cancellationToken);
        var byId = queue.ToDictionary(item => item.Id);
        var guard = await KeywordGuardAsync(queue, cancellationToken);

        var groups = new List<(List<ReviewItemDto> Items, string? Keyword)>();
        foreach (var group in request.Groups)
        {
            var items = new List<ReviewItemDto>();
            foreach (var id in group.ItemIds ?? [])
            {
                if (!byId.TryGetValue(id, out var item))
                {
                    throw new RequestRejectedException("A credit in the request is no longer waiting for review. Reload the page and try again.");
                }

                if (!IsUnmatched(item))
                {
                    throw new RequestRejectedException(
                        $"\"{item.Description}\" is a {item.Reason} item. Only credits that matched nothing can be dismissed together; answer the others one at a time.");
                }

                items.Add(item);
            }

            groups.Add((items, string.IsNullOrWhiteSpace(group.Keyword) ? null : MerchantKey.Normalize(group.Keyword)));
        }

        var transactions = groups.SelectMany(group => group.Items).Select(item => item.TransactionId).ToHashSet();
        var keywords = new List<string>();
        var skipped = new List<string>();
        foreach (var (items, keyword) in groups)
        {
            if (keyword is null)
            {
                continue;
            }

            if (items.Count == 0 || items.Any(item => !MerchantKey.Normalize(item.Description).Contains(keyword, StringComparison.Ordinal)))
            {
                throw new RequestRejectedException($"\"{keyword}\" is not in every description of its group.");
            }

            // Every credit it would skip must be one of those being dismissed now.
            if (guard(keyword, transactions) is { } problem)
            {
                throw new RequestRejectedException($"\"{keyword}\" can't be skipped from now on: {problem}");
            }

            if (!keywords.Contains(keyword, StringComparer.Ordinal))
            {
                keywords.Add(keyword);
            }
        }

        var known = await store.GetLearnedIgnoreKeywordsAsync(cancellationToken);
        foreach (var keyword in keywords.Where(keyword => known.Contains(keyword, StringComparer.Ordinal)).ToArray())
        {
            keywords.Remove(keyword);
            skipped.Add(keyword);
        }

        // The replay: the only thing allowed to change is credits that matched nothing leaving the queue.
        var before = await rematcher.PreviewAsync([], [], cancellationToken);
        var after = await rematcher.PreviewAsync(transactions, keywords, cancellationToken);
        var gone = before.Open.Except(after.Open).ToArray();
        if (!before.Counted.SetEquals(after.Counted)
            || after.Open.Except(before.Open).Any()
            || gone.Any(flag => flag.Reason != ReviewReason.Unmatched))
        {
            throw new RequestRejectedException(
                "Dismissing these would change what counts as used or hide a question that is not about an unmatched credit, so nothing was changed.");
        }

        var alsoCleared = gone.Count(flag => !transactions.Contains(flag.TransactionId));
        if (request.DryRun)
        {
            return new BulkDismissResultDto(null, true, transactions.Count, alsoCleared, keywords, skipped);
        }

        var batch = await store.SaveDismissalAsync(
            new DismissalBatch(Guid.NewGuid(), clock.Now, transactions.ToArray(), keywords), cancellationToken);
        await rematcher.RematchAllAsync(cancellationToken);
        return new BulkDismissResultDto(
            batch.Id, false, transactions.Count, alsoCleared, batch.Keywords, [.. skipped, .. keywords.Except(batch.Keywords)]);
    }

    /// <summary>Takes a bulk dismissal back: its credits are open questions again and its keywords are forgotten.</summary>
    public async Task<UndoDismissalResultDto> UndoDismissalAsync(Guid batchId, CancellationToken cancellationToken)
    {
        var undone = await store.UndoDismissalAsync(batchId, cancellationToken) ?? throw new NotFoundException("The dismissal");
        await rematcher.RematchAllAsync(cancellationToken);
        return new UndoDismissalResultDto(undone.TransactionIds.Count, undone.Keywords);
    }

    private static bool IsUnmatched(ReviewItemDto item) => item.Reason == nameof(ReviewReason.Unmatched);

    /// <summary>
    /// A check for words to skip from now on: null when they are safe, otherwise why not. Unsafe
    /// are words that are too short, that hold the keyword of a rule for one of the household's
    /// benefits (a credit carrying them would carry the rule's too), or that appear in a credit already counted for a benefit or
    /// in another open question than the credits being dismissed.
    /// </summary>
    private async Task<Func<string, IReadOnlySet<Guid>, string?>> KeywordGuardAsync(
        IReadOnlyList<ReviewItemDto> queue, CancellationToken cancellationToken)
    {
        // The matcher only uses a rule on a card that has its benefit, so the rules that matter are those
        // of the household's cards, open or closed, and the ones a person taught.
        var held = (await store.GetCardsAsync(cancellationToken))
            .SelectMany(card => card.Products.Select(assignment => assignment.ProductId))
            .Distinct()
            .SelectMany(catalog.BenefitsOf)
            .Select(benefit => benefit.Id)
            .ToHashSet(StringComparer.Ordinal);
        var rules = (await store.GetLearnedRulesAsync(cancellationToken))
            .Concat(catalog.Rules.Where(rule => held.Contains(rule.BenefitId)))
            .Select(rule => MerchantKey.Normalize(rule.Keyword))
            .Where(keyword => keyword.Length > 0)
            .Distinct()
            .ToArray();

        var counted = new List<string>();
        foreach (var transactionId in (await store.GetPeriodsAsync(null, cancellationToken))
                     .SelectMany(period => period.Usage)
                     .Where(entry => entry.TransactionId is not null)
                     .Select(entry => entry.TransactionId!.Value)
                     .Distinct())
        {
            if (await store.FindTransactionAsync(transactionId, cancellationToken) is { } transaction)
            {
                counted.Add(MerchantKey.Normalize(transaction.Description));
            }
        }

        var open = queue.Select(item => (item.TransactionId, Text: MerchantKey.Normalize(item.Description))).ToArray();

        return (keyword, dismissing) =>
        {
            if (keyword.Length < ShortestKeyword)
            {
                return "too short to be sure what else it would catch.";
            }

            if (rules.FirstOrDefault(rule => keyword.Contains(rule, StringComparison.Ordinal)) is { } rule)
            {
                return $"it contains \"{rule}\", which a benefit is matched by.";
            }

            if (counted.Any(text => text.Contains(keyword, StringComparison.Ordinal)))
            {
                return "a credit already counted for a benefit has it too.";
            }

            if (open.Any(item => !dismissing.Contains(item.TransactionId) && item.Text.Contains(keyword, StringComparison.Ordinal)))
            {
                return "another credit waiting for review has it too.";
            }

            return null;
        };
    }

    private async Task<ReviewItem> FindAsync(Guid reviewItemId, CancellationToken cancellationToken) =>
        await store.FindReviewItemAsync(reviewItemId, cancellationToken) ?? throw new NotFoundException("The review item");
}
