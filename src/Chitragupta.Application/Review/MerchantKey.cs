namespace Chitragupta.Application.Review;

/// <summary>
/// Who a statement line is from, as far as its text says: the first one or two words of
/// the description, without store numbers, ticket numbers, phone numbers, dates or the
/// city and state the bank appends. Lines with the same key are the same merchant.
/// </summary>
public static class MerchantKey
{
    private const int MostWords = 2;
    private const int SharedDigits = 3;

    private static readonly HashSet<string> States =
    [
        "AL", "AK", "AZ", "AR", "CA", "CO", "CT", "DE", "DC", "FL", "GA", "HI", "ID", "IL", "IN", "IA", "KS", "KY", "LA", "ME",
        "MD", "MA", "MI", "MN", "MS", "MO", "MT", "NE", "NV", "NH", "NJ", "NM", "NY", "NC", "ND", "OH", "OK", "OR", "PA", "RI",
        "SC", "SD", "TN", "TX", "UT", "VT", "VA", "WA", "WV", "WI", "WY",
    ];

    /// <summary>The description as the matcher compares it: upper case, single spaces.</summary>
    public static string Normalize(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

    public static string Of(string description)
    {
        var text = Normalize(description);

        // "SQ *BLUE BOTTLE", "TST* CAFE": the payment processor's prefix is not the merchant.
        if (text.IndexOf('*') is > 0 and <= 4 and var star && text[(star + 1)..].Trim().Length > 0)
        {
            text = text[(star + 1)..].Trim();
        }

        var tokens = text.Split(' ').ToList();

        // "... SEATTLE WA": a trailing state code, and the city before it.
        if (tokens.Count >= 3 && States.Contains(tokens[^1]))
        {
            tokens.RemoveRange(tokens.Count - 2, 2);
        }

        var words = new List<string>();
        foreach (var token in tokens)
        {
            var letters = Letters(token);
            if (letters.Length < token.Length)
            {
                // "BESTBUY807328845240", "AMERICAN0012395327131": the name, then a number glued to it.
                if (letters.Length >= 2)
                {
                    words.Add(letters);
                }

                break;
            }

            words.Add(token);
            if (words.Count == MostWords)
            {
                break;
            }
        }

        if (words.Count > 0)
        {
            return string.Join(' ', words);
        }

        var whole = Normalize(description);
        return whole.Length <= 20 ? whole : whole[..20].TrimEnd();
    }

    /// <summary>
    /// The words to skip from now on for a group of lines with the same key. When every line
    /// goes on with the same first digits right after the name, they are part of it: an
    /// airline's ticket refunds all start with its ticket code (\"UNITED 016…\",
    /// \"AMERICAN001…\"), which names them far more narrowly than \"UNITED\" or \"AMERICAN\".
    /// </summary>
    public static string KeywordFor(string key, IReadOnlyCollection<string> descriptions)
    {
        var rests = descriptions.Select(Normalize).Select(text => text.StartsWith(key, StringComparison.Ordinal) ? text[key.Length..] : null).ToArray();
        if (rests.Length < 2 || rests.Any(rest => rest is null))
        {
            return key;
        }

        var prefixes = rests.Select(rest => LeadingDigits(rest!)).Distinct().ToArray();
        return prefixes is [var shared] && shared.Trim().Length == SharedDigits ? key + shared : key;
    }

    /// <summary>A separator, if any, and the first three digits after it, when the text starts that way.</summary>
    private static string LeadingDigits(string rest)
    {
        var start = rest.StartsWith(' ') ? 1 : 0;
        var digits = new string(rest.Skip(start).TakeWhile(char.IsAsciiDigit).Take(SharedDigits).ToArray());
        return digits.Length == SharedDigits ? rest[..start] + digits : "";
    }

    private static string Letters(string token) =>
        new string(token.TakeWhile(character => character is (>= 'A' and <= 'Z') or '&' or '\'' or '-').ToArray()).TrimEnd('-', '\'');
}
