using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Optimisarr.Api.Library;
using Optimisarr.Api.Logging;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Logging;
using Optimisarr.Data;

namespace Optimisarr.Tests.Logging;

/// <summary>The logging services over a real database and folders, without a web host.</summary>
internal sealed class LogTestHost : IAsyncDisposable
{
    private readonly ServiceProvider _services;
    private readonly SwitchedSink _activity = new();
    private readonly List<JobLogStore> _stores = [];

    public string Root { get; }
    public string DefaultFolder => Path.Combine(Root, "config", "logs");
    public LogPaths Paths { get; }
    public LoggingSettings Settings { get; private set; } = null!;
    public LogSecrets Secrets { get; private set; } = null!;
    public JobLogStore Store { get; private set; } = null!;
    public LogHousekeeping Housekeeping { get; private set; } = null!;

    private LogTestHost(string root)
    {
        Root = root;
        Directory.CreateDirectory(Path.Combine(root, "config"));
        Paths = new(DefaultFolder, Path.Combine(root, "work"), Path.Combine(root, "trash"));
        var services = new ServiceCollection();
        services.AddDbContext<OptimisarrDbContext>(options => options.UseSqlite($"Data Source={Path.Combine(root, "test.db")};Pooling=False"));
        services.AddSingleton<IJobActivitySink>(_activity);
        services.AddScoped<SettingsStore>();
        _services = services.BuildServiceProvider();
    }

    public static async Task<LogTestHost> CreateAsync(LoggingEnvironment? environment = null,
        long jobBytes = 10L << 20, long reserved = 1L << 20, long serverBytes = 10L << 20, bool start = true)
    {
        var host = new LogTestHost(Directory.CreateTempSubdirectory("optimisarr-logs-").FullName);
        await host.InDb(db => db.Database.MigrateAsync());
        await host.RestartAsync(environment, jobBytes, reserved, serverBytes, start);
        return host;
    }

    /// <summary>New service instances over the same database and files, as after a server restart.</summary>
    public async Task RestartAsync(LoggingEnvironment? environment = null, long jobBytes = 10L << 20, long reserved = 1L << 20,
        long serverBytes = 10L << 20, bool start = true)
    {
        if (Store is not null) await Store.DisposeAsync();
        var scopes = _services.GetRequiredService<IServiceScopeFactory>();
        Settings = new(environment ?? new(null, null, null, null), Paths, scopes);
        Secrets = new(scopes, "the-admin-token-value");
        Store = new(Settings, Paths, Secrets, TimeProvider.System, NullLogger<JobLogStore>.Instance)
        {
            MaximumJobBytes = jobBytes, ReservedForSteps = reserved, MaximumServerFileBytes = serverBytes
        };
        _stores.Add(Store);
        Housekeeping = new(Settings, Secrets, Store, Paths, scopes, TimeProvider.System);
        if (start) await Housekeeping.StartAsync(default);
    }

    public async Task InDb(Func<OptimisarrDbContext, Task> action)
    {
        await using var scope = _services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<OptimisarrDbContext>());
    }

    public async Task<int> AddJobAsync(JobStatus status, DateTimeOffset? enqueuedAt = null, string library = "/media/films")
    {
        var id = 0;
        await InDb(async db =>
        {
            var parent = await db.Libraries.FirstOrDefaultAsync(item => item.Path == library)
                ?? db.Libraries.Add(new Library { Name = library, Path = library, MediaType = MediaType.Film }).Entity;
            var name = Guid.NewGuid().ToString("N") + ".mkv";
            var job = db.Jobs.Add(new Job
            {
                Status = status, EnqueuedAt = enqueuedAt ?? DateTimeOffset.UtcNow,
                MediaFile = new MediaFile { Library = parent, Path = $"{library}/{name}", RelativePath = name, SizeBytes = 1 }
            }).Entity;
            await db.SaveChangesAsync();
            id = job.Id;
        });
        return id;
    }

    /// <summary>From here on, saved job changes are written to their logs, as in the running server.</summary>
    public void RecordActivity() => _activity.Target = new JobLogFeed(Store, Secrets, TimeProvider.System, NullLogger<JobLogFeed>.Instance);

    private sealed class SwitchedSink : IJobActivitySink
    {
        public IJobActivitySink? Target { get; set; }
        public void Record(IReadOnlyList<JobActivity> activity) => Target?.Record(activity);
        public void CredentialsChanged() => Target?.CredentialsChanged();
    }

    public void Say(int jobId, string text, JobLogKind kind = JobLogKind.Step, JobLogLevel level = JobLogLevel.Info,
        int attempt = JobLogStore.CurrentAttempt) =>
        Store.Append(jobId, new(DateTimeOffset.UtcNow, attempt, "Server", level, kind, "test", text));

    public async Task<IReadOnlyList<JobLogEntry>> ReadAsync(int jobId, string? folder = null)
    {
        Assert.True(await Store.FlushAsync(TimeSpan.FromSeconds(10)));
        var path = LogFiles.JobFile(folder ?? Store.Status().Folder, jobId);
        return File.Exists(path) ? LogReader.Read([path], new()).Entries : [];
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var store in _stores) await store.DisposeAsync();
        await _services.DisposeAsync();
        Directory.Delete(Root, recursive: true);
    }
}
