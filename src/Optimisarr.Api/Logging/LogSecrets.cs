using Microsoft.EntityFrameworkCore;
using Optimisarr.Core.Logging;
using Optimisarr.Data;

namespace Optimisarr.Api.Logging;

/// <summary>
/// Every credential this server has stored, so it can be removed from a line whatever form the
/// line takes. Values that have been replaced stay known until a restart, because a job started
/// with the old one may still be writing.
/// </summary>
public sealed class LogSecrets(IServiceScopeFactory scopes, string? adminToken)
{
    private readonly HashSet<string> _known = string.IsNullOrWhiteSpace(adminToken) ? [] : [adminToken];
    private volatile LogSecretFilter _filter = new([adminToken]);

    public LogSecretFilter Filter => _filter;

    public async Task ReloadAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>();
        var stored = new List<string?>();
        stored.AddRange(await db.ActivityWatchers.AsNoTracking().Select(watcher => watcher.ApiToken).ToListAsync(cancellationToken));
        stored.AddRange(await db.ArrConnections.AsNoTracking().Select(connection => connection.ApiKey).ToListAsync(cancellationToken));
        foreach (var target in await db.NotificationTargets.AsNoTracking().Select(target => new { target.Url, target.Token }).ToListAsync(cancellationToken))
        {
            // Discord, Slack and similar services put the credential in the address itself.
            stored.Add(target.Url);
            stored.Add(target.Token);
        }
        lock (_known)
        {
            foreach (var secret in stored.Where(secret => !string.IsNullOrWhiteSpace(secret))) _known.Add(secret!);
            _filter = new LogSecretFilter(_known);
        }
    }
}
