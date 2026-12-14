using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Chitragupta.Infrastructure.Feeds.SimpleFin;

/// <summary>
/// Turns a refused /accounts request into a message a person can act on. The Bridge often
/// says why in the body (a quota warning, a disabled token, a bad parameter), and its docs ask
/// apps to show those words, so they are kept. The body is treated as untrusted: only a short
/// prose excerpt survives, and anything shaped like a URL, a credential or a token is taken out.
/// </summary>
internal static partial class BridgeRefusal
{
    // Enough for any message the Bridge sends; a body is never read in full.
    private const int MaxBodyBytes = 4096;
    private const int MaxMessageLength = 300;

    public static async Task<string> DescribeAsync(
        HttpResponseMessage response, AuthenticationHeaderValue credentials, CancellationToken cancellationToken)
    {
        string? said;
        try
        {
            said = Excerpt(await ReadStartAsync(response.Content, cancellationToken), credentials);
        }
        catch (Exception failure) when (failure is HttpRequestException or IOException or DecoderFallbackException
            || (failure is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            said = null;
        }

        return Describe(response.StatusCode, said);
    }

    internal static string Describe(HttpStatusCode status, string? said)
    {
        var code = (int)status;
        var quoted = said is null ? "" : $" It said: \"{said}\"";
        return status switch
        {
            HttpStatusCode.Forbidden when said is null =>
                "The SimpleFIN Bridge refused the request (403) without saying why. If the app connection still shows "
                + "Active in the Bridge, it was not revoked; the Bridge may be limiting requests, so wait for the next sync. "
                + "If it shows Disabled, create a new app connection.",
            HttpStatusCode.Forbidden => $"The SimpleFIN Bridge refused the request (403).{quoted}",
            HttpStatusCode.PaymentRequired => $"The SimpleFIN Bridge says the subscription needs payment (402).{quoted}",
            _ => $"The SimpleFIN Bridge answered {code}.{quoted}",
        };
    }

    /// <summary>
    /// The Bridge's own words from a refusal body, or null when it gave none worth showing.
    /// JSON bodies give their messages; plain text and HTML give their text.
    /// </summary>
    internal static string? Excerpt(string body, AuthenticationHeaderValue credentials)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        var text = FromJson(body) ?? StripTags(body);
        text = Redact(text, credentials);
        text = Whitespace().Replace(text, " ").Trim();
        if (text.Length == 0 || !text.Any(char.IsLetter))
        {
            return null;
        }

        return text.Length <= MaxMessageLength ? text : text[..(MaxMessageLength - 1)].TrimEnd() + "…";
    }

    private static async Task<string> ReadStartAsync(HttpContent content, CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        var buffer = new byte[MaxBodyBytes];
        var read = 0;
        int got;
        while (read < buffer.Length && (got = await stream.ReadAsync(buffer.AsMemory(read), cancellationToken)) > 0)
        {
            read += got;
        }

        return Encoding.UTF8.GetString(buffer, 0, read);
    }

    private static string? FromJson(string body)
    {
        var trimmed = body.TrimStart();
        if (!trimmed.StartsWith('{') && !trimmed.StartsWith('['))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(trimmed);
            var messages = Messages(document.RootElement).Distinct().ToArray();
            // A JSON body with nothing readable in it says nothing; its raw text would only be noise.
            return messages.Length == 0 ? "" : string.Join("; ", messages);
        }
        catch (JsonException)
        {
            // Cut short at the read limit, or not JSON after all: read it as text.
            return null;
        }
    }

    private static IEnumerable<string> Messages(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                yield return element.GetString()!;
                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray().SelectMany(Messages))
                {
                    yield return item;
                }

                break;
            case JsonValueKind.Object:
                // Protocol v2 uses errlist of { code, msg }; v1 used errors of strings; other
                // services use error, message or detail.
                foreach (var name in new[] { "errlist", "errors", "msg", "message", "error", "detail" })
                {
                    if (element.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.String or JsonValueKind.Array or JsonValueKind.Object)
                    {
                        foreach (var item in Messages(value))
                        {
                            yield return item;
                        }
                    }
                }

                break;
        }
    }

    private static string StripTags(string body) => WebUtility.HtmlDecode(Tags().Replace(body, " "));

    /// <summary>
    /// The request carried the credentials in a header, not in the URL, so a body should never
    /// hold them. This is the second line of defence in case one ever echoes them back.
    /// </summary>
    private static string Redact(string text, AuthenticationHeaderValue credentials)
    {
        // Shapes first, so a whole "user:secret@host" goes rather than leaving its host behind.
        text = Urls().Replace(text, "[link]");
        text = UserInfo().Replace(text, "[hidden]");
        foreach (var secret in Secrets(credentials))
        {
            text = text.Replace(secret, "[hidden]", StringComparison.OrdinalIgnoreCase);
        }

        return Tokens().Replace(text, "[hidden]");
    }

    private static IEnumerable<string> Secrets(AuthenticationHeaderValue credentials)
    {
        if (string.IsNullOrEmpty(credentials.Parameter))
        {
            yield break;
        }

        yield return credentials.Parameter;
        string pair;
        try
        {
            pair = Encoding.UTF8.GetString(Convert.FromBase64String(credentials.Parameter));
        }
        catch (FormatException)
        {
            yield break;
        }

        yield return pair;
        foreach (var part in pair.Split(':', 2).Where(part => part.Length >= 4))
        {
            yield return part;
            yield return Uri.EscapeDataString(part);
        }
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"<[^>]*>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"\b[a-z][a-z0-9+.-]*://\S+", RegexOptions.IgnoreCase)]
    private static partial Regex Urls();

    [GeneratedRegex(@"\S+:\S+@\S+")]
    private static partial Regex UserInfo();

    // Long runs of letters, digits and token punctuation read like keys, not prose.
    [GeneratedRegex(@"[A-Za-z0-9+/=_-]{24,}")]
    private static partial Regex Tokens();
}
