using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Optimisarr.Core.Logging;

namespace Optimisarr.Sidecar.Core.Session;

/// <summary>
/// Moving a source down and a candidate back up.
///
/// <para>Both directions are resumable, because these are whole video files over a home network and
/// a transfer that has to restart from zero after a dropped connection is one that may never finish
/// at all on a large title.</para>
///
/// <para>Both directions are hashed. The server refuses a candidate that does not match its
/// declared hash, and refuses one encoded from the wrong source — so verifying here turns a
/// corrupted transfer into a clear local failure rather than a delivery the server discards after
/// the machine has already spent an hour on the encode.</para>
/// </summary>
public sealed class JobTransfer(
    HttpClient http,
    TimeSpan? retryPause = null,
    int maxInsufficientStorageAttempts = 5)
{
    private const string SourceHashHeader = "X-Optimisarr-Source-Sha256";
    private const string CandidateHashHeader = "X-Optimisarr-Candidate-Sha256";
    private const string OffsetHeader = "X-Optimisarr-Offset";

    /// <summary>How much is sent per request. Small enough that a dropped connection costs little.</summary>
    private const int ChunkBytes = 8 * 1024 * 1024;

    private readonly TimeSpan _retryPause = retryPause ?? DefaultRetryPause;
    private readonly int _maxInsufficientStorageAttempts = Math.Max(1, maxInsufficientStorageAttempts);

    /// <summary>
    /// Fetches the source for a held lease, resuming from whatever is already on disk, and returns
    /// the hash the server declared for it.
    /// </summary>
    public async Task<string?> FetchSourceAsync(
        StoredPairing pairing,
        Guid leaseId,
        string destination,
        IProgress<(long Received, long Total)>? progress = null,
        CancellationToken cancellationToken = default,
        long? expectedBytes = null)
    {
        var already = File.Exists(destination) ? new FileInfo(destination).Length : 0;
        if (expectedBytes is <= 0 || expectedBytes is { } expected && already > expected)
            throw new SidecarException("The source workspace does not match its assigned byte budget.", recoverable: false);

        using var request = new HttpRequestMessage(
            HttpMethod.Get, SidecarClient.Endpoint(pairing.ServerAddress, $"/api/workers/leases/{leaseId}/source"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", pairing.Credential);
        if (already > 0)
        {
            // Ask only for what is missing. The server supports ranges precisely so an interrupted
            // fetch of a 40 GB source does not start again from nothing.
            request.Headers.Range = new RangeHeaderValue(already, null);
        }

        using var response = await http.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

        if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            if (expectedBytes is { } complete && already != complete)
                throw new SidecarException("The server refused a source range before the assigned file was complete.", recoverable: false);
            // Already have the whole thing: the server has nothing beyond what is on disk.
            return DeclaredHash(response);
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new SidecarException(
                $"Fetching the source failed (HTTP {(int)response.StatusCode}).",
                // A lease that has lapsed or been taken away is not worth retrying; anything else
                // may simply be a server that blinked.
                recoverable: response.StatusCode is not (HttpStatusCode.Conflict or HttpStatusCode.Forbidden));
        }

        // A server that ignored the range header sends the whole file: start again rather than
        // append its first bytes onto what is already here and produce a corrupt source.
        var appending = already > 0 && response.StatusCode == HttpStatusCode.PartialContent;
        var offset = appending ? already : 0;
        if (appending) JobLogWriter.Say("transfer", $"Carrying on with the original from {LogText.Size(already)}");
        var declaredLength = response.Content.Headers.ContentLength;
        if (expectedBytes is { } assigned)
        {
            if (declaredLength is { } length && (length > long.MaxValue - offset || length + offset != assigned)
                || response.StatusCode == HttpStatusCode.PartialContent
                    && (response.Content.Headers.ContentRange is not { } range || range.From != offset || range.Length != assigned))
                throw new SidecarException("The source response does not match its assigned size or resume range.", recoverable: false);
        }
        var total = expectedBytes ?? ((declaredLength ?? 0) + offset);

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destination))!);
        await using (var file = new FileStream(
            destination,
            appending ? FileMode.Append : FileMode.Create,
            FileAccess.Write,
            FileShare.None))
        await using (var stream = await response.Content.ReadAsStreamAsync(cancellationToken))
        {
            var buffer = new byte[ChunkBytes];
            var received = appending ? already : 0;
            int read;
            while (true)
            {
                var capacity = expectedBytes is { } limit && limit - received < buffer.Length ? (int)(limit - received) + 1 : buffer.Length;
                read = await stream.ReadAsync(buffer.AsMemory(0, capacity), cancellationToken);
                if (read == 0) break;
                if (expectedBytes is { } maximum && read > maximum - received)
                    throw new SidecarException("The source transfer exceeded its assigned byte budget.", recoverable: false);
                await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                received += read;
                progress?.Report((received, total));
            }
            if (expectedBytes is { } final && received != final)
                throw new SidecarException("The source transfer ended before its assigned byte count arrived.", recoverable: false);
        }

        return DeclaredHash(response);
    }

    /// <summary>
    /// Sends a candidate back, resuming from whatever the server already holds for this lease.
    ///
    /// <para>The server is the authority on how much arrived, so the offset is asked for rather
    /// than remembered: a worker that trusted its own count after a crash would append a chunk in
    /// the wrong place and produce a file that fails its hash after the whole upload.</para>
    /// </summary>
    public async Task DeliverAsync(
        StoredPairing pairing,
        Guid leaseId,
        string candidatePath,
        string sourceSha256,
        IProgress<(long Sent, long Total)>? progress = null,
        CancellationToken cancellationToken = default,
        // Already known when the candidate was measured. Hashing a forty-gigabyte file twice for
        // one delivery is a whole second read of the disk for a number the caller is holding.
        string? candidateSha256 = null)
    {
        candidateSha256 ??= await HashAsync(candidatePath, cancellationToken);
        var total = new FileInfo(candidatePath).Length;
        var offsetStorageFailures = 0;
        var offset = await RetryingAsync(
            () => HeldBytesAsync(pairing, leaseId, () => ++offsetStorageFailures, () => offsetStorageFailures = 0, cancellationToken),
            cancellationToken);

        await using (var file = File.OpenRead(candidatePath))
        {
            if (offset > 0) JobLogWriter.Say("transfer", $"Carrying on from the {LogText.Size(offset)} the server already has");
            file.Seek(offset, SeekOrigin.Begin);
            var buffer = new byte[ChunkBytes];

            while (offset < total)
            {
                var read = await file.ReadAsync(buffer, cancellationToken);
                if (read <= 0)
                {
                    break;
                }

                var storageFailures = 0;
                var status = await RetryingAsync(
                    async () =>
                    {
                        using var chunk = new HttpRequestMessage(
                            HttpMethod.Patch,
                            SidecarClient.Endpoint(pairing.ServerAddress, $"/api/workers/leases/{leaseId}/result"))
                        {
                            Content = new ByteArrayContent(buffer, 0, read),
                        };
                        chunk.Headers.Authorization = new AuthenticationHeaderValue("Bearer", pairing.Credential);
                        chunk.Headers.Add(OffsetHeader, offset.ToString());

                        using var response = await http.SendAsync(chunk, cancellationToken);
                        if (response.StatusCode == HttpStatusCode.InsufficientStorage)
                        {
                            storageFailures++;
                            if (storageFailures >= _maxInsufficientStorageAttempts)
                            {
                                throw new SidecarException(
                                    "The server's staging storage lacks free space for this candidate (HTTP 507).",
                                    recoverable: false,
                                    capacityBlocked: true);
                            }

                            throw new SidecarException(
                                "The server's staging storage is temporarily full (HTTP 507).",
                                recoverable: true);
                        }

                        storageFailures = 0;
                        if (!response.IsSuccessStatusCode && WorthAnotherAttempt(response.StatusCode))
                        {
                            throw new SidecarException(
                                $"Delivering the candidate failed (HTTP {(int)response.StatusCode}).",
                                recoverable: true);
                        }

                        return response.StatusCode;
                    },
                    cancellationToken);

                if (status == HttpStatusCode.Conflict)
                {
                    // The server and this machine disagree about how much arrived, and the server
                    // wins. It says what it actually holds, so seek there and carry on rather than
                    // failing the whole delivery over a resumable disagreement.
                    var resumeStorageFailures = 0;
                    offset = await RetryingAsync(
                        () => HeldBytesAsync(pairing, leaseId, () => ++resumeStorageFailures, () => resumeStorageFailures = 0, cancellationToken),
                        cancellationToken);
                    file.Seek(offset, SeekOrigin.Begin);
                    continue;
                }

                if (!IsSuccess(status))
                {
                    throw new SidecarException(
                        $"Delivering the candidate failed (HTTP {(int)status}).", recoverable: false);
                }

                offset += read;
                progress?.Report((offset, total));
            }
        }

        var completeStorageFailures = 0;
        await RetryingAsync(
            async () =>
            {
                using var complete = new HttpRequestMessage(
                    HttpMethod.Post,
                    SidecarClient.Endpoint(pairing.ServerAddress, $"/api/workers/leases/{leaseId}/result/complete"));
                complete.Headers.Authorization = new AuthenticationHeaderValue("Bearer", pairing.Credential);
                complete.Headers.Add(SourceHashHeader, sourceSha256);
                complete.Headers.Add(CandidateHashHeader, candidateSha256);

                using var finished = await http.SendAsync(complete, cancellationToken);
                if (finished.IsSuccessStatusCode)
                {
                    return true;
                }

                if (finished.StatusCode == HttpStatusCode.InsufficientStorage)
                {
                    completeStorageFailures++;
                    if (completeStorageFailures >= _maxInsufficientStorageAttempts)
                    {
                        throw new SidecarException(
                            "The server's staging storage lacks free space to complete this candidate (HTTP 507).",
                            recoverable: false,
                            capacityBlocked: true);
                    }

                    throw new SidecarException(
                        "The server's staging storage is temporarily full (HTTP 507).",
                        recoverable: true);
                }

                // The last call of the whole job, and the one worth retrying most: every byte is
                // already on the server and only the word that says so is missing.
                throw new SidecarException(
                    $"The server refused the delivered candidate (HTTP {(int)finished.StatusCode}).",
                    recoverable: WorthAnotherAttempt(finished.StatusCode));
            },
            cancellationToken);
    }

    private static bool IsSuccess(HttpStatusCode status) =>
        (int)status is >= 200 and <= 299;

    /// <summary>How long to wait before offering a restarting server the same bytes again.</summary>
    private static readonly TimeSpan DefaultRetryPause = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Repeats one step of the delivery until it succeeds, is refused for a reason worth
    /// respecting, or the job is cancelled.
    ///
    /// <para>Cancellation is the bound, and it comes from the lease's renewal loop: once no
    /// renewal has landed for as long as the server granted the lease for, the stage is cancelled
    /// and this stops with it. There is one rule about how long work may go unwitnessed and it
    /// lives there, not here.</para>
    /// </summary>
    private async Task<T> RetryingAsync<T>(
        Func<Task<T>> step, CancellationToken cancellationToken)
    {
        for (var waited = false; ; waited = true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return await step();
            }
            catch (SidecarException problem) when (problem.Recoverable)
            {
                SayWaiting(waited, problem.Message);
                await Task.Delay(_retryPause, cancellationToken);
            }
            catch (HttpRequestException problem)
            {
                SayWaiting(waited, problem.Message);
                // The server is not answering at all, which is what a restart looks like from here
                // before the proxy starts returning 502s.
                await Task.Delay(_retryPause, cancellationToken);
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // A per-request timeout, not the job being cancelled.
                await Task.Delay(_retryPause, cancellationToken);
            }
        }
    }

    /// <summary>Once for each step that has to wait, not once for every try.</summary>
    private static void SayWaiting(bool alreadySaid, string why)
    {
        if (!alreadySaid) JobLogWriter.Say("transfer", $"Sending was interrupted and will be tried again: {why}", JobLogLevel.Warning);
    }

    private async Task<long> HeldBytesAsync(
        StoredPairing pairing,
        Guid leaseId,
        Func<int> recordStorageFailure,
        Action resetStorageFailures,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            SidecarClient.Endpoint(pairing.ServerAddress, $"/api/workers/leases/{leaseId}/result/offset"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", pairing.Credential);

        using var response = await http.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            resetStorageFailures();
            // An older server offers no resumable delivery at all, so it holds nothing and the
            // whole file goes up. That is the one honest zero.
            return 0;
        }

        if (response.StatusCode == HttpStatusCode.InsufficientStorage)
        {
            if (recordStorageFailure() >= _maxInsufficientStorageAttempts)
            {
                throw new SidecarException(
                    "The server's staging storage lacks free space (HTTP 507).",
                    recoverable: false,
                    capacityBlocked: true);
            }

            throw new SidecarException(
                "The server's staging storage is temporarily full (HTTP 507).",
                recoverable: true);
        }

        resetStorageFailures();
        if (!response.IsSuccessStatusCode)
        {
            // Every other refusal means this machine could not ask, which is not the same as being
            // told nothing is held. Answering zero here would restart a delivery from the
            // beginning — tens of gigabytes, over a question that was never answered.
            throw new SidecarException(
                $"The server would not say how much of the candidate it holds (HTTP {(int)response.StatusCode}).",
                recoverable: WorthAnotherAttempt(response.StatusCode));
        }

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        using var document = System.Text.Json.JsonDocument.Parse(body);
        var held = document.RootElement.TryGetProperty("bytes", out var bytes) ? bytes.GetInt64() : 0;
        return held;
    }

    /// <summary>
    /// Whether a failed delivery attempt is worth making again against the same lease.
    ///
    /// <para>A restarting container answers 502 through its proxy for a few seconds. Delivery is
    /// resumable — the server says how much it holds — so a blink costs a pause and nothing else.
    /// Terminal client/protocol refusals (including 413 Payload Too Large) must never retry.</para>
    /// </summary>
    private static bool WorthAnotherAttempt(HttpStatusCode status) =>
        status is not (HttpStatusCode.Conflict
            or HttpStatusCode.Forbidden
            or HttpStatusCode.Unauthorized
            or HttpStatusCode.NotFound
            or HttpStatusCode.BadRequest
            or HttpStatusCode.RequestEntityTooLarge);

    private static string? DeclaredHash(HttpResponseMessage response) =>
        response.Headers.TryGetValues(SourceHashHeader, out var values)
            ? values.FirstOrDefault()
            : null;

    /// <summary>SHA-256 of a file, streamed rather than loaded — these are whole videos.</summary>
    public static async Task<string> HashAsync(string path, CancellationToken cancellationToken = default)
    {
        await using var file = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(file, cancellationToken);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
