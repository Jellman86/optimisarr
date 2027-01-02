using Optimisarr.Api.Library;
using Optimisarr.Api.Queue;
using Optimisarr.Api.Replacement;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Settings;

namespace Optimisarr.Tests;

/// <summary>
/// Every case is saved through the REST parser and imported through the snapshot validator, so the
/// two can never disagree about which integrations are acceptable.
/// </summary>
public sealed class IntegrationSaveAndImportTests
{
    private const string BotToken = "123456:ABC_def-123";

    public static TheoryData<string> AcceptedAddresses => new()
    {
        "http://192.168.1.10:32400",
        "https://media.example.com/base/path/",
        "HTTP://MEDIA:8096",
        "  http://media:8096  ",
        "\thttp://media:8096\r\n",
        "\n  https://media.example.com/base/path/  \t",
        "http://[::1]:8096/jellyfin",
        "http://media_server:8096",
        "https://user:password@media.example.com",
        // Accepted, and escaped when requested, since these integrations were added.
        "http://ntfy.example.com/my topic",
        "http://media:0"
    };

    public static TheoryData<string?> RefusedAddresses => new()
    {
        null,
        "",
        "   ",
        "media:8096",
        "192.168.1.10",
        "/relative/path",
        "http://",
        "http:///no-host",
        "http://two words:8096",
        "http://media\r\nX-Injected: 1",
        "https://tok\nen@media.example:8096",
        "https://tok\ren@media.example:8096",
        "https://tok\ten@media.example:8096",
        "https://user:pa\nss@media.example:8096",
        "http://media:8096/path\nmore",
        "http://media:8096/\0",
        "\0http://media:8096",
        "ftp://media",
        "file:///etc/hosts",
        "javascript:alert(1)",
        "-1001234567890",
        "@optimisarr_alerts"
    };

    [Theory]
    [MemberData(nameof(AcceptedAddresses))]
    public void Every_http_integration_saves_and_imports_an_http_address(string address)
    {
        foreach (var type in Enum.GetNames<ActivityWatcherType>())
        {
            AssertWatcher(type, address, accepted: true);
        }

        foreach (var type in Enum.GetNames<ArrConnectionType>())
        {
            AssertArr(type, address, accepted: true);
        }

        foreach (var type in Enum.GetNames<NotificationType>().Except([nameof(NotificationType.Telegram)]))
        {
            AssertTarget(type, address, token: null, accepted: true);
        }
    }

    [Theory]
    [MemberData(nameof(RefusedAddresses))]
    public void Every_http_integration_refuses_anything_else_and_names_the_field(string? address)
    {
        foreach (var type in Enum.GetNames<ActivityWatcherType>())
        {
            AssertWatcher(type, address, accepted: false, "Base URL");
        }

        foreach (var type in Enum.GetNames<ArrConnectionType>())
        {
            AssertArr(type, address, accepted: false, "Base URL");
        }

        foreach (var type in Enum.GetNames<NotificationType>().Except([nameof(NotificationType.Telegram)]))
        {
            AssertTarget(type, address, token: null, accepted: false, "URL");
        }
    }

    [Theory]
    [InlineData("123456789")]
    [InlineData("-1001234567890")]
    [InlineData("+123456")]
    [InlineData("  -1001234567890  ")]
    [InlineData("@abcde")]
    [InlineData("@optimisarr_alerts")]
    [InlineData("@abcdefghijklmnopqrstuvwxyz_01234")]
    public void Telegram_saves_and_imports_a_chat_id_or_channel_name(string chat) =>
        AssertTarget("Telegram", chat, BotToken, accepted: true);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("-0")]
    [InlineData("99999999999999999999")]
    [InlineData("optimisarr_alerts")]
    [InlineData("@abcd")]
    [InlineData("@abcdefghijklmnopqrstuvwxyz_012345")]
    [InlineData("@bad-name")]
    [InlineData("https://t.me/optimisarr_alerts")]
    public void Telegram_refuses_any_other_destination(string? chat) =>
        AssertTarget("Telegram", chat, BotToken, accepted: false, "Telegram chat ID");

    [Theory]
    [InlineData("REDACTED")]
    [InlineData(":ABC")]
    [InlineData("123456:")]
    [InlineData("123456:bad/token")]
    [InlineData("123456:two:colons")]
    public void Telegram_refuses_a_malformed_bot_token(string token) =>
        AssertTarget("Telegram", "-1001234567890", token, accepted: false, "Telegram bot token");

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Lidarr")]
    [InlineData("999")]
    [InlineData("-1")]
    public void A_type_that_does_not_exist_is_refused(string? type)
    {
        AssertWatcher(type, "http://media:8096", accepted: false, "Type");
        AssertArr(type, "http://media:8096", accepted: false, "Type");
        AssertTarget(type, "http://media:8096", token: null, accepted: false, "Type");
    }

    [Fact]
    public void An_import_reports_every_fault_with_the_position_of_the_entry()
    {
        var result = ConfigSnapshotValidator.Validate(
            Empty() with
            {
                ActivityWatchers =
                [
                    new ActivityWatcherSnapshot("Plex", "Plex", "http://plex:32400", true, true),
                    new ActivityWatcherSnapshot(" ", "Kodi", "plex", true, true)
                ],
                NotificationTargets = [new NotificationTargetSnapshot("", "Telegram", "0", true, true, true, "REDACTED")],
                ArrConnections = [new ArrConnectionSnapshot("", "Lidarr", "sonarr", true, RemotePathPrefix: "/tv")]
            },
            new HashSet<string>());

        Assert.Equal(
            [
                "Activity watcher #2: Name is required.",
                "Activity watcher #2: Type must be one of Plex, Jellyfin, or Emby.",
                "Activity watcher #2: Base URL must be an absolute http(s) URL, e.g. http://192.168.1.10:32400.",
                "Notification target #1: Name is required.",
                "Notification target #1: Telegram chat ID must be a numeric ID or an @channel username.",
                "Notification target #1: Telegram bot token must look like the one BotFather gives, e.g. 123456:ABC-def.",
                "Sonarr/Radarr connection #1: Name is required.",
                "Sonarr/Radarr connection #1: Type must be one of Sonarr or Radarr.",
                "Sonarr/Radarr connection #1: Base URL must be an absolute http(s) URL, e.g. http://192.168.1.10:8989.",
                "Sonarr/Radarr connection #1: A path mapping needs both folders: where the manager sees the library, and where Optimisarr sees it, each a full path."
            ],
            result.Errors);
    }

    [Fact]
    public void No_reason_repeats_a_token_a_key_or_an_address_that_may_carry_one()
    {
        const string secret = "s3cr3t";
        var watcher = new SaveActivityWatcherRequest("", secret, $"ftp://{secret}@plex", secret, true);
        var arr = new SaveArrConnectionRequest("", secret, $"ftp://{secret}@sonarr", secret, true, RemotePathPrefix: secret);
        var webhook = new SaveNotificationTargetRequest("Hook", "Webhook", $"ftp://hooks/{secret}", secret, true, true, true);
        var telegram = new SaveNotificationTargetRequest("Chat", "Telegram", secret, secret, true, true, true);

        Assert.False(ActivityWatcherRequestParser.TryParse(watcher, out _, out var watcherError));
        Assert.False(ArrConnectionRequestParser.TryParse(arr, out _, out var arrError));
        Assert.False(NotificationTargetRequestParser.TryParse(webhook, out _, out var webhookError));
        Assert.False(NotificationTargetRequestParser.TryParse(telegram, out _, out var telegramError));
        var imported = ConfigSnapshotValidator.Validate(
            Empty() with
            {
                ActivityWatchers = [new ActivityWatcherSnapshot("", secret, $"ftp://{secret}@plex", true, true, secret)],
                NotificationTargets =
                [
                    new NotificationTargetSnapshot("Hook", "Webhook", $"ftp://hooks/{secret}", true, true, true, secret),
                    new NotificationTargetSnapshot("Chat", "Telegram", secret, true, true, true, secret),
                    new NotificationTargetSnapshot("Other", secret, secret, true, true, true, secret)
                ],
                ArrConnections = [new ArrConnectionSnapshot("", secret, $"ftp://{secret}@sonarr", true, secret, RemotePathPrefix: secret)]
            },
            new HashSet<string>());

        Assert.False(imported.IsValid);
        Assert.All(
            imported.Errors.Concat([watcherError!, arrError!, webhookError!, telegramError!]),
            error => Assert.DoesNotContain(secret, error));
    }

    private static void AssertWatcher(string? type, string? address, bool accepted, string? field = null)
    {
        var saved = ActivityWatcherRequestParser.TryParse(
            new SaveActivityWatcherRequest("Name", type, address, null, true), out var parsed, out var error);
        var imported = ConfigSnapshotValidator.Validate(
            Empty() with { ActivityWatchers = [new ActivityWatcherSnapshot("Name", type!, address!, true, true)] },
            new HashSet<string>());

        AssertAgree("Activity watcher", accepted, field, saved, error, imported);
        Assert.Equal(accepted ? address!.Trim() : null, parsed?.BaseUrl);
    }

    private static void AssertArr(string? type, string? address, bool accepted, string? field = null)
    {
        var saved = ArrConnectionRequestParser.TryParse(
            new SaveArrConnectionRequest("Name", type, address, null, true), out var parsed, out var error);
        var imported = ConfigSnapshotValidator.Validate(
            Empty() with { ArrConnections = [new ArrConnectionSnapshot("Name", type!, address!, true)] },
            new HashSet<string>());

        AssertAgree("Sonarr/Radarr connection", accepted, field, saved, error, imported);
        Assert.Equal(accepted ? address!.Trim() : null, parsed?.BaseUrl);
    }

    private static void AssertTarget(string? type, string? destination, string? token, bool accepted, string? field = null)
    {
        var saved = NotificationTargetRequestParser.TryParse(
            new SaveNotificationTargetRequest("Name", type, destination, token, true, true, true), out var parsed, out var error);
        var imported = ConfigSnapshotValidator.Validate(
            Empty() with { NotificationTargets = [new NotificationTargetSnapshot("Name", type!, destination!, true, true, true, token)] },
            new HashSet<string>());

        AssertAgree("Notification target", accepted, field, saved, error, imported);
        Assert.Equal(accepted ? destination!.Trim() : null, parsed?.Url);
    }

    private static void AssertAgree(
        string kind, bool accepted, string? field, bool saved, string? error, ConfigValidationResult imported)
    {
        Assert.Equal(accepted, saved);
        Assert.Equal(accepted, imported.IsValid);
        if (accepted)
        {
            return;
        }

        Assert.StartsWith(field!, error);
        Assert.Equal($"{kind} #1: {error}", Assert.Single(imported.Errors));
    }

    private static ConfigSnapshot Empty() => new(
        ConfigSnapshot.CurrentVersion, DateTimeOffset.UnixEpoch, new Dictionary<string, string>(), [], [], [], []);
}
