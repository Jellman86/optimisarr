using Optimisarr.Core.Logging;

namespace Optimisarr.Tests.Logging;

public sealed class LogSecretFilterTests
{
    private const string Known = "k3yTh4tIsKnown/with+chars=";
    private readonly LogSecretFilter _filter = new([Known, "short", "", "https://hooks.example/services/T0/B1/abcdef"]);

    [Theory]
    [InlineData("GET /library?X-Plex-Token=abc123def&x=1", "abc123def")]
    [InlineData("https://host/api?apikey=aaaa1111bbbb2222", "aaaa1111bbbb2222")]
    [InlineData("Authorization: Bearer eyJhbGciOi.J9.x-y_z", "eyJhbGciOi.J9.x-y_z")]
    [InlineData("authorization: Basic dXNlcjpwYXNz", "dXNlcjpwYXNz")]
    [InlineData("X-Api-Key: aaaa1111bbbb2222", "aaaa1111bbbb2222")]
    [InlineData("https://scott:hunter22@media.example/x", "hunter22")]
    [InlineData("https://aaaa1111bbbb2222@media.example/x", "aaaa1111bbbb2222")]
    [InlineData("https://aaaa1111bbbb2222:@media.example/x", "aaaa1111bbbb2222")]
    [InlineData("{\"token\":\"aaaa1111bbbb2222\",\"a\":1}", "aaaa1111bbbb2222")]
    [InlineData("password=hunter22 next", "hunter22")]
    [InlineData("pairing code 482913 issued", "482913")]
    [InlineData("posting to https://hooks.example/services/T0/B1/abcdef now", "abcdef")]
    public void Secrets_never_survive(string text, string secret)
    {
        var cleaned = _filter.Clean(text);
        Assert.DoesNotContain(secret, cleaned);
        Assert.Contains(LogSecretFilter.Replacement, cleaned);
    }

    [Fact]
    public void A_known_secret_is_removed_plain_and_url_encoded()
    {
        var cleaned = _filter.Clean($"a {Known} b {Uri.EscapeDataString(Known)} c");
        Assert.Equal($"a {LogSecretFilter.Replacement} b {LogSecretFilter.Replacement} c", cleaned);
    }

    [Theory]
    [InlineData("Quality 29: VMAF 90.6, target 90")]
    [InlineData("ffmpeg -i /data/Movies/Tokens of Love (2014)/film.mkv -c:v hevc_nvenc -cq 29")]
    [InlineData("Queued /data/Movies/Basic Instinct (1992)/Basic Instinct (1992).mkv")]
    [InlineData("a short sentence")]
    [InlineData("author: somebody")]
    [InlineData("GET https://media.example/@channel/x")]
    [InlineData("GET https://media.example?contact=a@b.example")]
    public void Ordinary_lines_are_left_alone(string text) => Assert.Equal(text, _filter.Clean(text));

    [Fact]
    public void Text_after_a_removed_secret_is_kept() =>
        Assert.EndsWith("&size=large failed with 401", _filter.Clean("https://h/x?token=abcdef123456&size=large failed with 401"));
}
