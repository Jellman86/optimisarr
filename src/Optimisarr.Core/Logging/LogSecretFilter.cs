using System.Text.RegularExpressions;

namespace Optimisarr.Core.Logging;

/// <summary>
/// Removes secrets from a line before it is written. Values the server has stored are matched
/// exactly; anything else is matched by the shape a secret takes in a header, address or setting.
/// </summary>
public sealed partial class LogSecretFilter
{
    public const string Replacement = "[removed]";

    // Anything shorter is as likely to be an ordinary word as a credential.
    private const int ShortestKnownSecret = 8;

    private readonly string[] _known;

    public LogSecretFilter(IEnumerable<string?> known)
    {
        _known = known
            .Where(secret => secret?.Trim().Length >= ShortestKnownSecret)
            .SelectMany(secret => new[] { secret!.Trim(), Uri.EscapeDataString(secret.Trim()) })
            .Distinct(StringComparer.Ordinal)
            .OrderByDescending(secret => secret.Length)
            .ToArray();
    }

    public string Clean(string text)
    {
        foreach (var secret in _known) text = text.Replace(secret, Replacement, StringComparison.Ordinal);
        text = UserInfo().Replace(text, $"$1{Replacement}@");
        text = AuthorizationScheme().Replace(text, $"$1 {Replacement}");
        text = NamedValue().Replace(text, $"$1{Replacement}");
        return PairingCode().Replace(text, $"$1{Replacement}");
    }

    // A user name without a password counts too, as some services take a token there.
    [GeneratedRegex(@"(://)(?:[^/\s:@]*:[^/\s@]*|[^/?#\s:@]+)@", RegexOptions.CultureInvariant)]
    private static partial Regex UserInfo();

    // Bearer tokens are always credentials; Basic is only matched in an Authorization header so
    // ordinary titles such as "Basic Instinct" stay readable.
    [GeneratedRegex(@"(\bBearer|\bAuthorization\s*[:=]\s*Basic)\s+(?!\[removed\])[A-Za-z0-9._~+/=-]{8,}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AuthorizationScheme();

    // A name, then = or :, with optional JSON quoting. Requiring the separator keeps a title that
    // merely contains one of these words intact.
    [GeneratedRegex(@"((?<![A-Za-z])(?:x-plex-token|x-api-key|api[_-]?key|access[_-]?token|auth[_-]?token|token|password|passwd|secret|signature|sig)""?\s*[=:]\s*""?)(?!\[removed\])[^\s&""',;}]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NamedValue();

    [GeneratedRegex(@"(\bpairing (?:code|PIN)\D{0,12})\d{4,}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PairingCode();
}
