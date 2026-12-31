using Optimisarr.Core.Domain;
using Optimisarr.Core.Settings;
using Optimisarr.Data;

namespace Optimisarr.Api.Replacement;

/// <summary>A notification target shaped for the client. The token is never returned.</summary>
public sealed record NotificationTargetDto(
    int Id,
    string Name,
    string Type,
    string Url,
    bool HasToken,
    bool Enabled,
    bool NotifyOnReplacement,
    bool NotifyOnFailure,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    public static NotificationTargetDto From(NotificationTarget target) => new(
        target.Id,
        target.Name,
        target.Type.ToString(),
        target.Url,
        !string.IsNullOrEmpty(target.Token),
        target.Enabled,
        target.NotifyOnReplacement,
        target.NotifyOnFailure,
        target.CreatedAt,
        target.UpdatedAt);
}

public sealed record SaveNotificationTargetRequest(
    string? Name,
    string? Type,
    string? Url,
    string? Token,
    bool? Enabled,
    bool? NotifyOnReplacement,
    bool? NotifyOnFailure);

public sealed record ParsedNotificationTarget(
    string Name,
    NotificationType Type,
    string Url,
    string? Token,
    bool Enabled,
    bool NotifyOnReplacement,
    bool NotifyOnFailure);

public static class NotificationTargetRequestParser
{
    public static string? ResolveTokenForUpdate(
        NotificationType existingType,
        string? existingToken,
        ParsedNotificationTarget parsed) =>
        NotificationTargetValidator.ResolveTokenForUpdate(existingType, existingToken, parsed.Type, parsed.Token);

    public static bool TryParse(
        SaveNotificationTargetRequest request,
        out ParsedNotificationTarget parsed,
        out string? error,
        bool hasStoredTelegramToken = false)
    {
        parsed = null!;
        error = null;

        var validation = NotificationTargetValidator.Validate(
            request.Name, request.Type, request.Url, request.Token, requireTelegramToken: !hasStoredTelegramToken);
        if (!validation.IsValid)
        {
            error = validation.Errors[0];
            return false;
        }

        var target = validation.Value;
        parsed = new ParsedNotificationTarget(
            target.Name,
            target.Type,
            target.Url,
            target.Token,
            request.Enabled ?? true,
            request.NotifyOnReplacement ?? true,
            request.NotifyOnFailure ?? true);
        return true;
    }
}
