using Optimisarr.Core.Settings;
using Optimisarr.Core.Logging;
using Optimisarr.Core.Workers;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Optimisarr.Sidecar.Core.Capabilities;

namespace Optimisarr.Sidecar.Core.Session;

/// <summary>Why a pairing or check-in did not succeed, in terms an operator can act on.</summary>
public sealed class SidecarException(string message, bool recoverable, bool capacityBlocked = false) : Exception(message)
{
    /// <summary>
    /// True when trying again later could work — the server being unreachable or the feature being
    /// switched off. False when only a person can fix it: a spent PIN, a revoked credential, an
    /// incompatible protocol. The service loop uses this to decide whether to keep beating or stop.
    /// </summary>
    public bool Recoverable { get; } = recoverable;

    /// <summary>
    /// True when the failure reflects temporary storage/capacity pressure (such as HTTP 507 on the
    /// server's staging volume) and should release the lease via <c>/capacity-unavailable</c> so
    /// partial staging is freed without recording a file-refusal opinion.
    /// </summary>
    public bool CapacityBlocked { get; } = capacityBlocked;
}

/// <summary>What the server returns when a PIN is redeemed. The credential arrives exactly once.</summary>
public sealed record PairingResult(int WorkerId, string Credential, int ProtocolVersion);

/// <summary>
/// The acknowledgement of a check-in. The interval comes from the control plane so this service
/// paces itself from the server rather than hard-coding a value that could drift out of step with
/// the server's own offline threshold.
/// </summary>
public sealed record HeartbeatResult(
    int WorkerId,
    int ProtocolVersion,
    TimeSpan Interval,
    bool Draining,
    SidecarUpdate? Update = null,
    /// <summary>The server's brand mark by its wire name, or null when the server did not say one we know.</summary>
    string? BrandStyle = null,
    /// <summary>The server's active colour scheme ("pulse", "green", or "blue"), or null when unknown/omitted.</summary>
    string? ColourScheme = null);

/// <summary>The poster of a leased title, for a sidecar's own status page.</summary>
public sealed record LeaseArtwork(byte[] Bytes, string ContentType);

/// <summary>
/// A newer release the server says this sidecar should install. This PC never updates itself: an
/// older sidecar can fail good work while looking healthy, so the tray says so and offers the
/// release page, and installing stays the person's decision.
/// </summary>
public sealed record SidecarUpdate(string Version, Uri ReleasePage)
{
    /// <summary>
    /// Only the project's own release pages over HTTPS. The tray opens this in a browser, and a
    /// server — or anything answering as one — must not be able to send that browser elsewhere.
    /// </summary>
    public static SidecarUpdate? TryCreate(string? version, string? url) =>
        !string.IsNullOrWhiteSpace(version) && version.Length <= 32
        && Uri.TryCreate(url, UriKind.Absolute, out var page)
        && page.Scheme == Uri.UriSchemeHttps
        && page.Host == "github.com"
        && page.AbsolutePath.StartsWith("/Jellman86/optimisarr/releases/", StringComparison.Ordinal)
        && !page.AbsolutePath.Contains("..", StringComparison.Ordinal)
            ? new SidecarUpdate(version, page)
            : null;
}

/// <summary>
/// The HTTP half of the worker protocol: redeem a PIN, then check in.
///
/// Deliberately free of any Windows service machinery so the whole conversation can be tested
/// against a fake handler rather than a live server.
/// </summary>
public sealed class SidecarClient(HttpClient http, JobLogSpool? log = null, DeviceLogSpool? deviceLog = null)
{
    /// <summary>This worker's part of its jobs' logs.</summary>
    public JobLogSpool Log { get; } = log ?? new();

    /// <summary>This worker's own operational logs shipped to the main container.</summary>
    public DeviceLogSpool DeviceLog { get; } = deviceLog ?? new();

    private readonly SemaphoreSlim _sendingLog = new(1, 1);
    private readonly SemaphoreSlim _sendingDeviceLog = new(1, 1);

    /// <summary>
    /// The options every request and response is read with. Internal so a test can decode a real
    /// server payload exactly as this client would, which is the check that was missing when a
    /// well-formed quality search was dropped on the other sidecar and nobody noticed for a week.
    /// </summary>
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Artwork is decoration for a local page; anything larger is not worth holding in memory.</summary>
    public const int MaximumArtworkBytes = 1024 * 1024;

    /// <summary>
    /// The leased title's poster, or null when the server has none, is older than the route, or
    /// answers with something that is not a small image. Never an error: a missing poster must not
    /// cost a job anything.
    /// </summary>
    public async Task<LeaseArtwork?> ArtworkAsync(
        StoredPairing pairing, Guid leaseId, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get, Endpoint(pairing.ServerAddress, $"/api/workers/leases/{leaseId}/artwork"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", pairing.Credential);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        var type = response.Content.Headers.ContentType?.MediaType;
        if (response.StatusCode != HttpStatusCode.OK || type is null
            || !type.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
            || response.Content.Headers.ContentLength > MaximumArtworkBytes)
        {
            return null;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaximumArtworkBytes) return null;
            buffer.Write(chunk, 0, read);
        }
        return buffer.Length == 0 ? null : new LeaseArtwork(buffer.ToArray(), type);
    }

    /// <summary>
    /// Redeems a PIN and returns the credential. The PIN is single-use: a failure here generally
    /// means the operator must issue a new one rather than retry this call.
    /// </summary>
    public async Task<PairingResult> PairAsync(
        string serverAddress,
        string pin,
        SidecarCapabilities capabilities,
        CancellationToken cancellationToken = default)
    {
        var body = new Dictionary<string, object?>
        {
            // Sent as the operator typed it. The server tolerates the grouping spaces people read
            // aloud, so stripping them here would only risk mangling a valid code.
            ["code"] = pin,
            ["name"] = capabilities.Name,
            ["operatingSystem"] = capabilities.OperatingSystem,
            ["architecture"] = capabilities.Architecture,
            ["protocolMinimum"] = WorkerProtocol.Minimum,
            ["protocolMaximum"] = WorkerProtocol.Maximum,
            ["videoEncoders"] = capabilities.VideoEncoders,
            ["audioEncoders"] = capabilities.AudioEncoders,
            ["hardwareDecoders"] = capabilities.HardwareDecoders,
            ["vmaf"] = capabilities.Vmaf.ToString(),
            ["freeScratchBytes"] = capabilities.FreeScratchBytes,
            ["maxConcurrency"] = capabilities.MaxConcurrency,
            ["sidecarVersion"] = SidecarBuild.Version,
            ["perceptual"] = capabilities.Perceptual,
            ["superResolution"] = capabilities.SuperResolution,
        };

        using var response = await http.PostAsJsonAsync(
            Endpoint(serverAddress, "/api/workers/pair"), body, Json, cancellationToken);

        switch (response.StatusCode)
        {
            case HttpStatusCode.OK:
                var result = await response.Content.ReadFromJsonAsync<PairingResult>(Json, cancellationToken);
                // What is waiting belongs to whichever server this worker was paired with before.
                Log.Clear();
                DeviceLog.Clear();
                return result ?? throw new SidecarException(
                    "The server accepted the pairing code but its reply could not be read.", recoverable: false);

            case HttpStatusCode.Unauthorized:
                throw new SidecarException(
                    await MessageAsync(response, "That pairing code was not accepted.", cancellationToken),
                    recoverable: false);

            case HttpStatusCode.Forbidden:
                throw new SidecarException(
                    await MessageAsync(response, "Remote workers are turned off on the server.", cancellationToken),
                    recoverable: true);

            case HttpStatusCode.Conflict:
                throw new SidecarException(
                    await MessageAsync(response, "This sidecar speaks no protocol version the server accepts.", cancellationToken),
                    recoverable: false);

            default:
                throw new SidecarException(
                    $"The server replied unexpectedly (HTTP {(int)response.StatusCode}).", recoverable: true);
        }
    }

    /// <summary>
    /// Reports in, and says again what this machine can do and how busy it is.
    ///
    /// Capabilities ride along rather than being sent only at pairing: a machine changes — FFmpeg
    /// is rebuilt, a driver stops working, an encoder that used to open no longer does — and
    /// without this the server would go on scheduling against whatever was true the day the two
    /// were introduced.
    /// </summary>
    public async Task<HeartbeatResult> HeartbeatAsync(
        StoredPairing pairing,
        SidecarCapabilities capabilities,
        MachineLoad? load = null,
        CancellationToken cancellationToken = default)
    {
        var body = new Dictionary<string, object?>
        {
            ["freeScratchBytes"] = capabilities.FreeScratchBytes,
            ["maxConcurrency"] = capabilities.MaxConcurrency,
            ["videoEncoders"] = capabilities.VideoEncoders,
            ["audioEncoders"] = capabilities.AudioEncoders,
            ["hardwareDecoders"] = capabilities.HardwareDecoders,
            ["vmaf"] = capabilities.Vmaf.ToString(),
            // Every check-in, not only at pairing: upgrading this service does not re-pair it, so a
            // version recorded once would be wrong from the first upgrade onwards.
            ["sidecarVersion"] = SidecarBuild.Version,
            ["protocolMinimum"] = WorkerProtocol.Minimum,
            ["protocolMaximum"] = WorkerProtocol.Maximum,
            ["perceptual"] = capabilities.Perceptual,
            ["superResolution"] = capabilities.SuperResolution,
        };

        // Only what was actually measured. A machine whose counters could not be read sends
        // nothing rather than a zero the Workers tab would draw as an idle machine.
        if (load?.CpuBusyFraction is { } cpu)
        {
            body["cpuBusyFraction"] = cpu;
        }
        if (load?.GpuBusyFraction is { } gpu)
        {
            body["gpuBusyFraction"] = gpu;
        }

        using var request = new HttpRequestMessage(
            HttpMethod.Post, Endpoint(pairing.ServerAddress, "/api/workers/heartbeat"))
        {
            Content = JsonContent.Create(body, options: Json),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", pairing.Credential);

        using var response = await http.SendAsync(request, cancellationToken);
        switch (response.StatusCode)
        {
            case HttpStatusCode.OK:
                var payload = await response.Content.ReadFromJsonAsync<HeartbeatResponse>(Json, cancellationToken)
                    ?? throw new SidecarException("The server's check-in reply could not be read.", recoverable: true);
                Log.ServerWants(payload.LogLevel);
                DeviceLog.ServerWants(payload.LogLevel);
                await SendLogAsync(pairing, TimeSpan.FromSeconds(3), cancellationToken);
                await SendDeviceLogAsync(pairing, TimeSpan.FromSeconds(3), cancellationToken);
                return new HeartbeatResult(
                    payload.WorkerId,
                    payload.ProtocolVersion,
                    TimeSpan.FromSeconds(Math.Max(5, payload.HeartbeatIntervalSeconds)),
                    payload.Draining,
                    SidecarUpdate.TryCreate(payload.UpdateVersion, payload.UpdateUrl),
                    // An older server can still send a retired icon name.
                    BrandStyles.IsKnown(payload.BrandStyle) ? BrandStyles.Current : null,
                    ColourSchemes.IsKnown(payload.ColourScheme) ? ColourSchemes.Normalise(payload.ColourScheme) : null);

            case HttpStatusCode.Unauthorized:
                // Covers absent, malformed, unknown and revoked credentials alike. Only pairing
                // again fixes it, so this must not be retried in a loop.
                throw new SidecarException(
                    "The server no longer recognises this worker's credential. Pair again.",
                    recoverable: false);

            case HttpStatusCode.Forbidden:
                throw new SidecarException(
                    await MessageAsync(response, "Remote workers are turned off on the server.", cancellationToken),
                    recoverable: true);

            default:
                throw new SidecarException(
                    $"The server replied unexpectedly (HTTP {(int)response.StatusCode}).", recoverable: true);
        }
    }

    /// <summary>
    /// Asks for work. Returns null when there is nothing for this machine, which is the ordinary
    /// answer rather than a failure: the server matches a job against what this worker proved it
    /// can do, and most of the time nothing matches or nothing is waiting.
    /// </summary>
    public async Task<Assignment?> ClaimAsync(
        StoredPairing pairing, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post, Endpoint(pairing.ServerAddress, "/api/workers/claim"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", pairing.Credential);

        using var response = await http.SendAsync(request, cancellationToken);
        return response.StatusCode switch
        {
            HttpStatusCode.NoContent => null,
            HttpStatusCode.OK => await response.Content.ReadFromJsonAsync<Assignment>(Json, cancellationToken),
            HttpStatusCode.Unauthorized => throw new SidecarException(
                "The server no longer recognises this worker's credential. Pair again.", recoverable: false),
            _ => throw new SidecarException(
                $"The server replied unexpectedly to a claim (HTTP {(int)response.StatusCode}).", recoverable: true),
        };
    }

    /// <summary>
    /// Extends a lease, and says where this machine has got to.
    ///
    /// <para>A lapsed lease means the job has been handed to somebody else, so this failing is not
    /// a transient to shrug off: whatever is running locally should stop rather than spend an hour
    /// encoding something the server has already reassigned.</para>
    /// </summary>
    public async Task RenewAsync(
        StoredPairing pairing,
        Guid leaseId,
        RemoteStage stage,
        double? encodedSeconds = null,
        MachineLoad? load = null,
        CancellationToken cancellationToken = default)
    {
        var body = new Dictionary<string, object?> { ["stage"] = stage.ToString() };
        if (encodedSeconds is { } seconds)
        {
            body["encodedSeconds"] = seconds;
        }
        // Carried here as well as on the check-in: a renewal happens every few seconds while a job
        // runs, so this is the figure an operator watching an encode actually sees.
        if (load?.CpuBusyFraction is { } cpu)
        {
            body["cpuBusyFraction"] = cpu;
        }
        if (load?.GpuBusyFraction is { } gpu)
        {
            body["gpuBusyFraction"] = gpu;
        }

        using var request = new HttpRequestMessage(
            HttpMethod.Post, Endpoint(pairing.ServerAddress, $"/api/workers/leases/{leaseId}/renew"))
        {
            Content = JsonContent.Create(body, options: Json),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", pairing.Credential);

        using var response = await http.SendAsync(request, cancellationToken);
        if (response.IsSuccessStatusCode)
        {
            await ReadLogLevelAsync(response, cancellationToken);
            return;
        }

        var removed = await LeaseWasRemovedAsync(response, cancellationToken);
        throw new SidecarException(
            response.StatusCode switch
            {
                HttpStatusCode.Conflict => "That lease has lapsed and the job may have been reassigned.",
                HttpStatusCode.Forbidden => "That lease belongs to another worker.",
                HttpStatusCode.Unauthorized => "This worker's credential was rejected.",
                _ when removed => "The job was removed on the server.",
                _ => $"Renewing the lease failed (HTTP {(int)response.StatusCode}).",
            },
            // Only the answers that say the lease is no longer this worker's are final: the work
            // is void and carrying on would only burn electricity. Everything else is the server
            // having a moment — a 502 from the proxy while the container restarts is the common
            // one, and it used to throw away whatever encode was running at the time.
            recoverable: !removed && response.StatusCode is not (
                HttpStatusCode.Conflict or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized));
    }

    /// <summary>
    /// Reports what this machine measured for one candidate, and returns what to do next.
    ///
    /// <para>No verdict is sent, only the evidence: whether a candidate met the target needs the
    /// library's policy and the pooling rules, and both live on the control plane. This machine
    /// encodes, scores, and says what it saw.</para>
    /// </summary>
    public async Task<PerceptualSearchDirection> ReportPerceptualProbeAsync(StoredPairing pairing, Guid leaseId,
        Optimisarr.Core.Workers.RemotePerceptualProbeReport report, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var body = JsonSerializer.SerializeToUtf8Bytes(report, Json);
        if (report is null || body.Length > 48 * 1024)
            throw new SidecarException("The perceptual measurement exceeds its report budget or is missing.", recoverable: false);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        using var request = new HttpRequestMessage(HttpMethod.Post,
            Endpoint(pairing.ServerAddress, $"/api/workers/leases/{leaseId}/perceptual-probe"))
            { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", pairing.Credential);
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (response.StatusCode != HttpStatusCode.OK)
                throw new SidecarException($"Reporting a perceptual measurement failed (HTTP {(int)response.StatusCode}).",
                    recoverable: await MayPassAsync(response, deadline.Token));
            const int maximum = 64 * 1024;
            if (response.Content.Headers.ContentLength > maximum)
                throw new SidecarException("The perceptual search response exceeds its read budget.", recoverable: false);
            await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
            using var buffer = new MemoryStream(); var block = new byte[4096]; int read;
            while ((read = await stream.ReadAsync(block, deadline.Token)) > 0)
            {
                if (buffer.Length + read > maximum)
                    throw new SidecarException("The perceptual search response exceeds its read budget.", recoverable: false);
                buffer.Write(block, 0, read);
            }
            var direction = JsonSerializer.Deserialize<PerceptualSearchDirection>(buffer.ToArray(), Json);
            return direction is { Valid: true } ? direction
                : throw new SidecarException("The server returned an incomplete or ambiguous perceptual search direction.", recoverable: false);
        }
        catch (JsonException)
        { throw new SidecarException("The server's perceptual search response could not be read.", recoverable: false); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new SidecarException("The perceptual report timed out; the same evidence can be replayed.", recoverable: true); }
        catch (HttpRequestException)
        { throw new SidecarException("The perceptual report could not reach the server; the same evidence can be replayed.", recoverable: true); }
        catch (IOException)
        { throw new SidecarException("The perceptual response was interrupted; the same evidence can be replayed.", recoverable: true); }
    }

    public async Task<AdaptiveSearchDirection> ReportAdaptiveProbeAsync(
        StoredPairing pairing,
        Guid leaseId,
        int quality,
        IReadOnlyList<long> windowEncodedBytes,
        IReadOnlyList<string> logs,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            Endpoint(pairing.ServerAddress, $"/api/workers/leases/{leaseId}/quality-probe"))
        {
            Content = JsonContent.Create(
                // The total is what every server reads; the split is what lets a newer one say
                // which scenes grew. A server that predates the split ignores it.
                new { quality, encodedBytes = windowEncodedBytes.Sum(), windowEncodedBytes, logs },
                options: Json),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", pairing.Credential);

        using var response = await http.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.OK)
        {
            return await response.Content.ReadFromJsonAsync<AdaptiveSearchDirection>(Json, cancellationToken)
                ?? throw new SidecarException(
                    "The server answered the measurement in a form this sidecar could not read.",
                    recoverable: false);
        }

        throw new SidecarException(
            response.StatusCode switch
            {
                // The lease is gone and the search with it: the evidence is bound to this machine's
                // encoder, so the next holder starts again rather than inheriting half a search.
                HttpStatusCode.Conflict => "That lease is no longer held, so the search cannot continue.",
                HttpStatusCode.Forbidden => "That lease belongs to another worker.",
                _ => $"Reporting a measurement failed (HTTP {(int)response.StatusCode}).",
            },
            recoverable: await MayPassAsync(response, cancellationToken));
    }

    public async Task ReportVerificationAsync(
        StoredPairing pairing, Guid leaseId, Optimisarr.Core.Workers.RemoteVerificationEvidence evidence,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post,
            Endpoint(pairing.ServerAddress, $"/api/workers/leases/{leaseId}/verification"))
        {
            Content = JsonContent.Create(evidence, options: Json)
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", pairing.Credential);
        using var response = await http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new SidecarException($"Full verification evidence was refused (HTTP {(int)response.StatusCode}).",
                recoverable: await MayPassAsync(response, cancellationToken));
    }

    /// <summary>
    /// Offers the server this machine's measurement of the finished candidate, bound to both
    /// hashes so it can only ever be read as evidence about these exact bytes.
    ///
    /// <para>An offer, not a claim. False when the server looked at the scores and declined them, which is
    /// not a job failure: a candidate that encoded perfectly well must not be handed back because the
    /// server would not take a score for it. Throws when the server never gave an answer.</para>
    /// </summary>
    public async Task<bool> ReportQualityAsync(
        StoredPairing pairing,
        Guid leaseId,
        string sourceSha256,
        string candidateSha256,
        IReadOnlyList<string> logs,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post, Endpoint(pairing.ServerAddress, $"/api/workers/leases/{leaseId}/quality"))
        {
            Content = JsonContent.Create(new { sourceSha256, candidateSha256, logs }, options: Json),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", pairing.Credential);

        using var response = await http.SendAsync(request, cancellationToken);
        return response.StatusCode switch
        {
            HttpStatusCode.OK => true,
            HttpStatusCode.BadRequest or HttpStatusCode.Conflict or HttpStatusCode.RequestEntityTooLarge => false,
            _ => throw new SidecarException($"The quality evidence could not be sent (HTTP {(int)response.StatusCode}).",
                recoverable: await MayPassAsync(response, cancellationToken)),
        };
    }

    /// <summary>Gives a job back, so it returns to the queue at once rather than waiting to lapse.</summary>
    public Task ReleaseAsync(StoredPairing pairing, Guid leaseId, CancellationToken cancellationToken = default) =>
        ReleaseCoreAsync(pairing, leaseId, "release", cancellationToken);

    /// <summary>
    /// Gives a job back and says what went wrong, so the server can show it and recognise a
    /// failure it knows how to avoid. An older server reads no body and treats it as a plain release.
    /// </summary>
    public Task ReleaseAfterFailureAsync(
        StoredPairing pairing, Guid leaseId, string failure, CancellationToken cancellationToken = default) =>
        ReleaseCoreAsync(pairing, leaseId, "release", cancellationToken, failure);

    public Task ReleaseForCapacityAsync(StoredPairing pairing, Guid leaseId, CancellationToken cancellationToken = default) =>
        ReleaseCoreAsync(pairing, leaseId, "capacity-unavailable", cancellationToken);

    public Task ReleaseForInterruptionAsync(StoredPairing pairing, Guid leaseId, CancellationToken cancellationToken = default) =>
        ReleaseCoreAsync(pairing, leaseId, "interrupted", cancellationToken);

    private async Task ReleaseCoreAsync(
        StoredPairing pairing, Guid leaseId, string action, CancellationToken cancellationToken, string? failure = null)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post, Endpoint(pairing.ServerAddress, $"/api/workers/leases/{leaseId}/{action}"));
        if (failure is not null)
        {
            request.Content = JsonContent.Create(new { failure = WorkerHandbackFailure.Normalise(failure) });
        }
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", pairing.Credential);
        using var response = await http.SendAsync(request, cancellationToken);
        // Nothing is left to hand back once the job was removed on the server, or the lease has ended.
        if (response.StatusCode == HttpStatusCode.Conflict || await LeaseWasRemovedAsync(response, cancellationToken)) return;
        // A shutdown request must distinguish an acknowledged hand-back from a lease that may
        // still be held. The runner preserves its original failure reason in the returned outcome.
        response.EnsureSuccessStatusCode();
    }

    public async Task ReportSizeBudgetExceededAsync(
        StoredPairing pairing, Guid leaseId, long observedBytes, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post,
            Endpoint(pairing.ServerAddress, $"/api/workers/leases/{leaseId}/size-budget-exceeded"))
        {
            Content = JsonContent.Create(new { observedBytes })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", pairing.Credential);
        using var response = await http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new SidecarException($"Reporting an oversized result failed (HTTP {(int)response.StatusCode}).",
                recoverable: await MayPassAsync(response, cancellationToken));
    }

    public async Task ReportSizeBudgetUndershotAsync(
        StoredPairing pairing, Guid leaseId, long observedBytes, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post,
            Endpoint(pairing.ServerAddress, $"/api/workers/leases/{leaseId}/size-budget-undershot"))
        {
            Content = JsonContent.Create(new { observedBytes })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", pairing.Credential);
        using var response = await http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new SidecarException($"Reporting an undersized result failed (HTTP {(int)response.StatusCode}).",
                recoverable: await MayPassAsync(response, cancellationToken));
    }

    private sealed record HeartbeatResponse(
        int WorkerId,
        int ProtocolVersion,
        DateTimeOffset ServerTimeUtc,
        int HeartbeatIntervalSeconds,
        bool Draining,
        string? UpdateVersion = null,
        string? UpdateUrl = null,
        string? BrandStyle = null,
        string? LogLevel = null,
        string? ColourScheme = null);

    private sealed record RenewalResponse(string? LogLevel = null);

    /// <summary>A change of level reaches a running job here. The renewal stands whether or not this can be read.</summary>
    private async Task ReadLogLevelAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            if (await response.Content.ReadFromJsonAsync<RenewalResponse>(Json, cancellationToken) is { LogLevel: { } level }) Log.ServerWants(level);
        }
        catch (Exception error) when (error is JsonException or HttpRequestException or IOException or NotSupportedException) { }
    }

    /// <summary>
    /// Sends log lines the server does not have yet, for at most <paramref name="limit"/>. Anything
    /// not confirmed is kept for next time. Never an error: a log must not cost a job or a check-in.
    /// </summary>
    public async Task SendLogAsync(StoredPairing pairing, TimeSpan limit, CancellationToken cancellationToken, Guid? leaseId = null)
    {
        if (!Log.Wanted || !await _sendingLog.WaitAsync(0, CancellationToken.None)) return;
        try
        {
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            bounded.CancelAfter(limit);
            while (Log.Next(leaseId) is { } batch)
            {
                // The lines are already JSON, exactly as they will be stored.
                using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint(pairing.ServerAddress, $"/api/workers/leases/{batch.LeaseId}/log"))
                {
                    Content = new StringContent($$"""{"sentAt":"{{DateTimeOffset.UtcNow:O}}","lines":[{{string.Join(',', batch.Lines)}}]}""",
                        System.Text.Encoding.UTF8, "application/json")
                };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", pairing.Credential);
                using var response = await http.SendAsync(request, bounded.Token);
                if (response.IsSuccessStatusCode || response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge)
                    // Lines the server cannot read will be no better next time, and must not hold up the rest.
                    Log.Sent(batch);
                // Only in the server's own words: a proxy has an answer of its own while the server behind it restarts.
                else if (await CodeAsync(response, bounded.Token) is "worker.lease.notFound" or "worker.lease.notHolder" or "worker.log.closed")
                    Log.Discard(batch.LeaseId);
                else return;
            }
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException or SidecarException) { }
        finally { _sendingLog.Release(); }
    }

    /// <summary>
    /// Sends this worker's own operational log lines to the main container, for at most <paramref name="limit"/>.
    /// Never throws: an older server or transient error costs nothing to jobs or check-ins.
    /// </summary>
    public async Task SendDeviceLogAsync(StoredPairing pairing, TimeSpan limit, CancellationToken cancellationToken)
    {
        if (!DeviceLog.Wanted || !await _sendingDeviceLog.WaitAsync(0, CancellationToken.None)) return;
        try
        {
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            bounded.CancelAfter(limit);
            while (DeviceLog.Next() is { } batch)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint(pairing.ServerAddress, "/api/workers/log"))
                {
                    Content = new StringContent($$"""{"sentAt":"{{DateTimeOffset.UtcNow:O}}","sessionId":"{{batch.SessionId}}","lines":[{{string.Join(',', batch.Lines)}}]}""",
                        System.Text.Encoding.UTF8, "application/json")
                };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", pairing.Credential);
                using var response = await http.SendAsync(request, bounded.Token);
                if (response.IsSuccessStatusCode || response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge)
                    DeviceLog.Sent(batch);
                // A server without this address answers with the status alone. A page or a sentence comes from a proxy.
                else if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed
                    && (await response.Content.ReadAsByteArrayAsync(bounded.Token)).Length == 0)
                {
                    DeviceLog.MarkUnsupported();
                    return;
                }
                else return;
            }
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException or SidecarException) { }
        finally { _sendingDeviceLog.Release(); }
    }

    /// <summary>
    /// Whether the server no longer has this lease, because its job was removed. A 404 says so only with
    /// the server's own code: a proxy answers the same while the container behind it restarts.
    /// </summary>
    private static async Task<bool> LeaseWasRemovedAsync(HttpResponseMessage response, CancellationToken cancellationToken) =>
        response.StatusCode == HttpStatusCode.NotFound && await CodeAsync(response, cancellationToken) == "worker.lease.notFound";

    /// <summary>
    /// Whether the same request may be answered a little later: the server was away, a proxy in front of it
    /// answered in its place, or another operation there has the file for a moment. The server's own 404
    /// carries a code and is final.
    /// </summary>
    internal static async Task<bool> MayPassAsync(HttpResponseMessage response, CancellationToken cancellationToken) =>
        response.StatusCode == HttpStatusCode.Conflict
            ? await CodeAsync(response, cancellationToken) == "dedupe.reserved"
            : ServerRetry.MayPass(response.StatusCode)
                && (response.StatusCode != HttpStatusCode.NotFound || await CodeAsync(response, cancellationToken) is null);

    /// <summary>Whether a refused part of a candidate means that the server holds more or less of it than this worker thought.</summary>
    internal static async Task<bool> UploadMovedAsync(HttpResponseMessage response, CancellationToken cancellationToken) =>
        await CodeAsync(response, cancellationToken) is "worker.result.offsetMismatch" or "worker.result.uploadChanged";

    private static async Task<string?> CodeAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            return document.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException) { return null; }
    }

    /// <summary>
    /// The server's machine-readable errors carry a human sentence in <c>error</c>. Surfacing that
    /// rather than inventing wording keeps what an operator reads here identical to what the
    /// server would have told them.
    /// </summary>
    private static async Task<string> MessageAsync(
        HttpResponseMessage response, string fallback, CancellationToken cancellationToken)
    {
        try
        {
            using var document = JsonDocument.Parse(
                await response.Content.ReadAsStringAsync(cancellationToken));
            return document.RootElement.TryGetProperty("error", out var error)
                && error.GetString() is { Length: > 0 } message
                    ? message
                    : fallback;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return fallback;
        }
    }

    /// <summary>
    /// Builds an absolute URL from whatever the operator typed.
    ///
    /// An address with no scheme is reached over http, which is right for a server on a home
    /// network and wrong for one behind a TLS proxy. Callers report the address they were given
    /// when this fails, so the scheme is visible as a possible cause rather than left to guesswork.
    /// </summary>
    internal static Uri Endpoint(string serverAddress, string path)
    {
        var trimmed = serverAddress.Trim();
        if (trimmed.Length == 0)
        {
            throw new SidecarException("No server address was given.", recoverable: false);
        }

        if (!trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            && !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = "http://" + trimmed;
        }

        trimmed = trimmed.TrimEnd('/');
        return Uri.TryCreate(trimmed + path, UriKind.Absolute, out var uri)
            ? uri
            : throw new SidecarException($"'{serverAddress}' is not a usable server address.", recoverable: false);
    }
}
