namespace Chitragupta.Application.Review;

/// <summary>
/// One "not a benefit" decision about several credits at once, kept so it can be taken back:
/// the transactions it marked, and the ignore keywords it added that were not there before.
/// </summary>
public sealed record DismissalBatch(Guid Id, DateTimeOffset At, IReadOnlyList<Guid> TransactionIds, IReadOnlyList<string> Keywords);
