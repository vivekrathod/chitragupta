using Chitragupta.Contracts;
using Chitragupta.Domain;

namespace Chitragupta.Application.Cards;

/// <summary>How a card's owner reads on a screen, and a guess at whose an ownerless card is.</summary>
public static class CardOwner
{
    /// <summary>The owner's name, or <see cref="CardDto.NoOwnerName"/> while nobody has said.</summary>
    public static string NameOf(Card card, IReadOnlyDictionary<Guid, Person> people) =>
        card.PersonId is { } id ? people.GetValueOrDefault(id)?.Name ?? "" : CardDto.NoOwnerName;

    /// <summary>
    /// A guess to put first in the picker, never applied by itself. Households tend to hold one of a
    /// product each, so when exactly one person is left who does not hold an open card of the same
    /// product, and somebody else does, the card is probably that person's. Otherwise there is no guess.
    /// </summary>
    public static (Guid PersonId, string Reason)? Suggest(Card card, IEnumerable<Person> people, IEnumerable<Card> cards)
    {
        var everyone = people.ToArray();
        var holders = cards
            .Where(other => other.Id != card.Id && !other.IsClosed && other.PersonId is not null
                && other.CurrentProductId == card.CurrentProductId)
            .Select(other => other.PersonId!.Value)
            .ToHashSet();
        var others = everyone.Where(person => !holders.Contains(person.Id)).ToArray();

        if (holders.Count == 0 || others.Length != 1)
        {
            return null;
        }

        var names = string.Join(" and ", everyone.Where(person => holders.Contains(person.Id)).Select(person => person.Name));
        return (others[0].Id, $"{names} already {(holders.Count == 1 ? "has" : "have")} this card");
    }
}
