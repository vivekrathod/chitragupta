namespace Chitragupta.Contracts;

public sealed record AddPersonRequest(string Name);

/// <summary>Turns a new feed account into a card. Only the anniversary is required.</summary>
public sealed record ConfirmCardRequest(
    Guid PersonId, string ProductId, int AnniversaryMonth, int AnniversaryDay, DateOnly? OpenedOn, decimal? AnnualFee);

/// <summary>Adds a card that has no feed account, for issuers the Bridge is not connected to.</summary>
public sealed record AddCardRequest(
    Guid PersonId,
    string ProductId,
    DateOnly OpenedOn,
    int? AnniversaryMonth,
    int? AnniversaryDay,
    string? LastFour,
    decimal? AnnualFee);

public sealed record MapAccountRequest(Guid CardId);

public sealed record DismissAccountsRequest(IReadOnlyList<Guid> Ids);

public sealed record ChangeProductRequest(string ProductId, DateOnly On);

public sealed record CloseCardRequest(DateOnly On);

public sealed record UpdateCardRequest(int AnniversaryMonth, int AnniversaryDay, decimal? AnnualFee);

/// <summary>Says whose card it is. Allowed again later, to put right a wrong tap.</summary>
public sealed record AssignOwnerRequest(Guid PersonId);

/// <summary>Gives the day a card was opened. That ends its being an estimate.</summary>
public sealed record SetOpenedOnRequest(DateOnly OpenedOn);

/// <summary>Marks a period used by hand. No amount means everything that is left.</summary>
public sealed record UsePeriodRequest(decimal? Amount, string? Note);

/// <summary>Counts a credit for a benefit. A keyword also teaches a rule for next time.</summary>
public sealed record AssignReviewRequest(string BenefitId, string? Keyword);

/// <summary>Says a credit is not a benefit. A keyword also ignores similar descriptions from now on.</summary>
public sealed record DismissReviewRequest(string? IgnoreKeyword);

/// <summary>
/// Says several credits are not benefits at once, one group per merchant. A group's keyword is
/// skipped from now on, on every card. Only credits that matched nothing are accepted. A dry run
/// answers what would happen and changes nothing.
/// </summary>
public sealed record BulkDismissRequest(IReadOnlyList<BulkDismissGroup> Groups, bool DryRun = false);

public sealed record BulkDismissGroup(IReadOnlyList<Guid> ItemIds, string? Keyword);

/// <summary>Takes back a bulk dismissal: its credits return to the queue and its keywords are forgotten.</summary>
public sealed record UndoDismissalRequest(Guid BatchId);

/// <summary>Sets a miles or points balance by hand, as it stands now. The expiry day is optional.</summary>
public sealed record RecordBalanceRequest(Guid PersonId, string Program, long Amount, DateOnly? ExpiresOn);

/// <summary>Starts the approval for sending mail. The browser is sent back to this address afterwards.</summary>
public sealed record BeginEmailSignInRequest(string ReturnTo);

/// <summary>What the browser came back with from the approval.</summary>
public sealed record CompleteEmailSignInRequest(string State, string Code);
