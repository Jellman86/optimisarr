using Optimisarr.Core.Activity;
using Optimisarr.Core.Domain;

namespace Optimisarr.Core.Settings;

/// <summary>
/// A Sonarr/Radarr connection that passed validation. A null <see cref="ApiKey"/> keeps the stored one.
/// </summary>
public sealed record ValidatedArrConnection(
    string Name,
    ArrConnectionType Type,
    string BaseUrl,
    string? ApiKey,
    ArrPathMapping? PathMapping);

/// <summary>What makes a Sonarr/Radarr connection acceptable, whether it is saved in Settings or restored from a backup.</summary>
public static class ArrConnectionValidator
{
    private const string TypeError = "Type must be one of Sonarr or Radarr.";
    private const string BaseUrlError = "Base URL must be an absolute http(s) URL, e.g. http://192.168.1.10:8989.";

    public static IntegrationValidation<ValidatedArrConnection> Validate(ArrConnectionSnapshot snapshot) =>
        Validate(
            snapshot.Name,
            snapshot.Type,
            snapshot.BaseUrl,
            snapshot.ApiKey,
            snapshot.RemotePathPrefix,
            snapshot.LocalPathPrefix);

    public static IntegrationValidation<ValidatedArrConnection> Validate(
        string? name,
        string? type,
        string? baseUrl,
        string? apiKey,
        string? remotePathPrefix,
        string? localPathPrefix)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(name))
        {
            errors.Add(IntegrationRules.NameRequired);
        }

        if (!DefinedEnum.TryParse<ArrConnectionType>(type, out var parsedType))
        {
            errors.Add(TypeError);
        }

        if (!IntegrationRules.TryReadHttpUrl(baseUrl, out var url))
        {
            errors.Add(BaseUrlError);
        }

        if (!ArrPathMappingRules.TryParse(remotePathPrefix, localPathPrefix, out var mapping))
        {
            errors.Add(ArrPathMappingRules.Error);
        }

        return errors.Count > 0
            ? new(null, errors)
            : new(new(name!.Trim(), parsedType, url, IntegrationRules.ReadSecret(apiKey), mapping), []);
    }
}
