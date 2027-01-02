namespace Optimisarr.Core.Settings;

/// <summary>What tells one saved integration from another. Names are the user's own and may repeat.</summary>
public readonly record struct IntegrationIdentity(string Name, string Provider, string Address);

/// <summary>
/// Decides which saved integration each entry of a backup updates. A wrong pairing would put one
/// service's stored token on another's address, so an entry that could mean more than one saved
/// integration is added as a new one and the saved ones are left as they are.
/// </summary>
public static class ImportedIntegrationMatcher
{
    /// <summary>
    /// For each imported entry, the index of the saved one it updates, or null to add it. No saved
    /// integration is updated by more than one entry.
    /// </summary>
    public static IReadOnlyList<int?> Match(
        IReadOnlyList<IntegrationIdentity> saved, IReadOnlyList<IntegrationIdentity> imported)
    {
        var updated = new HashSet<int>();

        // A name used once on each side still means the saved entry if its provider or its address is
        // corrected. If both changed, it is another service using the name.
        var matches = imported.Select(entry =>
            OnlyOne(other => other.Name == entry.Name) is { } index && IsSameAddress(saved[index], entry) ? index
            : OnlyOne(other => (other.Name, other.Provider) == (entry.Name, entry.Provider))
                ?? NextUnused(other => other == entry)).ToList();

        // Only once every exact address is taken, so a slash at the end never costs another entry its match.
        for (var i = 0; i < matches.Count; i++)
        {
            matches[i] ??= NextUnused(other =>
                (other.Name, other.Provider) == (imported[i].Name, imported[i].Provider) && IsSameAddress(other, imported[i]));
        }

        // Copies in the file may carry different tokens, so they take their rows in saved order, new ones
        // last. Importing the same file again then gives each row the same token.
        foreach (var copies in Enumerable.Range(0, imported.Count).GroupBy(i => imported[i]))
        {
            var inSavedOrder = copies.Select(i => matches[i]).OrderBy(index => index ?? int.MaxValue).ToList();
            foreach (var (i, index) in copies.Zip(inSavedOrder))
            {
                matches[i] = index;
            }
        }

        return matches;

        int? OnlyOne(Func<IntegrationIdentity, bool> matches) =>
            imported.Count(matches) == 1 && saved.Count(matches) == 1 ? IndexOfSaved(matches) : null;

        int? NextUnused(Func<IntegrationIdentity, bool> matches)
        {
            for (var i = 0; i < saved.Count; i++)
            {
                if (matches(saved[i]) && updated.Add(i))
                {
                    return i;
                }
            }

            return null;
        }

        int IndexOfSaved(Func<IntegrationIdentity, bool> matches) =>
            Enumerable.Range(0, saved.Count).First(i => matches(saved[i]));
    }

    /// <summary>
    /// The secret to store. An entry without one keeps the stored secret only for the same provider
    /// at the address it was saved for, so a file cannot send one service's credential to a
    /// different provider or server.
    /// </summary>
    public static string? ResolveSecret(
        string? storedSecret, string? importedSecret, IntegrationIdentity saved, IntegrationIdentity imported) =>
        importedSecret ?? (saved.Provider == imported.Provider && IsSameAddress(saved, imported) ? storedSecret : null);

    private static bool IsSameAddress(IntegrationIdentity saved, IntegrationIdentity imported) =>
        saved.Address.TrimEnd('/') == imported.Address.TrimEnd('/');
}
