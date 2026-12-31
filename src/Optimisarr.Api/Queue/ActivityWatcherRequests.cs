using Optimisarr.Core.Domain;
using Optimisarr.Core.Settings;
using Optimisarr.Data;

namespace Optimisarr.Api.Queue;

/// <summary>A watcher shaped for the client. The token is never returned — only whether one is set.</summary>
public sealed record ActivityWatcherDto(
    int Id,
    string Name,
    string Type,
    string BaseUrl,
    bool HasToken,
    bool Enabled,
    bool RefreshOnReplace,
    bool ShowViewerNames,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    public static ActivityWatcherDto From(ActivityWatcher watcher) => new(
        watcher.Id,
        watcher.Name,
        watcher.Type.ToString(),
        watcher.BaseUrl,
        !string.IsNullOrEmpty(watcher.ApiToken),
        watcher.Enabled,
        watcher.RefreshOnReplace,
        watcher.ShowViewerNames,
        watcher.CreatedAt,
        watcher.UpdatedAt);
}

public sealed record SaveActivityWatcherRequest(
    string? Name,
    string? Type,
    string? BaseUrl,
    string? ApiToken,
    bool? Enabled,
    bool? RefreshOnReplace = null,
    bool? ShowViewerNames = null);

public sealed record ParsedActivityWatcher(
    string Name,
    ActivityWatcherType Type,
    string BaseUrl,
    string? ApiToken,
    bool Enabled,
    bool RefreshOnReplace,
    // Null when the request did not say, so an update keeps the stored choice.
    bool? ShowViewerNames);

public static class ActivityWatcherRequestParser
{
    /// <summary>
    /// Validates a save request. A blank <c>ApiToken</c> is returned as null so the
    /// caller can decide to keep an existing secret on update rather than wiping it.
    /// </summary>
    public static bool TryParse(
        SaveActivityWatcherRequest request,
        out ParsedActivityWatcher parsed,
        out string? error)
    {
        parsed = null!;
        error = null;

        var validation = ActivityWatcherValidator.Validate(
            request.Name, request.Type, request.BaseUrl, request.ApiToken);
        if (!validation.IsValid)
        {
            error = validation.Errors[0];
            return false;
        }

        var watcher = validation.Value;
        parsed = new ParsedActivityWatcher(
            watcher.Name,
            watcher.Type,
            watcher.BaseUrl,
            watcher.ApiToken,
            request.Enabled ?? true,
            request.RefreshOnReplace ?? true,
            request.ShowViewerNames);
        return true;
    }
}
