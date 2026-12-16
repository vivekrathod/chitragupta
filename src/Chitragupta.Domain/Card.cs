namespace Chitragupta.Domain;

/// <summary>
/// One card account, normally of one person. It keeps its own identity when the feed's account
/// id changes, and through a product change on the same account. A card found in a feed does
/// not say whose it is, so it has no owner until a person says (<see cref="NeedsOwner"/>), and
/// the date it was opened can be an estimate until a person sets or confirms it.
/// </summary>
public sealed class Card
{
    private readonly List<ProductAssignment> _products = [];

    public Card(
        Guid id, Guid? personId, string productId, DateOnly openedOn, Anniversary anniversary, string? lastFour = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(productId);
        if (lastFour is not null)
        {
            RequireFourDigits(lastFour);
        }

        Id = id;
        PersonId = personId;
        OpenedOn = openedOn;
        Anniversary = anniversary;
        LastFour = lastFour;
        _products.Add(new ProductAssignment(productId, openedOn));
    }

    public Guid Id { get; }

    /// <summary>Whose card it is, or null while nobody has said. The feed never tells.</summary>
    public Guid? PersonId { get; private set; }

    public bool NeedsOwner => PersonId is null;

    public string? LastFour { get; private set; }

    public DateOnly OpenedOn { get; private set; }

    /// <summary>
    /// True while <see cref="OpenedOn"/> (and an anniversary taken from it) is a guess, made from
    /// the first transaction a feed showed. It stays until a person sets or confirms the date.
    /// </summary>
    public bool OpenedOnEstimated { get; private set; }

    public DateOnly? ClosedOn { get; private set; }

    /// <summary>The start of the cardmember year. It survives a product change.</summary>
    public Anniversary Anniversary { get; private set; }

    /// <summary>What this card is actually charged a year, when it differs from the product's list fee.</summary>
    public Money? AnnualFeeOverride { get; private set; }

    public IReadOnlyList<ProductAssignment> Products => _products;

    public string CurrentProductId => _products[^1].ProductId;

    public bool IsClosed => ClosedOn is not null;

    /// <summary>The digits the feed shows for this card, learned when an account is linked to it.</summary>
    public void RecordLastFour(string lastFour)
    {
        RequireFourDigits(lastFour);
        LastFour = lastFour;
    }

    private static void RequireFourDigits(string lastFour)
    {
        if (lastFour.Length != 4 || !lastFour.All(char.IsAsciiDigit))
        {
            throw new ArgumentException("Last four must be exactly four digits.", nameof(lastFour));
        }
    }

    /// <summary>Rebuilds a stored card with its product history.</summary>
    public static Card Restore(
        Guid id,
        Guid? personId,
        string? lastFour,
        DateOnly openedOn,
        DateOnly? closedOn,
        Anniversary anniversary,
        Money? annualFeeOverride,
        IEnumerable<ProductAssignment> products,
        bool openedOnEstimated = false)
    {
        var ordered = products.OrderBy(assignment => assignment.From).ToArray();
        if (ordered.Length == 0)
        {
            throw new ArgumentException("A card needs at least one product.", nameof(products));
        }

        var card = new Card(id, personId, ordered[0].ProductId, openedOn, anniversary, lastFour)
        {
            ClosedOn = closedOn,
            AnnualFeeOverride = annualFeeOverride,
            OpenedOnEstimated = openedOnEstimated,
        };
        card._products.AddRange(ordered.Skip(1));
        return card;
    }

    /// <summary>A card a feed showed: nobody has said whose it is, and its opening date is a guess.</summary>
    public static Card Discovered(Guid id, string productId, DateOnly estimatedOpenedOn, Anniversary anniversary, string? lastFour) =>
        new(id, null, productId, estimatedOpenedOn, anniversary, lastFour) { OpenedOnEstimated = true };

    public void AssignOwner(Guid personId)
    {
        if (personId == Guid.Empty)
        {
            throw new ArgumentException("A card's owner must be a person.", nameof(personId));
        }

        PersonId = personId;
    }

    /// <summary>A person sets the date the card was opened. It is no longer an estimate.</summary>
    public void CorrectOpenedOn(DateOnly openedOn)
    {
        MoveOpenedOn(openedOn);
        OpenedOnEstimated = false;
    }

    /// <summary>A person says the date, as it stands, is right.</summary>
    public void ConfirmOpenedOn() => OpenedOnEstimated = false;

    /// <summary>
    /// More history showed an earlier first transaction. Only an estimate moves this way, and only
    /// earlier: a transaction cannot come before the card was opened.
    /// </summary>
    public void ReviseEstimate(DateOnly earlierOpenedOn)
    {
        if (OpenedOnEstimated && earlierOpenedOn < OpenedOn)
        {
            MoveOpenedOn(earlierOpenedOn);
        }
    }

    private void MoveOpenedOn(DateOnly openedOn)
    {
        if (_products.Count > 1 && openedOn >= _products[1].From)
        {
            throw new InvalidOperationException("The card cannot be opened on or after its first product change.");
        }

        if (ClosedOn is { } closedOn && openedOn > closedOn)
        {
            throw new InvalidOperationException("A card cannot be opened after it closed.");
        }

        OpenedOn = openedOn;
        _products[0] = _products[0] with { From = openedOn };
    }

    public void CorrectAnniversary(Anniversary anniversary) => Anniversary = anniversary;

    public void SetAnnualFee(Money? annualFee)
    {
        if (annualFee < Money.Zero)
        {
            throw new ArgumentException("An annual fee cannot be negative.", nameof(annualFee));
        }

        AnnualFeeOverride = annualFee;
    }

    /// <summary>The first day of the cardmember year that contains the date.</summary>
    public DateOnly CardmemberYearStart(DateOnly date) =>
        Anniversary.In(date.Year) <= date ? Anniversary.In(date.Year) : Anniversary.In(date.Year - 1);

    public void ChangeProduct(string productId, DateOnly on)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(productId);
        EnsureOpen();
        if (productId == CurrentProductId)
        {
            throw new InvalidOperationException($"The card is already on {productId}.");
        }

        if (on <= _products[^1].From)
        {
            throw new InvalidOperationException("A product change must come after the previous one.");
        }

        _products.Add(new ProductAssignment(productId, on));
    }

    public void Close(DateOnly on)
    {
        EnsureOpen();
        if (on < _products[^1].From)
        {
            throw new InvalidOperationException("A card cannot close before it opened or last changed product.");
        }

        ClosedOn = on;
    }

    /// <summary>The spans of days the card was on a product, in date order.</summary>
    public IReadOnlyList<DateRange> DaysOn(string productId)
    {
        var spans = new List<DateRange>();
        for (var index = 0; index < _products.Count; index++)
        {
            if (_products[index].ProductId != productId)
            {
                continue;
            }

            var lastDay = index + 1 < _products.Count
                ? _products[index + 1].From.AddDays(-1)
                : ClosedOn ?? DateOnly.MaxValue;
            spans.Add(new DateRange(_products[index].From, lastDay));
        }

        return spans;
    }

    private void EnsureOpen()
    {
        if (IsClosed)
        {
            throw new InvalidOperationException("The card is closed.");
        }
    }
}
