namespace Optimisarr.Core.Settings;

/// <summary>
/// Reads an enum from text a person or file supplied. <see cref="Enum.TryParse{TEnum}(string, bool, out TEnum)"/>
/// alone accepts any number, so "999" would be stored as a value that does not exist and that an
/// import then refuses.
/// </summary>
public static class DefinedEnum
{
    public static bool TryParse<T>(string? value, out T parsed)
        where T : struct, Enum =>
        Enum.TryParse(value, ignoreCase: true, out parsed) && Enum.IsDefined(parsed);
}
