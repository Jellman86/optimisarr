using System.Globalization;
using Optimisarr.Core.Domain;

namespace Optimisarr.Core.Settings;

/// <summary>
/// A notification target that passed validation. <see cref="Url"/> is a chat rather than an address
/// for Telegram, and a null <see cref="Token"/> keeps the stored one.
/// </summary>
public sealed record ValidatedNotificationTarget(
    string Name,
    NotificationType Type,
    string Url,
    string? Token);

/// <summary>What makes a notification target acceptable, whether it is saved in Settings or restored from a backup.</summary>
public static class NotificationTargetValidator
{
    private const string TypeError = "Type must be one of Webhook, Discord, Telegram, Ntfy, or Apprise.";
    private const string HttpUrlError = "URL must be an absolute http(s) URL.";
    private const string TelegramChatIdError = "Telegram chat ID must be a numeric ID or an @channel username.";
    private const string TelegramTokenRequired = "A valid Telegram bot token is required.";
    private const string TelegramTokenError =
        "Telegram bot token must look like the one BotFather gives, e.g. 123456:ABC-def.";

    /// <summary>
    /// A backup may have had its secrets removed, so a Telegram target without a token is restored
    /// as it is and keeps any token already stored.
    /// </summary>
    public static IntegrationValidation<ValidatedNotificationTarget> Validate(NotificationTargetSnapshot snapshot) =>
        Validate(snapshot.Name, snapshot.Type, snapshot.Url, snapshot.Token, requireTelegramToken: false);

    public static IntegrationValidation<ValidatedNotificationTarget> Validate(
        string? name, string? type, string? url, string? token, bool requireTelegramToken)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(name))
        {
            errors.Add(IntegrationRules.NameRequired);
        }

        var destination = string.Empty;
        var secret = IntegrationRules.ReadSecret(token);
        // What a destination and token must look like depends on the provider, so an unknown one ends here.
        if (!DefinedEnum.TryParse<NotificationType>(type, out var parsedType))
        {
            errors.Add(TypeError);
        }
        else if (parsedType == NotificationType.Telegram)
        {
            if (!TryReadTelegramChatId(url, out destination))
            {
                errors.Add(TelegramChatIdError);
            }

            if (secret is null && requireTelegramToken)
            {
                errors.Add(TelegramTokenRequired);
            }
            else if (secret is not null && !IsTelegramBotToken(secret))
            {
                errors.Add(TelegramTokenError);
            }
        }
        else if (!IntegrationRules.TryReadHttpUrl(url, out destination))
        {
            errors.Add(HttpUrlError);
        }

        return errors.Count > 0
            ? new(null, errors)
            : new(new(name!.Trim(), parsedType, destination, secret), []);
    }

    /// <summary>
    /// The token to store when a target changes. Blank keeps the stored one only on the same provider,
    /// so a Telegram bot token is never sent to a webhook as its bearer token.
    /// </summary>
    public static string? ResolveTokenForUpdate(
        NotificationType storedType, string? storedToken, NotificationType newType, string? newToken) =>
        newToken ?? (storedType == newType ? storedToken : null);

    private static bool IsTelegramBotToken(string token)
    {
        var separator = token.IndexOf(':');
        return separator > 0
            && separator < token.Length - 1
            && token[..separator].All(char.IsAsciiDigit)
            && token[(separator + 1)..].All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-');
    }

    private static bool TryReadTelegramChatId(string? value, out string chatId)
    {
        chatId = value?.Trim() ?? string.Empty;
        if (long.TryParse(chatId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numericId))
        {
            return numericId != 0;
        }

        return chatId.Length is >= 6 and <= 33
            && chatId[0] == '@'
            && chatId[1..].All(character => char.IsAsciiLetterOrDigit(character) || character == '_');
    }
}
