using Optimisarr.Core.Settings;

namespace Optimisarr.Tests;

public sealed class ImportedIntegrationMatcherTests
{
    private static readonly IntegrationIdentity HookA = new("Alerts", "Webhook", "https://hooks/a");
    private static readonly IntegrationIdentity HookB = new("Alerts", "Webhook", "https://hooks/b");
    private static readonly IntegrationIdentity HookC = new("Alerts", "Webhook", "https://hooks/c");
    private static readonly IntegrationIdentity Chat = new("Alerts", "Telegram", "-100");

    [Fact]
    public void A_slash_at_the_end_is_the_same_address_unless_another_entry_has_it_exactly()
    {
        IntegrationIdentity At(string address) => new("Hook", "Webhook", address);

        Assert.Equal([0, 1], ImportedIntegrationMatcher.Match([At("https://h/a"), At("https://h/b")], [At("https://h/a/"), At("https://h/b")]));
        Assert.Equal([null, 0], ImportedIntegrationMatcher.Match([At("https://h/a"), At("https://h/b")], [At("https://h/a/"), At("https://h/a")]));
        Assert.Equal([1, 0], ImportedIntegrationMatcher.Match([At("https://h/a/"), At("https://h/a")], [At("https://h/a"), At("https://h/a/")]));
    }

    [Fact]
    public void A_name_used_once_on_each_side_matches_if_its_provider_or_address_is_unchanged()
    {
        Assert.Equal([1, null], Match([HookC with { Name = "Other" }, HookA], [HookB, HookC with { Name = "New" }]));
        Assert.Equal([0], Match([HookA], [HookA with { Provider = "Ntfy", Address = HookA.Address + "/" }]));
        Assert.Equal([null], Match([Chat], [HookB]));
    }

    [Fact]
    public void Entries_that_share_a_name_match_by_provider_in_any_order()
    {
        Assert.Equal([1, 0], Match([HookA, Chat], [Chat with { Address = "@channel" }, HookB]));
    }

    [Fact]
    public void Entries_that_share_a_name_and_provider_match_by_address_in_any_order()
    {
        Assert.Equal([1, 0], Match([HookA, HookB], [HookB, HookA]));
        Assert.Equal([0, null], Match([HookA], [HookA, HookB]));
        Assert.Equal([null, 0], Match([HookA], [HookB, HookA]));
    }

    [Fact]
    public void An_entry_that_could_be_more_than_one_saved_integration_is_added()
    {
        Assert.Equal([null], Match([HookA, HookB], [HookC]));
        Assert.Equal([0, null], Match([HookA, HookB], [HookA, HookC]));
        Assert.Equal([null, null], Match([HookA], [HookB, HookC]));
        Assert.Equal([null], Match([HookA, Chat], [HookA with { Provider = "Ntfy" }]));
    }

    [Fact]
    public void Exact_copies_each_update_a_different_saved_integration()
    {
        Assert.Equal([0, 1, null], Match([HookA, HookA], [HookA, HookA, HookA]));
    }

    [Fact]
    public void Entries_the_file_repeats_take_their_saved_integrations_in_order_with_new_ones_last()
    {
        var hookASlash = HookA with { Address = HookA.Address + "/" };

        Assert.Equal([0, 1], Match([HookA, hookASlash], [hookASlash, hookASlash]));
        Assert.Equal([0, 1, null], Match([HookA, hookASlash], [hookASlash, hookASlash, hookASlash]));
    }

    [Fact]
    public void Names_are_compared_exactly_as_they_are_saved()
    {
        Assert.Equal([null], Match([HookA], [HookA with { Name = "alerts" }]));
    }

    [Fact]
    public void No_saved_integration_is_updated_twice_and_importing_again_changes_nothing()
    {
        IntegrationIdentity[] all = [HookA, HookA with { Address = HookA.Address + "/" }, HookB, Chat];
        var lists = Enumerable.Range(0, 4).SelectMany(length => Lists(all, length)).ToList();

        Assert.All(lists.SelectMany(_ => lists, (saved, imported) => (saved, imported)), pair =>
        {
            var used = Match(pair.saved, pair.imported).OfType<int>().ToList();
            Assert.Equal(used.Distinct(), used);

            // The same rows, not just equal lists: a swap between copies would move their tokens.
            var (after, rows) = Import(pair.saved, pair.imported);
            Assert.Equal(rows, Import(after, pair.imported).Rows);
        });

        static (IntegrationIdentity[] After, int[] Rows) Import(IntegrationIdentity[] saved, IntegrationIdentity[] imported)
        {
            var after = saved.ToList();
            var rows = new List<int>();
            foreach (var (entry, match) in imported.Zip(Match(saved, imported)))
            {
                if (match is { } index)
                {
                    after[index] = entry;
                }
                else
                {
                    after.Add(entry);
                }

                rows.Add(match ?? after.Count - 1);
            }

            return ([.. after], [.. rows]);
        }
    }

    [Theory]
    [InlineData("Webhook", "https://hooks/a", "imported", "imported")]
    [InlineData("Webhook", "https://hooks/a/", null, "stored")]
    [InlineData("Ntfy", "https://hooks/a", null, null)]
    [InlineData("Ntfy", "https://hooks/a", "imported", "imported")]
    [InlineData("Webhook", "https://hooks/b", null, null)]
    [InlineData("Webhook", "https://hooks/A", null, null)]
    public void A_stored_secret_stays_only_with_its_provider_and_address(
        string provider, string address, string? imported, string? expected)
    {
        Assert.Equal(expected, ImportedIntegrationMatcher.ResolveSecret(
            "stored", imported, HookA, new IntegrationIdentity("Alerts", provider, address)));
    }

    private static IEnumerable<IntegrationIdentity[]> Lists(IntegrationIdentity[] choices, int length) =>
        length == 0
            ? [[]]
            : Lists(choices, length - 1).SelectMany(_ => choices, (head, last) => (IntegrationIdentity[])[.. head, last]);

    private static IReadOnlyList<int?> Match(IntegrationIdentity[] saved, IntegrationIdentity[] imported) =>
        ImportedIntegrationMatcher.Match(saved, imported);
}
