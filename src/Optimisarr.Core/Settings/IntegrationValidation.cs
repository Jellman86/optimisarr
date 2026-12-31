using System.Diagnostics.CodeAnalysis;

namespace Optimisarr.Core.Settings;

/// <summary>
/// An integration as it may be stored, or every reason it may not be. A reason names the field at
/// fault and never repeats what was entered, because a URL or token can itself be the secret.
/// </summary>
public sealed record IntegrationValidation<T>(T? Value, IReadOnlyList<string> Errors)
    where T : class
{
    [MemberNotNullWhen(true, nameof(Value))]
    public bool IsValid => Value is not null;
}

/// <summary>The rules every integration shares, whichever provider it is.</summary>
internal static class IntegrationRules
{
    public const string NameRequired = "Name is required.";

    /// <summary>
    /// An absolute <c>http</c> or <c>https</c> address, returned trimmed. It asks for nothing more, as
    /// every address saved so far was held to this rule: a stricter one would refuse a backup, or an
    /// edit to an entry, that works today.
    /// </summary>
    public static bool TryReadHttpUrl(string? value, out string url)
    {
        url = value?.Trim() ?? string.Empty;
        return Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }

    /// <summary>The trimmed secret, or null for a blank one, which means "keep what is stored".</summary>
    public static string? ReadSecret(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
