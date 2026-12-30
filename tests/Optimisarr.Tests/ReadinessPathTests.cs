using System.Net;
using System.Text.Json.Nodes;

namespace Optimisarr.Tests;

[Collection(TokenedApiCollection.Name)]
public sealed class ReadinessPathTests(AdminTokenAuthEndpointTests.TokenedApi api)
{
    [Fact]
    public async Task Readiness_checks_configured_work_and_quarantine_paths_without_leaking_paths()
    {
        var root = Directory.CreateTempSubdirectory("optimisarr-readiness-").FullName;
        var work = Path.Combine(root, "work");
        var trash = Path.Combine(root, "trash");
        Directory.CreateDirectory(work);
        Directory.CreateDirectory(trash);
        var oldWork = Environment.GetEnvironmentVariable("OPTIMISARR_WORK_DIR");
        var oldTrash = Environment.GetEnvironmentVariable("OPTIMISARR_TRASH_DIR");
        try
        {
            Environment.SetEnvironmentVariable("OPTIMISARR_WORK_DIR", work);
            Environment.SetEnvironmentVariable("OPTIMISARR_TRASH_DIR", trash);
            using var client = api.CreateClient();
            using var readyResponse = await client.GetAsync("/api/ready");
            var readyBody = await readyResponse.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.OK, readyResponse.StatusCode);
            Assert.Equal("ready", JsonNode.Parse(readyBody)!["status"]!.GetValue<string>());

            Directory.Delete(trash);
            using var unreadyResponse = await client.GetAsync("/api/ready");
            var unreadyBody = await unreadyResponse.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.ServiceUnavailable, unreadyResponse.StatusCode);
            var problem = JsonNode.Parse(unreadyBody)!.AsObject();
            Assert.Equal("Service is not ready.", problem["detail"]!.GetValue<string>());
            Assert.DoesNotContain(trash, unreadyBody, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(work, unreadyBody, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Environment.SetEnvironmentVariable("OPTIMISARR_WORK_DIR", oldWork);
            Environment.SetEnvironmentVariable("OPTIMISARR_TRASH_DIR", oldTrash);
            Directory.Delete(root, recursive: true);
        }
    }
}
