using System.Runtime.Versioning;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.EventLog;
using Microsoft.Extensions.Options;
using Optimisarr.Core.Workers;
using Optimisarr.Sidecar.Core.Capabilities;
using Optimisarr.Sidecar.Core.Session;

namespace Optimisarr.Sidecar.Service;

/// <summary>
/// The sidecar's entry point.
///
///     Optimisarr.Sidecar --pair https://optimisarr.example.com    (pairing code on stdin)
///     Optimisarr.Sidecar                                          (check in until stopped)
///
/// <para><b>Pairing reads the code from standard input, not from an argument.</b> A command line is
/// visible to every other account on the machine through the process list, and lands in shell
/// history besides. The code is short-lived and single-use, but it is still the one secret that
/// buys a credential.</para>
///
/// <para><b>Headless pairing is not a convenience here, it is the only option.</b> This runs as a
/// Windows service under an account nobody logs into; there is no window to type a code into and no
/// session to show one in. A sidecar that could only be paired by hand could not be installed
/// remotely, scripted onto several machines, or recovered after a credential was revoked.</para>
/// </summary>
[SupportedOSPlatform("windows")]
public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (Has(args, "--install"))
        {
            return ServiceControl.Install();
        }

        if (Has(args, "--uninstall"))
        {
            return ServiceControl.Uninstall();
        }

        var pairIndex = Array.FindIndex(args, argument =>
            string.Equals(argument, "--pair", StringComparison.OrdinalIgnoreCase));
        if (pairIndex >= 0)
        {
            using var stopping = new CancellationTokenSource();
            Console.CancelKeyPress += (_, eventArgs) =>
            {
                eventArgs.Cancel = true;
                stopping.Cancel();
            };
            return await PairAsync(args, pairIndex, stopping.Token);
        }

        return await RunHostAsync(args);
    }

    public static async Task PairForTrayAsync(string address, string pin, CancellationToken token)
    {
        var session = Build(ScratchLocation, OpenWorkFolder(ScratchLocation, mayChange: false, notice: null), out _, concurrencyChoice: Concurrency);
        try
        {
            await session.PairAsync(address, pin, token);
        }
        finally
        {
            // The tray keeps running after pairing; it must not go on holding the service's folder.
            ReleaseWorkFolder();
        }
    }

    private static bool Has(string[] args, string flag) =>
        args.Any(argument => string.Equals(argument, flag, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Runs the check-in loop under the generic host, as a Windows service when Windows started it
    /// and as an ordinary console process otherwise.
    ///
    /// <para>The same executable does both deliberately. Being able to run it in a terminal and
    /// watch it is how anyone will diagnose a machine that is misbehaving, and a service that can
    /// only be observed through the Event Log is one nobody can debug.</para>
    /// </summary>
    private static async Task<int> RunHostAsync(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(args);

        builder.Services.AddWindowsService(options => options.ServiceName = ServiceControl.ServiceName);

        ConfigureEventLogging(builder.Logging);
        var deviceLog = new DeviceLogSpool(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Optimisarr", "Sidecar", "device-logs"));
        builder.Logging.AddProvider(new WorkerDeviceLoggerProvider(deviceLog));

        builder.Services.AddSingleton(deviceLog);
        builder.Services.AddSingleton<WorkerMonitor>();
        builder.Services.AddSingleton<HostShutdown>();
        builder.Services.AddHostedService(services => services.GetRequiredService<HostShutdown>());
        builder.Services.AddHostedService<MonitorServer>();
        builder.Services.AddSingleton(services =>
        {
            // Wired here rather than in Build: pairing runs before there is a host, and a console
            // is the right place for its output. Everything else runs headless and has to leave a
            // record somewhere, or a machine that hands every job straight back looks identical to
            // one that is simply never offered any.
            var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("Optimisarr.Sidecar");
            Action<string> warn = line => logger.LogWarning("{Line}", line);
            // Only the service creates the work folder or resets its access: it is the account
            // that will own it, and the one that has to.
            var workFolder = OpenWorkFolder(ScratchLocation, mayChange: true, notice: warn);
            // Before any job starts, and only in a folder that passed its check: this deletes as SYSTEM.
            if (ScratchLocation.Path is { } ownFolder && workFolder() is null) WorkerSuperResolution.ClearAbandoned(ownFolder);
            var session = Build(
                ScratchLocation,
                workFolder,
                out Func<CancellationToken, Task<SidecarCapabilities>> _,
                report: status => Log(logger, status),
                reportJob: line => logger.LogInformation("{Line}", line),
                monitor: services.GetRequiredService<WorkerMonitor>(),
                warn: warn,
                // Named by the start-up line just below: logged there once, not again at the first check-in.
                reportedWorkFolderProblem: _workRoot?.Problem,
                concurrencyChoice: Concurrency,
                deviceLog: services.GetRequiredService<DeviceLogSpool>());
            var (line, sound) = DescribeScratchLocationAtStart();
            logger.Log(sound ? LogLevel.Information : LogLevel.Warning, "{Line}", line);
            return session;
        });
        builder.Services.AddHostedService<SidecarWorker>();

        using var host = builder.Build();
        try
        {
            await host.RunAsync();
        }
        finally
        {
            BackgroundGpuReading.Shared.Dispose();
            _workRoot?.Dispose();
        }
        return 0;
    }

    internal static void ConfigureEventLogging(ILoggingBuilder logging)
    {
        logging.AddEventLog(settings => settings.SourceName = ServiceControl.ServiceName);
        // Both the generic host and AddWindowsService can add the raw provider. Replace
        // it, so host-lifetime logs and worker logs use the same guarded native sink.
        foreach (var registration in logging.Services.Where(registration =>
                     registration.ServiceType == typeof(ILoggerProvider)
                     && registration.ImplementationType == typeof(EventLogLoggerProvider)).ToArray())
            logging.Services.Remove(registration);
        logging.Services.AddSingleton<ILoggerProvider>(services =>
        {
            var clock = TimeProvider.System;
            var notices = new EventLogAvailabilityFile(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Optimisarr", "Sidecar", "event-log-availability.log"), clock);
            return new NonFatalEventLogProvider(new NativeEventLogProvider(
                services.GetRequiredService<IOptions<EventLogSettings>>().Value), notices.Write, clock);
        });
        logging.AddFilter<NonFatalEventLogProvider>(null, LogLevel.Information);
    }

    private static async Task<int> PairAsync(string[] args, int pairIndex, CancellationToken cancellationToken)
    {
        if (pairIndex + 1 >= args.Length)
        {
            Console.Error.WriteLine("Usage: Optimisarr.Sidecar --pair <server address>   (pairing code on stdin)");
            return 2;
        }

        var serverAddress = args[pairIndex + 1];
        var pin = (await Console.In.ReadLineAsync(cancellationToken))?.Trim();
        if (string.IsNullOrEmpty(pin))
        {
            Console.Error.WriteLine("No pairing code on stdin.");
            return 2;
        }

        var session = Build(ScratchLocation, OpenWorkFolder(ScratchLocation, mayChange: false, notice: Console.Error.WriteLine), out var probe, concurrencyChoice: Concurrency);
        try
        {
            var pairing = await session.PairAsync(serverAddress, pin, cancellationToken);
            var capabilities = await probe(cancellationToken);
            Console.WriteLine($"Paired with {serverAddress} as worker {pairing.WorkerId}.");
            Console.WriteLine(DescribeScratchLocationAtStart().Line);
            // Said plainly at pairing rather than left to be discovered as silence: the server's
            // capability matching is fail-closed, so a machine that proved no encoders is never
            // offered anything and would otherwise look simply ignored.
            if (capabilities.VideoEncoders.Count == 0 && capabilities.AudioEncoders.Count == 0)
            {
                Console.WriteLine(
                    "This machine proved no video encoders, so the server will not offer it work "
                    + "until FFmpeg is available to it.");
            }
            return 0;
        }
        catch (SidecarException exception)
        {
            Console.Error.WriteLine($"Pairing failed: {exception.Message}");
            if (!serverAddress.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                // A bare host is reached over http, which is right on a home network and wrong
                // behind a TLS proxy — where it fails with nothing to suggest the scheme.
                Console.Error.WriteLine(
                    $"Tried http://{serverAddress} — give the address as https://{serverAddress} "
                    + "if the server is behind TLS.");
            }
            return 1;
        }
        finally
        {
            ReleaseWorkFolder();
        }
    }

    /// <summary>
    /// Where a job's source and candidate live: see <see cref="WorkLocation"/>. Read once per start,
    /// so the jobs, their admission and the tray can never disagree about it. A change takes a
    /// service restart, and stopping the service hands running jobs back first.
    /// </summary>
    internal static WorkLocationChoice ScratchLocation => StartLocation.Value;

    private static readonly Lazy<WorkLocationChoice> StartLocation = new(() =>
    {
        var (configured, problem) = ReadOverrideFile(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Optimisarr", "Sidecar", WorkLocation.OverrideFileName));
        // The machine's value only, wherever this runs: a pairing prompt inherits its user's own
        // environment, and the service must not learn a location from whoever happened to pair it.
        return WorkLocation.Resolve(configured,
            Environment.GetEnvironmentVariable(WorkLocation.EnvironmentVariable, EnvironmentVariableTarget.Machine), problem);
    });

    /// <summary>The work folder as this process holds it; null when there is no usable location.</summary>
    private static WindowsWorkRoot? _workRoot;

    /// <summary>
    /// Checks the work folder and holds it for the life of the process: see <see cref="WindowsWorkRoot"/>.
    /// Returns the check to repeat before each check-in and each job.
    /// </summary>
    internal static Func<string?> OpenWorkFolder(WorkLocationChoice location, bool mayChange, Action<string>? notice)
    {
        if (location.Path is not { } path)
        {
            return () => null;
        }

        _workRoot ??= WindowsWorkRoot.Open(path,
            WorkLocation.AllowsUnprotected(Environment.GetEnvironmentVariable(WorkLocation.AllowUnprotectedVariable, EnvironmentVariableTarget.Machine)),
            mayChange, notice);
        return _workRoot.Recheck;
    }

    private static void ReleaseWorkFolder()
    {
        _workRoot?.Dispose();
        _workRoot = null;
    }

    /// <summary>The override file's one line, or why it must not be used: see <see cref="WindowsWorkLocationFile.Read"/>.</summary>
    internal static (string? Configured, string? Problem) ReadOverrideFile(string path) => WindowsWorkLocationFile.Read(path);

    /// <summary>The concurrency override file's one line, or why it must not be used: see <see cref="WindowsConcurrencyFile.Read"/>.</summary>
    internal static (string? Configured, string? Problem) ReadConcurrencyOverrideFile(string path) => WindowsConcurrencyFile.Read(path);

    /// <summary>
    /// How many jobs this machine takes at once: read once per start from the administrator-controlled
    /// <c>concurrency</c> override file, then machine-wide <c>OPTIMISARR_SIDECAR_CONCURRENCY</c>,
    /// then one job. See <see cref="SidecarConcurrency.Resolve"/>.
    /// </summary>
    internal static ConcurrencyChoice Concurrency => StartConcurrency.Value;

    private static readonly Lazy<ConcurrencyChoice> StartConcurrency = new(() =>
    {
        var (configured, problem) = ReadConcurrencyOverrideFile(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Optimisarr", "Sidecar", SidecarConcurrency.OverrideFileName));
        return SidecarConcurrency.Resolve(configured,
            Environment.GetEnvironmentVariable(SidecarConcurrency.Variable, EnvironmentVariableTarget.Machine), problem);
    });

    /// <summary>What the running service actually chose for its work folder, or why it was refused.</summary>
    internal static (string? Path, string? Problem) CurrentWorkLocationStatus()
    {
        var location = ScratchLocation;
        return (location.Path, location.Problem ?? _workRoot?.Problem);
    }

    /// <summary>What the running service actually chose for concurrent jobs, or why it fell back to one.</summary>
    internal static (int Jobs, string? Problem) CurrentConcurrencyStatus() =>
        (Concurrency.Jobs, Concurrency.Problem);

    /// <summary>The tray's free-space figure: none when there is no usable work location or folder.</summary>
    internal static long FreeScratchBytesNow() =>
        ScratchLocation.Path is { } scratch && _workRoot is { Problem: null } ? FreeScratchBytes(scratch) : 0;

    /// <summary>
    /// The start-up line naming where work goes, and whether Windows calls it a RAM disk; and
    /// whether all is well. A refused location or folder, or a volume whose free space cannot be
    /// read, is a warning: each means this machine takes no jobs.
    /// </summary>
    internal static (string Line, bool Sound) DescribeScratchLocationAtStart()
    {
        var location = ScratchLocation;
        var problem = location.Path is null ? null : _workRoot?.Problem;
        var memoryBacked = location.Path is { } scratch && problem is null ? NativeWorkingVolume.Read(scratch, () => null)?.UsesMemory : null;
        return (WorkLocation.Describe(location, memoryBacked, problem), location.Usable && problem is null && memoryBacked is not null);
    }

    /// <summary>
    /// How many jobs this machine takes at once: one unless the <c>concurrency</c> override file or
    /// machine-wide <c>OPTIMISARR_SIDECAR_CONCURRENCY</c> says otherwise. See <see cref="SidecarConcurrency.Resolve"/>.
    /// </summary>
    internal static (int Jobs, string? Problem) ConfiguredConcurrency() =>
        (Concurrency.Jobs, Concurrency.Problem);

    /// <summary>
    /// Free space where the work would actually happen, not on the system drive. The server uses
    /// this to decide whether to offer a job at all, so reporting the wrong volume would have it
    /// hand over work this machine has nowhere to put.
    /// </summary>
    internal static long FreeScratchBytes(string scratch)
    {
        try
        {
            // Only read: the work folder is created, already locked, by the service at start.
            return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(scratch))!).AvailableFreeSpace;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Nothing readable means claim nothing: zero free space keeps the server from offering
            // work rather than sending it somewhere unwritable.
            return 0;
        }
    }

    /// <summary>
    /// The FFmpeg this sidecar will use, in the order that gives the most predictable answer.
    ///
    /// The bundled copy comes first. It is pinned, hash-checked and proved by
    /// <c>scripts/fetch-ffmpeg.ps1</c>, so it is the only one whose capabilities are known; whatever
    /// happens to be on PATH may lack NVENC, or libvmaf, or both, and the operator would never be
    /// told — the worker would simply never be offered the work it was installed for.
    ///
    /// An explicit override still wins over everything, for the machine that has a better build
    /// than the one shipped.
    /// </summary>
    private static string? FindFfmpeg()
    {
        var configured = Environment.GetEnvironmentVariable("OPTIMISARR_SIDECAR_FFMPEG");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return File.Exists(configured) ? configured : null;
        }

        // Beside the executable once installed; up in vendor/ when run from a build tree.
        var here = AppContext.BaseDirectory;
        foreach (var candidate in new[]
                 {
                     Path.Combine(here, "ffmpeg.exe"),
                     Path.Combine(here, "vendor", "ffmpeg.exe"),
                     Path.GetFullPath(Path.Combine(here, "..", "..", "..", "..", "..", "vendor", "ffmpeg.exe")),
                 })
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
                     .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(directory.Trim('"'), "ffmpeg.exe");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch (ArgumentException)
            {
                // A malformed PATH entry is not worth failing a probe over.
            }
        }

        return null;
    }

    /// <summary>
    /// How a status reaches the Event Log. A fault or a stop is an error, an unreachable server is
    /// a warning because it usually comes back on its own, and everything else is ordinary
    /// progress — so a machine can be triaged by severity rather than by reading every line.
    /// </summary>
    /// <summary>The last status written, so an unchanged one is not written again.</summary>
    private static SessionStatus? _lastLogged;

    private static void Log(ILogger logger, SessionStatus status)
    {
        // Only when it changes. The loop reports a status every check-in, which is every thirty
        // seconds for ever — nearly three thousand identical "connected" entries a day, in the one
        // place an operator goes to find out what went wrong. A repeated status carries no
        // information; a changed one carries all of it.
        if (_lastLogged == status)
        {
            return;
        }

        _lastLogged = status;

        switch (status.State)
        {
            case SidecarState.Faulted or SidecarState.Stopped:
                logger.LogError("{State}: {Detail}", status.State, status.Detail);
                break;
            case SidecarState.Unreachable:
                logger.LogWarning("{State}: {Detail}", status.State, status.Detail);
                break;
            default:
                logger.LogInformation("{State}: {Detail}", status.State, status.Detail);
                break;
        }
    }

    /// <summary>
    /// What a test puts in place of the network, the credential store, the encoder probe, the load
    /// reading and the wait between check-ins. Production passes none.
    /// </summary>
    internal sealed record BuildSeams(
        SidecarClient Client,
        ICredentialStore Store,
        Func<long, int, CancellationToken, Task<SidecarCapabilities>> ProveEncoders,
        Func<MachineLoad?> Load,
        Func<TimeSpan, CancellationToken, Task> Delay);

    /// <param name="location">Where work goes, or why it cannot go anywhere.</param>
    /// <param name="workFolderProblem">The work folder's check, repeated before every check-in and
    /// job: null while it is sound. Its first refusal is logged, as is its recovery.</param>
    /// <param name="reportedWorkFolderProblem">The refusal the start-up line already reports, so the
    /// first check does not log it a second time. A different refusal, or a recovery, still is.</param>
    internal static SidecarSession Build(
        WorkLocationChoice location,
        Func<string?> workFolderProblem,
        out Func<CancellationToken, Task<SidecarCapabilities>> probe,
        Action<SessionStatus>? report = null,
        Action<string>? reportJob = null,
        WorkerMonitor? monitor = null,
        Action<string>? warn = null,
        BuildSeams? seams = null,
        string? reportedWorkFolderProblem = null,
        ConcurrencyChoice? concurrencyChoice = null,
        DeviceLogSpool? deviceLog = null)
    {
        warn ??= Console.Error.WriteLine;
        var prober = new CapabilityProber(new ProcessCommandRunner());
        // Null when a configured location cannot be used: the worker then reports no working
        // space and no slots, and claims nothing, rather than working somewhere nobody chose.
        var scratch = location.Path;
        // Read once: the number offered to the server and the admission guarding it must agree.
        var chosenConcurrency = concurrencyChoice ?? new ConcurrencyChoice(1, ConcurrencySource.Default, null);
        var (concurrency, concurrencyProblem) = (chosenConcurrency.Jobs, chosenConcurrency.Problem);
        if (concurrencyProblem is not null)
        {
            warn(concurrencyProblem);
        }

        var lastProblem = reportedWorkFolderProblem;
        var gate = new Lock();
        string? WorkFolderProblem()
        {
            var problem = workFolderProblem();
            lock (gate)
            {
                if (problem != lastProblem)
                {
                    if (problem is not null) warn(WorkLocation.Describe(location, memoryBacked: null, problem));
                    else if (lastProblem is not null) reportJob?.Invoke($"Work folder {scratch} is usable again.");
                    lastProblem = problem;
                }
            }
            return problem;
        }

        // The slots the probe proved. Kept apart from the capabilities the session carries forward,
        // so a refusal that reports none does not outlast the problem that caused it.
        var provedSlots = 0;
        probe = async token =>
        {
            var usable = scratch is not null && WorkFolderProblem() is null;
            var free = usable ? FreeScratchBytes(scratch!) : 0;
            SidecarCapabilities proved;
            if (seams is not null)
            {
                proved = await seams.ProveEncoders(free, concurrency, token);
            }
            else
            {
                var ffmpeg = FindFfmpeg();
                proved = await prober.ProbeAsync(Environment.MachineName, ffmpeg, free, concurrency, token);
                if (ffmpeg is not null && usable)
                {
                    var native = await PerceptualCapabilityProber.ForFfmpeg(ffmpeg).ProbeAsync(scratch!, token);
                    proved = proved with { Perceptual = native, MaxConcurrency = proved.MaxConcurrency > 0 || native.ImageEncoders is { Count: > 0 } ? concurrency : 0 };
                }
            }
            provedSlots = proved.MaxConcurrency;
            return usable ? NativeWorkerResources.Refresh(proved, scratch!) : NativeWorkerResources.Refused(proved);
        };
        var capture = probe;

        // One client for control traffic, another for transfers. A whole-video upload must not sit
        // behind the same 30-second timeout as a check-in, and a check-in must not queue behind a
        // 40 GB download on a connection-limited handler.
        var bulk = JobTransfer.CreateClient();
        var client = seams?.Client ?? new SidecarClient(new HttpClient { Timeout = TimeSpan.FromSeconds(30) }, new JobLogSpool(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Optimisarr", "Sidecar", "job-logs")),
            deviceLog ?? new DeviceLogSpool(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Optimisarr", "Sidecar", "device-logs")));
        var store = seams?.Store ?? new DpapiCredentialStore();
        Func<MachineLoad?> load = seams?.Load ?? new MachineLoadSampler().Sample;
        Func<TimeSpan, CancellationToken, Task> delay = seams?.Delay ?? Task.Delay;

        if (scratch is null)
        {
            return new SidecarSession(
                client,
                store,
                capture,
                load: load,
                delay: delay,
                report: report,
                refreshCapabilities: NativeWorkerResources.Refused);
        }

        var superResolution = seams is not null ? null : new WorkerSuperResolution(
            SuperResolutionEngineLocation.FindAll(AppContext.BaseDirectory, Environment.GetEnvironmentVariable, containerRoot: null),
            () => WorkFolderProblem() is null ? scratch : null,
            reportJob);

        var runner = new JobRunner(
            client,
            new JobTransfer(bulk),
            new ProcessTranscoder(),
            FindFfmpeg() ?? "ffmpeg.exe",
            scratch,
            load,
            reportJob,
            observe: monitor is null ? null : monitor.Observe,
            wantsPreview: monitor is null ? null : () => monitor.WantsPreviews,
            publishPreview: monitor is null ? null : (jobId, jpeg) => monitor.PublishPreview(jobId, jpeg),
            publishArtwork: monitor is null ? null : (jobId, bytes) => monitor.PublishArtwork(jobId, bytes),
            superResolution: superResolution);

        Func<StoredPairing, Assignment, CancellationToken, Task<JobOutcome>> runAssignment = async (pairing, assignment, token) =>
        {
            try
            {
                var result = await runner.RunAsync(pairing, assignment, token);
                monitor?.Complete(assignment.JobId, result.Detail);
                return result;
            }
            finally { monitor?.Remove(assignment.JobId); }
        };
        var admitted = ConcurrentScratchAdmission.ForConcurrency(concurrency, scratch, runAssignment, client.ReleaseForCapacityAsync);

        // Checked again as each job arrives, not only at the last check-in: the folder is about to
        // be written through with SYSTEM's rights, so it must be sound now.
        Func<StoredPairing, Assignment, CancellationToken, Task<JobOutcome>> runJob = async (pairing, assignment, token) =>
        {
            if (WorkFolderProblem() is { } problem)
            {
                await ServerRetry.HandBackAsync(() => client.ReleaseForCapacityAsync(pairing, assignment.LeaseId, CancellationToken.None), token);
                return new JobOutcome(assignment.JobId, Delivered: false, problem, CapacityBlocked: true);
            }

            return await admitted(pairing, assignment, token);
        };

        return new SidecarSession(
            client,
            store,
            capture,
            load: load,
            delay: delay,
            report: report,
            refreshCapabilities: capabilities => WorkFolderProblem() is null
                ? NativeWorkerResources.Refresh(capabilities with { MaxConcurrency = provedSlots }, scratch)
                : NativeWorkerResources.Refused(capabilities),
            runJob: runJob,
            superResolution: superResolution);
    }
}
