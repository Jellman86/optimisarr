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

        // A name used once on each side is enough, so an entry can change its provider or address.
        // Where a name repeats the provider has to settle it, and where that repeats too, the address.
        return imported.Select(entry =>
            OnlyOne(other => other.Name == entry.Name)
            ?? OnlyOne(other => (other.Name, other.Provider) == (entry.Name, entry.Provider))
            ?? NextIdentical(entry)).ToList();

        int? OnlyOne(Func<IntegrationIdentity, bool> matches) =>
            imported.Count(matches) == 1 && saved.Count(matches) == 1 ? IndexOfSaved(matches) : null;

        // Exact copies share an address, so it does not matter which entry updates which.
        int? NextIdentical(IntegrationIdentity entry)
        {
            for (var i = 0; i < saved.Count; i++)
            {
                if (saved[i] == entry && updated.Add(i))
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
    /// The secret to store for a watcher or manager. An entry without one keeps the stored secret,
    /// unless it now names a different service at a different address, which has no claim to it.
    /// </summary>
    public static string? ResolveSecret(
        string? storedSecret, string? importedSecret, IntegrationIdentity saved, IntegrationIdentity imported) =>
        importedSecret
        ?? (saved.Provider == imported.Provider || saved.Address == imported.Address ? storedSecret : null);
}
