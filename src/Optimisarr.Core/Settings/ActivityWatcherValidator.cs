using Optimisarr.Core.Domain;

namespace Optimisarr.Core.Settings;

/// <summary>An activity watcher that passed validation. A null <see cref="ApiToken"/> keeps the stored one.</summary>
public sealed record ValidatedActivityWatcher(
    string Name,
    ActivityWatcherType Type,
    string BaseUrl,
    string? ApiToken);

/// <summary>What makes an activity watcher acceptable, whether it is saved in Settings or restored from a backup.</summary>
public static class ActivityWatcherValidator
{
    private const string TypeError = "Type must be one of Plex, Jellyfin, or Emby.";
    private const string BaseUrlError = "Base URL must be an absolute http(s) URL, e.g. http://192.168.1.10:32400.";

    public static IntegrationValidation<ValidatedActivityWatcher> Validate(ActivityWatcherSnapshot snapshot) =>
        Validate(snapshot.Name, snapshot.Type, snapshot.BaseUrl, snapshot.ApiToken);

    public static IntegrationValidation<ValidatedActivityWatcher> Validate(
        string? name, string? type, string? baseUrl, string? apiToken)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(name))
        {
            errors.Add(IntegrationRules.NameRequired);
        }

        if (!DefinedEnum.TryParse<ActivityWatcherType>(type, out var parsedType))
        {
            errors.Add(TypeError);
        }

        if (!IntegrationRules.TryReadHttpUrl(baseUrl, out var url))
        {
            errors.Add(BaseUrlError);
        }

        return errors.Count > 0
            ? new(null, errors)
            : new(new(name!.Trim(), parsedType, url, IntegrationRules.ReadSecret(apiToken)), []);
    }
}
