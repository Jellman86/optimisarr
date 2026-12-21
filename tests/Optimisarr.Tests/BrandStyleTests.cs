using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Optimisarr.Api.Library;
using Optimisarr.Core.Settings;
using Optimisarr.Data;

namespace Optimisarr.Tests;

public sealed class BrandStyleTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<OptimisarrDbContext> _options;

    public BrandStyleTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _options = new DbContextOptionsBuilder<OptimisarrDbContext>().UseSqlite(_connection).Options;
        using var db = new OptimisarrDbContext(_options);
        db.Database.EnsureCreated();
    }

    [Theory]
    [InlineData("stellar")]
    [InlineData("neon")]
    public async Task A_legacy_backup_value_is_normalised_on_the_next_write(string stored)
    {
        await using var db = new OptimisarrDbContext(_options);
        db.AppSettings.Add(new AppSetting { Key = SettingKeys.BrandStyle, Value = stored, UpdatedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        await new SettingsStore(db).SaveCurrentBrandAsync(CancellationToken.None);
        Assert.Equal("pulse", await db.AppSettings.AsNoTracking().Select(row => row.Value).SingleAsync());
    }

    [Theory]
    [InlineData("stellar")]
    [InlineData("PULSE")]
    [InlineData("Frame-Stack")]
    [InlineData("Precession")]
    public void Legacy_wire_names_are_accepted_without_regard_to_case(string wire) =>
        Assert.True(BrandStyles.IsKnown(wire));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1")]
    [InlineData("galaxy")]
    public void Anything_else_is_not_a_brand(string? wire) => Assert.False(BrandStyles.IsKnown(wire));

    [Fact]
    public void The_brand_travels_with_a_settings_backup() =>
        Assert.Contains(SettingKeys.BrandStyle, SettingsStore.PortableSettingKeys);

    public void Dispose() => _connection.Dispose();
}

[Collection(TokenedApiCollection.Name)]
public sealed class BrandStyleEndpointTests(AdminTokenAuthEndpointTests.TokenedApi api)
{
    private HttpClient Admin()
    {
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", AdminTokenAuthEndpointTests.TokenedApi.Token);
        return client;
    }

    [Theory]
    [InlineData("stellar")]
    [InlineData("pulse")]
    [InlineData("frame-stack")]
    public async Task The_appearance_route_normalises_legacy_names(string choice)
    {
        var admin = Admin();
        using var saved = await admin.PutAsJsonAsync("/api/settings/appearance", new { brandStyle = choice });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal("pulse", (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("brandStyle").GetString());

        using var refused = await admin.PutAsJsonAsync("/api/settings/appearance", new { brandStyle = "neon" });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        using var read = await admin.GetAsync("/api/settings/appearance");
        Assert.Equal("pulse", (await read.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("brandStyle").GetString());
    }

    [Fact]
    public async Task The_appearance_route_needs_the_admin_token() =>
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.CreateClient().GetAsync("/api/settings/appearance")).StatusCode);

    [Theory]
    [InlineData("pulse", "pulse")]
    [InlineData("green", "green")]
    [InlineData("BLUE", "blue")]
    public async Task The_appearance_route_persists_colour_schemes_and_rejects_unknown_ones(string choice, string expected)
    {
        var admin = Admin();
        using var saved = await admin.PutAsJsonAsync("/api/settings/appearance", new { brandStyle = "pulse", colourScheme = choice });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal(expected, (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("colourScheme").GetString());

        using var refused = await admin.PutAsJsonAsync("/api/settings/appearance", new { brandStyle = "pulse", colourScheme = "magenta" });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        using var read = await admin.GetAsync("/api/settings/appearance");
        Assert.Equal(expected, (await read.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("colourScheme").GetString());
    }
}
