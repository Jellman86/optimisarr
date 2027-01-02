using System.Collections.Concurrent;
using System.Diagnostics;
using Optimisarr.Core.Verification;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Logging;
using Optimisarr.Core.SuperResolution;
using Optimisarr.Core.Workers;

namespace Optimisarr.Sidecar.Core.Session;

/// <summary>How a job ended, in the terms the operator and the server both care about.</summary>
public sealed record JobOutcome(int JobId, bool Delivered, string Detail, bool CapacityBlocked = false);

/// <summary>
/// One job, from claim to delivery.
///
/// <para>Every long stage runs beside the lease renewal, and whichever finishes first stops the
/// other. A completed stage no longer needs renewing; a refused renewal cancels the transfer or the
/// encode immediately, so this machine does no more work under a lease the server has taken back.
/// Without that, a worker whose lease lapsed would carry on for an hour and deliver something the
/// server had already reassigned.</para>
/// </summary>
public sealed class JobRunner(
    SidecarClient client,
    JobTransfer transfer,
    ITranscoder transcoder,
    string ffmpegPath,
    string scratchRoot,
    Func<MachineLoad?> load,
    Action<string>? report = null,
    Action<MonitorJob>? observe = null,
    Func<bool>? wantsPreview = null,
    Action<int, byte[]>? publishPreview = null,
    IFramePreviewExtractor? previewExtractor = null,
    string? measurementFfmpegPath = null, bool allowLinuxDevices = false,
    PerceptualJobRuntime? perceptual = null, Guid? accountedOwner = null,
    Action<bool, bool>? reportNativeRetirement = null, NativeScratchScope? accountingScope = null,
    Action<int, byte[]>? publishArtwork = null, WorkerSuperResolution? superResolution = null, Func<long?>? freeScratchBytes = null, TimeSpan? leaseLifetime = null,
    TimeSpan? retryPause = null, Func<string, CancellationToken, Task<string>>? hash = null, TimeSpan? stoppingLimit = null)
{
    /// <summary>How often new log lines go to the server, so a job can be followed as it runs.</summary>
    private static readonly TimeSpan LogInterval = TimeSpan.FromSeconds(3);

    /// <summary>How long the server holds a job for a worker it cannot hear from.</summary>
    private readonly TimeSpan _leaseLifetime = leaseLifetime ?? Optimisarr.Core.Workers.WorkerLease.Duration;
    private readonly TimeSpan _retryPause = retryPause ?? ServerRetry.DefaultPause;

    /// <summary>
    /// Fits inside a default 10-second container stop with room to end running tools and remove working files.
    /// </summary>
    private readonly TimeSpan _stoppingLimit = stoppingLimit ?? TimeSpan.FromSeconds(5);
    private readonly Func<string, CancellationToken, Task<string>> _hash = hash ?? JobTransfer.HashAsync;

    /// <summary>When the server last confirmed each lease. It outlasts a stage, so a new one does not start the count again.</summary>
    private readonly ConcurrentDictionary<Guid, long> _lastHeard = new();

    public async Task<JobOutcome> RunAsync(
        StoredPairing pairing, Assignment assignment, CancellationToken cancellationToken)
    {
        _lastHeard[assignment.LeaseId] = Stopwatch.GetTimestamp();
        using var finished = new CancellationTokenSource();
        var log = client.Log.Open(assignment.LeaseId, pairing.Credential);
        var sending = SendLogWhileRunningAsync(pairing, assignment.LeaseId, finished.Token);
        try
        {
            var outcome = await RunJobAsync(pairing, assignment, cancellationToken);
            if (!outcome.Delivered) JobLogWriter.Say("stopped", outcome.Detail, JobLogLevel.Warning);
            return outcome;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            JobLogWriter.Say("stopped", "This worker was told to stop, so the job was left unfinished", JobLogLevel.Warning);
            throw;
        }
        catch (Exception problem)
        {
            JobLogWriter.Say("stopped", problem.Message, JobLogLevel.Error);
            throw;
        }
        finally
        {
            _lastHeard.TryRemove(assignment.LeaseId, out _);
            log.Dispose();
            await finished.CancelAsync();
            await sending;
            // What is left goes now if the server is there, and at a later check-in if it is not.
            await client.SendLogAsync(pairing, LogInterval, cancellationToken, assignment.LeaseId);
        }
    }

    private async Task SendLogWhileRunningAsync(StoredPairing pairing, Guid leaseId, CancellationToken finished)
    {
        try
        {
            while (true)
            {
                await Task.Delay(LogInterval, finished);
                await client.SendLogAsync(pairing, TimeSpan.FromSeconds(10), finished, leaseId);
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Says what this job is doing, on this worker's own console or page and in the job's log.</summary>
    private void Say(Assignment assignment, string code, string text, JobLogLevel level = JobLogLevel.Info)
    {
        report?.Invoke($"Job {assignment.JobId}: {text}");
        JobLogWriter.Say(code, char.ToUpperInvariant(text[0]) + text[1..], level);
    }

    private async Task<JobOutcome> RunJobAsync(
        StoredPairing pairing, Assignment assignment, CancellationToken cancellationToken)
    {
        // Its own directory, named for the job, so two jobs cannot tread on each other and a
        // leftover from a crash is obvious rather than mysterious.
        var nativeSearch = assignment.PerceptualSearch is not null;
        var scratch = Path.Combine(scratchRoot, nativeSearch ? $"job-{assignment.JobId}-{assignment.LeaseId:N}-{Guid.NewGuid():N}" : $"job-{assignment.JobId}");
        var ownsScratch = false;
        NativeScratchWorkspace? nativeWorkspace = null;
        IDisposable? reservation = null;
        PerceptualJobRuntime? native = null;
        string? measuredEncoderHash = null;

        var source = Path.Combine(scratch, "source");
        var candidatePrefix = Path.Combine(scratch, "candidate");
        using var previewLifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var previews = wantsPreview is not null && publishPreview is not null
            ? new JobPreviewSampler(ffmpegPath, previewExtractor ?? new FfmpegFramePreviewExtractor(assignment.Kind == MediaKind.Audio),
                wantsPreview, jpeg => publishPreview(assignment.JobId, jpeg))
            : null;
        Task? artworkFetch = null;

        try
        {
            // Settled before the source is fetched, so a job this worker cannot run costs no transfer.
            if ((assignment.RefuseMediaContract() ?? RefuseSuperResolution(assignment)) is { } contractRefusal)
            {
                await HandBackAsync(assignment, () => client.ReleaseAsync(pairing, assignment.LeaseId, CancellationToken.None), cancellationToken);
                return new JobOutcome(assignment.JobId, false, contractRefusal);
            }
            if (nativeSearch)
            {
                // An externally accounted invocation must establish its fresh nonce even on
                // early cancellation/capacity return. No-workspace is never owner-wide proof.
                if (accountedOwner is { } owner)
                    nativeWorkspace = NativeScratchWorkspace.CreateAccountedJob(scratchRoot, assignment.JobId, assignment.LeaseId, owner, accountingScope);
                NativeScratchWorkspace.Recover(scratchRoot, cancellationToken: cancellationToken);
                native = perceptual ?? PerceptualJobRuntime.Native(ffmpegPath, measurementFfmpegPath);
                reservation = native.Reserve(assignment, scratchRoot);
                if (reservation is null)
                {
                    await HandBackAsync(assignment, () => client.ReleaseForCapacityAsync(pairing, assignment.LeaseId, CancellationToken.None), cancellationToken);
                    return new(assignment.JobId, false, "The worker cannot confirm enough free memory and working space for this quality-first job.", CapacityBlocked: true);
                }
                nativeWorkspace ??= NativeScratchWorkspace.CreateJob(scratchRoot, assignment.JobId, assignment.LeaseId);
                scratch = nativeWorkspace.DirectoryPath;
                source = Path.Combine(scratch, "source");
                candidatePrefix = Path.Combine(scratch, "candidate");
            }
            else
            {
                // Created fresh or not at all: a job id is easy to guess, so whatever is already
                // at its folder could have been put there to be written through.
                if (JobScratch.Create(scratch) is { } refusal)
                {
                    await HandBackAsync(assignment, () => client.ReleaseForCapacityAsync(pairing, assignment.LeaseId, CancellationToken.None), cancellationToken);
                    return new JobOutcome(assignment.JobId, false, refusal, CapacityBlocked: true);
                }
                ownsScratch = true;
            }
            var candidate = CandidatePath.For(candidatePrefix, assignment.OutputExtension);
            observe?.Invoke(new MonitorJob(assignment.JobId, assignment.Title, assignment.Encoder, RemoteStage.FetchingSource, null, Kind: assignment.Kind));
            if (publishArtwork is not null)
            {
                artworkFetch = FetchArtworkAsync(pairing, assignment, publishArtwork, previewLifetime.Token);
            }
            Say(assignment, "transfer", $"fetching {assignment.Title}");
            var stageStarted = Stopwatch.GetTimestamp();
            var declaredHash = await WhileRenewing(
                pairing, assignment, RemoteStage.FetchingSource, null, cancellationToken,
                token => transfer.FetchSourceAsync(pairing, assignment.LeaseId, source, null, token,
                    expectedBytes: nativeSearch ? assignment.SourceBytes : null));
            if (nativeSearch && (declaredHash is not { Length: 64 } || !declaredHash.All(Uri.IsHexDigit)))
                throw new SidecarException("Quality-first work requires the transferred original's SHA-256 identity.", false);

            Say(assignment, "transfer", $"received the original, {LogText.Size(new FileInfo(source).Length)} in {LogText.Duration(Stopwatch.GetElapsedTime(stageStarted))}");

            // Verified before a single frame is encoded. A corrupted source would otherwise cost a
            // full encode before the server rejected the result for the wrong source hash.
            if (declaredHash is { Length: > 0 })
            {
                var actual = await HashAsync(pairing, assignment, RemoteStage.FetchingSource, source, cancellationToken);
                if (!string.Equals(actual, declaredHash, StringComparison.OrdinalIgnoreCase))
                {
                    await HandBackAsync(assignment, () => client.ReleaseAsync(pairing, assignment.LeaseId, CancellationToken.None), cancellationToken);
                    return new JobOutcome(assignment.JobId, false,
                        "The source did not arrive intact (hash mismatch), so it was not encoded.");
                }
            }

            if (!nativeSearch && previews is not null) _ = previews.TrySampleAsync(source, 0, previewLifetime.Token);

            // The per-title quality search, when the server sent one. It runs here, on the encoder
            // that will do the real encode, because a quality proven by measuring one encoder means
            // nothing on another. The server names every candidate; this machine measures them.
            var encodeArguments = assignment.Arguments;
            if (assignment.PerceptualSearch is { } firstNativeStep)
            {
                var selected = await WhileRenewing(pairing, assignment, RemoteStage.Measuring, null, cancellationToken,
                    token => PerceptualSearchSession.RunAsync(firstNativeStep, assignment.Arguments, declaredHash!,
                        async (step, probeToken) =>
                        {
                            Say(assignment, "measure", $"measuring {assignment.Encoder} setting {step.Value}");
                            var raw = await native!.Tools.MeasureAsync(step, source, declaredHash!, scratch, probeToken);
                            measuredEncoderHash = raw.EncoderSha256;
                            return raw;
                        }, (raw, reportToken) => client.ReportPerceptualProbeAsync(pairing, assignment.LeaseId, raw, reportToken), token));
                if (selected.SourceBlocked)
                    return new(assignment.JobId, false, selected.Reason ?? "Required original assessment is unavailable; full encoding was not started.");
                encodeArguments = selected.Arguments ?? throw new SidecarException("The search returned no frozen encode command.", false);
                await ConfirmNativeIdentityAsync(pairing, assignment, source, declaredHash!, measuredEncoderHash, cancellationToken);
            }
            else if (assignment.Search is { } firstStep)
            {
                using var searchPreviews = StartMeasuringPreviewLoop(previews, source, previewLifetime.Token);
                var settled = await SearchAsync(
                    pairing, assignment, firstStep, scratch, source, cancellationToken);
                if (settled.Arguments is not { Count: > 0 } chosen)
                {
                    // As for an encode: a tool that ended along with its worker says nothing about the file.
                    cancellationToken.ThrowIfCancellationRequested();
                    await HandBackAsync(assignment, () => client.ReleaseAsync(pairing, assignment.LeaseId, CancellationToken.None), cancellationToken);
                    return new JobOutcome(assignment.JobId, false, settled.Reason ?? "The search chose no quality.");
                }

                encodeArguments = chosen;
            }

            // Only the successfully qualified native original may reach a preview decoder.
            if (nativeSearch && previews is not null) _ = previews.TrySampleAsync(source, 0, previewLifetime.Token);

            stageStarted = Stopwatch.GetTimestamp();
            var stopped = assignment.SuperResolution is { } upscale
                ? await UpscaleAsync(pairing, assignment, upscale, scratch, source, candidatePrefix, previews, cancellationToken)
                : await EncodeAsync(pairing, assignment, encodeArguments, source, candidatePrefix, previews, cancellationToken);
            if (stopped is not null) return stopped;

            if (!File.Exists(candidate))
            {
                await HandBackAsync(assignment, () => client.ReleaseAsync(pairing, assignment.LeaseId, CancellationToken.None), cancellationToken);
                return new JobOutcome(assignment.JobId, false,
                    "FFmpeg reported success but produced no candidate file.");
            }
            Say(assignment, "encode", $"encoded {LogText.Size(new FileInfo(candidate).Length)} in {LogText.Duration(Stopwatch.GetElapsedTime(stageStarted))}");
            if (nativeSearch) await ConfirmNativeIdentityAsync(pairing, assignment, source, declaredHash!, measuredEncoderHash, cancellationToken);
            if (assignment.Kind == MediaKind.Image)
            {
                var markerPrefix = Optimisarr.Core.OptimisationMarker.MetadataKey + "=";
                var markers = encodeArguments.Where((arg, index) => index > 0 && encodeArguments[index - 1] == "-metadata"
                    && arg.StartsWith(markerPrefix, StringComparison.Ordinal)).ToArray();
                if (markers.Length > 1) throw new SidecarException("The image encode carries conflicting optimisation markers.", false);
                var marker = markers.Length == 1 ? markers[0][markerPrefix.Length..] : null;
                var prepared = await WhileRenewing(pairing, assignment, RemoteStage.Measuring, null, cancellationToken,
                    token => native!.Tools.PrepareImageAsync(source, candidate, marker, token));
                if (!prepared.MetadataCopied && assignment.FullVerification!.Image!.MeasureMetadata)
                    throw new SidecarException("Required image metadata could not be copied; the candidate was not delivered.", false);
                if (!prepared.MarkerWritten) Say(assignment, "encode", "the portable image optimisation marker could not be saved.", JobLogLevel.Warning);
            }

            // The last mux write may happen after the monitor's final poll. Reject before hashing,
            // VMAF or upload, using the same lease-bound terminal outcome as an in-flight stop.
            var finalBytes = new FileInfo(candidate).Length;
            if (assignment.MaxCandidateBytes is { } finalMaximum && finalBytes > finalMaximum)
            {
                await ReportAsync(pairing, assignment, RemoteStage.Measuring, cancellationToken,
                    _ => client.ReportSizeBudgetExceededAsync(pairing, assignment.LeaseId, finalBytes, CancellationToken.None));
                return new JobOutcome(assignment.JobId, false,
                    $"Size saving: finished candidate exceeded the {finalMaximum:n0}-byte budget.");
            }
            if (assignment.MinCandidateBytes is { } finalMinimum && finalBytes < finalMinimum)
            {
                await ReportAsync(pairing, assignment, RemoteStage.Measuring, cancellationToken,
                    _ => client.ReportSizeBudgetUndershotAsync(pairing, assignment.LeaseId, finalBytes, CancellationToken.None));
                return new JobOutcome(assignment.JobId, false,
                    $"Compression ceiling: finished candidate was below the {finalMinimum:n0}-byte floor.");
            }

            // The server's own measurement, run here and returned as the raw logs. Measuring is the
            // one part of verification a worker may contribute, and it is only an offer: if it
            // cannot be made the candidate is still delivered and the server measures for itself.
            // A candidate that encoded perfectly well must never be handed back because its score
            // could not be taken.
            //
            // Only when the server told us what the source hashes to. Evidence is bound to that
            // hash, so without it the measurement could never be believed and running one would be
            // a second decode of the whole file for a number certain to be thrown away.
            string? candidateHash = null;
            if (assignment.Quality.Measure
                && assignment.Quality.Commands.Count > 0
                && declaredHash is { Length: > 0 } boundTo)
            {
                using var measurePreviews = StartMeasuringPreviewLoop(previews, source, previewLifetime.Token);
                var logs = await WhileRenewing(
                    pairing, assignment, RemoteStage.Measuring, null, cancellationToken,
                    token => MeasureCandidateForVerificationAsync(assignment, scratch, source, candidate, token));

                if (logs is { Count: > 0 })
                {
                    candidateHash = await HashAsync(pairing, assignment, RemoteStage.Measuring, candidate, cancellationToken);
                    await ReportAsync(pairing, assignment, RemoteStage.Measuring, cancellationToken,
                        token => OfferQualityAsync(pairing, assignment, boundTo, candidateHash, logs, token),
                        // This server measures any file that arrives without scores, so the encode is still worth sending.
                        unsent: assignment.FullVerification is not null ? null : problem =>
                            Say(assignment, "measure", $"quality evidence could not be sent, so the server will measure: {problem.Message}", JobLogLevel.Warning));
                }
            }

            if (assignment.FullVerification is { } verification)
            {
                Say(assignment, "measure", "full verification on this worker");
                candidateHash ??= await HashAsync(pairing, assignment, RemoteStage.Measuring, candidate, cancellationToken);
                using var verifyPreviews = StartMeasuringPreviewLoop(previews, source, previewLifetime.Token);
                var evidence = await WhileRenewing(pairing, assignment, RemoteStage.Measuring, null,
                    cancellationToken, token => native is not null
                        ? native.Tools.VerifyAsync(source, candidate, verification, declaredHash!, candidateHash, token)
                        : FullVerification.MeasureAsync(ffmpegPath, source, candidate, verification, declaredHash ?? string.Empty, candidateHash, token, measurementFfmpegPath));
                if (nativeSearch)
                {
                    await ConfirmNativeIdentityAsync(pairing, assignment, source, declaredHash!, measuredEncoderHash, cancellationToken);
                    if (!string.Equals(candidateHash, await HashAsync(pairing, assignment, RemoteStage.Measuring, candidate, cancellationToken), StringComparison.OrdinalIgnoreCase))
                        throw new SidecarException("The verified candidate changed before delivery.", false);
                }
                await ReportAsync(pairing, assignment, RemoteStage.Measuring, cancellationToken,
                    token => client.ReportVerificationAsync(pairing, assignment.LeaseId, evidence, token));
            }

            Say(assignment, "transfer", "delivering");
            stageStarted = Stopwatch.GetTimestamp();
            await WhileRenewing(
                pairing, assignment, RemoteStage.Delivering, null, cancellationToken,
                async token =>
                {
                    await transfer.DeliverAsync(
                        pairing, assignment.LeaseId, candidate, declaredHash ?? string.Empty, null, token,
                        // Hashed already if the candidate was measured; the file can be tens of
                        // gigabytes and reading it twice buys nothing.
                        candidateHash);
                    return true;
                });

            Say(assignment, "transfer", $"delivered in {LogText.Duration(Stopwatch.GetElapsedTime(stageStarted))}");
            return new JobOutcome(assignment.JobId, true, "Delivered");
        }
        catch (OperationCanceledException) when (nativeSearch && cancellationToken.IsCancellationRequested)
        {
            // The helper may outlive a crashed native parent. Its surviving control channel
            // returns the lease before exit; stopping is not an opinion about the media file.
            var acknowledged = await HandBackWhileStoppingAsync(pairing, assignment);
            return new(assignment.JobId, false, acknowledged
                ? "Native work was interrupted; the server acknowledged the hand-back."
                : "Native work was interrupted; the server could not be reached, so it holds the job until its lease ends.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await HandBackWhileStoppingAsync(pairing, assignment);
            throw;
        }
        catch (SidecarException exception) when (exception.CapacityBlocked)
        {
            // Server staging storage or local capacity is exhausted; hand the lease back via
            // /capacity-unavailable so partial staging is freed without recording a refusal opinion.
            await HandBackAsync(assignment, () => client.ReleaseForCapacityAsync(pairing, assignment.LeaseId, CancellationToken.None), cancellationToken);
            return new JobOutcome(assignment.JobId, false, exception.Message, CapacityBlocked: true);
        }
        catch (SidecarException exception)
        {
            // The lease is gone, or the server refused the result. Giving it back is best effort:
            // if the lease has lapsed the server has already reclaimed it anyway.
            await HandBackAsync(assignment, () => client.ReleaseAsync(pairing, assignment.LeaseId, CancellationToken.None), cancellationToken);
            return new JobOutcome(assignment.JobId, false, exception.Message);
        }
        catch (Exception error) when (nativeSearch && error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            await HandBackAsync(assignment, () => client.ReleaseForCapacityAsync(pairing, assignment.LeaseId, CancellationToken.None), cancellationToken);
            return new(assignment.JobId, false, "The native workspace or tools became unavailable; the original was kept.", CapacityBlocked: true);
        }
        finally
        {
            previewLifetime.Cancel();
            if (artworkFetch is not null)
            {
                try { await artworkFetch.WaitAsync(TimeSpan.FromSeconds(1)); }
                catch (Exception) { }
            }
            if (previews is not null) await previews.WaitForIdleAsync();
            if (nativeWorkspace is not null)
            {
                var retired = nativeWorkspace.Cleanup();
                reportNativeRetirement?.Invoke(true, retired);
                if (!retired) Say(assignment, "cleanup", "native working files are retained for a later ownership-qualified cleanup.", JobLogLevel.Warning);
                nativeWorkspace.Dispose();
            }
            else if (nativeSearch) reportNativeRetirement?.Invoke(false, false);
            if (ownsScratch) TryDelete(scratch);
            reservation?.Dispose();
        }
    }

    /// <summary>Runs the server's encode. Null once it finished; otherwise the job was handed back and this says why.</summary>
    private async Task<JobOutcome?> EncodeAsync(
        StoredPairing pairing, Assignment assignment, IReadOnlyList<string> encodeArguments, string source, string candidatePrefix,
        JobPreviewSampler? previews, CancellationToken cancellationToken)
    {
        // Checked before it is run, never after. The server decides what to encode; it does
        // not get to name files on this machine, which runs as LocalSystem. A command outside
        // the contract is refused whole and the job handed back — a repaired command is one
        // nobody wrote. See AssignmentCommand.
        if (AssignmentCommand.Refuse(encodeArguments, assignment.OutputExtension, allowLinuxDevices) is { } refused)
        {
            await HandBackAsync(assignment, () => client.ReleaseAsync(pairing, assignment.LeaseId, CancellationToken.None), cancellationToken);
            return new JobOutcome(assignment.JobId, false, $"The encode command was refused. {refused.Reason}");
        }

        Say(assignment, "encode", $"encoding with {assignment.Encoder}");
        var candidate = CandidatePath.For(candidatePrefix, assignment.OutputExtension);
        var arguments = AssignmentPlaceholders.Resolve(encodeArguments, source, candidatePrefix);

        var encoded = 0d;
        var result = await WhileRenewing(
            pairing, assignment, RemoteStage.Encoding, () => encoded, cancellationToken,
            token => transcoder.RunAsync(
                ffmpegPath, arguments, new InlineProgress(seconds =>
                {
                    encoded = seconds;
                    ReportEncoded(assignment, source, seconds, previews, token);
                }), token, assignment.MaxCandidateBytes is { } maximum
                    ? new OutputSizeBudget(candidate, maximum) : null));

        if (result.SizeBudgetExceededAtBytes is { } observed)
        {
            await ReportAsync(pairing, assignment, RemoteStage.Encoding, cancellationToken,
                _ => client.ReportSizeBudgetExceededAsync(pairing, assignment.LeaseId, observed, CancellationToken.None));
            return new JobOutcome(assignment.JobId, false,
                $"Size saving: candidate exceeded the {assignment.MaxCandidateBytes:n0}-byte budget; the job was stopped.");
        }

        if (!result.Succeeded)
        {
            // Ctrl+C and a Windows shutdown end FFmpeg too, which says nothing about the file.
            cancellationToken.ThrowIfCancellationRequested();
            await HandBackAsync(assignment, () => client.ReleaseAfterFailureAsync(pairing, assignment.LeaseId,
                $"FFmpeg exited with code {result.ExitCode}.\n{result.ErrorTail}", CancellationToken.None), cancellationToken);
            return new JobOutcome(assignment.JobId, false,
                $"FFmpeg exited with code {result.ExitCode}. {FirstLine(result.ErrorTail)}");
        }
        return null;
    }

    private void ReportEncoded(Assignment assignment, string source, double seconds, JobPreviewSampler? previews, CancellationToken token)
    {
        observe?.Invoke(new MonitorJob(assignment.JobId, assignment.Title,
            assignment.Encoder, RemoteStage.Encoding, seconds, Kind: assignment.Kind));
        if (previews is not null) _ = previews.TrySampleAsync(source, seconds, token);
    }

    /// <summary>
    /// Why this worker must not run the super-resolution it was sent, or null. The server only offers what
    /// this worker proved, but a proof can be gone since, and the commands are checked like any other.
    /// </summary>
    private string? RefuseSuperResolution(Assignment assignment) => assignment.SuperResolution is not { } work ? null
        : superResolution?.OptionsFor(work) is null
            ? $"This worker has not proved {work.Engine} {work.Model} {work.Scale}x on GPU {work.GpuIndex}."
            : SuperResolutionCommand.Refuse(work, assignment.VideoEncoder, assignment.OutputExtension)?.Reason;

    /// <summary>
    /// Upscales with the pipeline the server uses, in this worker's own folder with its own engine. Null once
    /// the candidate is written; otherwise the job was handed back and this says why.
    /// </summary>
    private async Task<JobOutcome?> UpscaleAsync(
        StoredPairing pairing, Assignment assignment, RemoteSuperResolutionAssignment work, string scratch, string source,
        string candidatePrefix, JobPreviewSampler? previews, CancellationToken cancellationToken)
    {
        var options = SuperResolutionThreads.Apply(superResolution!.OptionsFor(work)!, work.ExpectedUpscaled, Environment.ProcessorCount);
        // A fresh folder inside the job's own, so whatever ends the job also removes the pictures.
        var workspace = Path.Combine(scratch, WorkerSuperResolution.JobFolder, Guid.NewGuid().ToString("N"));
        IReadOnlyList<string> Local(IReadOnlyList<string> arguments) =>
            [.. AssignmentPlaceholders.Resolve(arguments, source, candidatePrefix).Select(argument =>
                argument.Replace(Optimisarr.Core.Workers.WorkerProtocol.VideoPassPlaceholder, Path.Combine(workspace, "video"), StringComparison.Ordinal))];

        var encoded = 0d;
        var upscaled = 0;
        var request = new SuperResolutionRunRequest(
            ffmpegPath, options.BinaryPath, Local(work.DecoderArguments), Local(work.EncoderArguments),
            (input, output) => options.Engine.BuildArguments(input, output, options.ModelsPath, options),
            workspace, work.ExpectedUpscaled, work.ExpectedFrames, work.FramesPerBatch, work.WorstCaseBatchBytes,
            WorkerScratchBudget.WorkerSuperResolutionReserveBytes, SuperResolutionPipeline.StallLimit)
        {
            Finish = work.Finish is not { } finish ? null : new SuperResolutionFinish(
                Local(finish.Arguments), CandidatePath.For(candidatePrefix, assignment.OutputExtension), TimeSpan.FromSeconds(finish.ReadAllowanceSeconds)),
        };

        Say(assignment, "encode", $"upscaling {work.SourcePicture.Width}x{work.SourcePicture.Height} to {work.ExpectedUpscaled.Width}x{work.ExpectedUpscaled.Height} "
            + $"with {options.RunDescription} on GPU {work.GpuIndex}, {work.FramesPerBatch} pictures at a time, encoding with {assignment.Encoder}");
        var lastSaid = Stopwatch.GetTimestamp();
        SuperResolutionRunResult result;
        try
        {
            result = await WhileRenewing(pairing, assignment, RemoteStage.Encoding, () => encoded, cancellationToken,
                token => SuperResolutionPipeline.RunAsync(request, new SuperResolutionRunHooks(
                    FreeBytes: freeScratchBytes ?? (() => NativeWorkingVolume.Read(scratchRoot, () => null)?.Disk),
                    // Pausing a worker stops it asking for jobs and never suspends one that is running, so
                    // silence here is always a stall.
                    IsPaused: () => false,
                    TrackProcess: _ => null,
                    ReportProgress: fraction =>
                    {
                        encoded = fraction * (work.ExpectedFrames ?? 0) / work.FrameRate;
                        ReportEncoded(assignment, source, encoded, previews, token);
                        return Task.CompletedTask;
                    },
                    ReportBatchCompleted: (_, written, expected) =>
                    {
                        upscaled = written;
                        // A film has hundreds of batches, so the log gets one line a minute at most.
                        if (Stopwatch.GetElapsedTime(lastSaid) < TimeSpan.FromMinutes(1)) return;
                        lastSaid = Stopwatch.GetTimestamp();
                        Say(assignment, "encode", $"upscaled {written}{(expected is null ? "" : $" of about {expected}")} pictures");
                    },
                    DeleteDirectory: JobScratch.Delete), token));
        }
        // An engine or FFmpeg removed since it was proved, or a work folder that stopped being writable.
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            result = new(-1, $"Super-resolution could not run: {error.Message}", null);
        }
        if (result.ExitCode == 0) return null;

        // As for an encode: a tool that ended along with its worker says nothing about the file.
        cancellationToken.ThrowIfCancellationRequested();
        var problem = result.Error ?? "Super-resolution failed.";
        if (result.OutOfSpace && upscaled == 0)
        {
            await HandBackAsync(assignment, () => client.ReleaseForCapacityAsync(pairing, assignment.LeaseId, CancellationToken.None), cancellationToken);
            return new JobOutcome(assignment.JobId, false, problem, CapacityBlocked: true);
        }
        // A capacity return is offered again every ten minutes. A film that outgrew its estimate would then
        // fetch the source and spend the same hours on the GPU each time, so this counts as a failure: the
        // wait grows with every one, and three workers failing it ends the offers.
        if (result.OutOfSpace) problem = $"The working space ran out after {upscaled} upscaled pictures. {problem}";
        await HandBackAsync(assignment, () => client.ReleaseAfterFailureAsync(pairing, assignment.LeaseId, $"{problem}\n{Tail(result.Log)}", CancellationToken.None), cancellationToken);
        return new JobOutcome(assignment.JobId, false, problem);
    }

    // The last lines are where FFmpeg and the engines say what went wrong.
    private static string Tail(string? log) =>
        string.Join('\n', (log ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).TakeLast(12));

    /// <summary>Reads a whole film, which can take longer than the server holds a job for, so the lease is renewed meanwhile.</summary>
    private Task<string> HashAsync(StoredPairing pairing, Assignment assignment, RemoteStage stage, string path, CancellationToken cancellationToken) =>
        WhileRenewing(pairing, assignment, stage, null, cancellationToken, token => _hash(path, token));

    private async Task ConfirmNativeIdentityAsync(
        StoredPairing pairing, Assignment assignment, string source, string sourceHash, string? encoderHash, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (encoderHash is not { Length: 64 } || !encoderHash.All(Uri.IsHexDigit)
            || !string.Equals(encoderHash, await HashAsync(pairing, assignment, RemoteStage.Measuring, ffmpegPath, token), StringComparison.OrdinalIgnoreCase)
            || !string.Equals(sourceHash, await HashAsync(pairing, assignment, RemoteStage.Measuring, source, token), StringComparison.OrdinalIgnoreCase))
            throw new SidecarException("The original or encoder changed after quality measurement; the candidate was not delivered.", false);
    }

    /// <summary>
    /// Measures each candidate the server asks for, until it stops asking, and returns the encode
    /// it settled on.
    ///
    /// <para>Bounded by the server, which sends at most four candidates and then names one. Null
    /// when a measurement could not be made: the job goes back rather than being encoded at a
    /// quality nobody chose. Falling through to the assignment's own arguments would run the whole
    /// title at the library's baseline, discard everything the search measured, and look like a
    /// perfectly successful job — the worst kind of wrong.</para>
    /// </summary>
    /// <summary>What the search settled on, or why it did not.</summary>
    private readonly record struct SearchOutcome(IReadOnlyList<string>? Arguments, string? Reason)
    {
        public static SearchOutcome Failed(string reason) => new(null, reason);

        public static SearchOutcome Settled(IReadOnlyList<string> arguments) => new(arguments, null);
    }

    private async Task<SearchOutcome> SearchAsync(
        StoredPairing pairing,
        Assignment assignment,
        AdaptiveSearchStep first,
        string scratch,
        string source,
        CancellationToken cancellationToken)
    {
        var step = first;

        // The server bounds its own search at four candidates, but this machine should not depend
        // on that to stop: a bound only the other end enforces is not a bound. Twice the expected
        // number leaves ordinary searches untouched and still ends a conversation that has stopped
        // making sense.
        const int MaximumCandidates = 8;

        for (var attempt = 0; ; attempt++)
        {
            if (attempt >= MaximumCandidates)
            {
                return SearchOutcome.Failed(
                    $"The search did not settle after {MaximumCandidates} candidates.");
            }

            Say(assignment, "measure", $"measuring quality {step.Quality}");

            var measured = await WhileRenewing(
                pairing, assignment, RemoteStage.Measuring, null, cancellationToken,
                token => MeasureCandidateAsync(step, assignment, scratch, source, token));
            if (!measured.Measured)
            {
                return SearchOutcome.Failed(measured.Reason!);
            }

            AdaptiveSearchDirection? answer = null;
            try
            {
                await ReportAsync(pairing, assignment, RemoteStage.Measuring, cancellationToken, async token =>
                    answer = await client.ReportAdaptiveProbeAsync(
                        pairing, assignment.LeaseId, step.Quality, measured.WindowBytes!, measured.Logs!, token));
            }
            catch (SidecarException exception)
            {
                return SearchOutcome.Failed(
                    $"The measurement of quality {step.Quality} could not be reported: {exception.Message}");
            }

            var direction = answer!;
            if (direction.NextStep is { } next)
            {
                step = next;
                continue;
            }

            Say(assignment, "measure", $"search chose quality {direction.SelectedQuality?.ToString() ?? "?"}");

            // The arguments that come back name the chosen quality. Without them there is nothing
            // safe to encode: the assignment's own were fixed before the search ran, so using them
            // would run the whole title at the library's value and discard the search.
            return direction.Arguments is { Count: > 0 } chosen
                ? SearchOutcome.Settled(chosen)
                : SearchOutcome.Failed(
                    "The server chose a quality but sent no command to encode it with.");
        }
    }

    /// <summary>
    /// Encodes one candidate's sample windows and scores each, returning the bytes and raw logs.
    ///
    /// <para>Null when any part could not be done. A partial answer is worse than none: the server
    /// pools the windows into a single score, so a missing window is a different measurement rather
    /// than a smaller one.</para>
    /// </summary>
    /// <summary>
    /// Scores the finished candidate against the source, with the server's own commands, and hands
    /// back the raw libvmaf logs.
    ///
    /// <para>Null when it could not be done. That is not a job failure — the caller delivers
    /// anyway and the server measures for itself — so the reasons are logged rather than returned.
    /// The scratch directory is deleted on every exit path, so a measurement that comes back wrong
    /// is undiagnosable afterwards unless the command, the shift applied and the score are written
    /// down as they happen.</para>
    /// </summary>
    private async Task<IReadOnlyList<string>?> MeasureCandidateForVerificationAsync(
        Assignment assignment,
        string scratch,
        string source,
        string candidate,
        CancellationToken cancellationToken)
    {
        var asked = await ChooseCommandsAsync(assignment, source, candidate, cancellationToken);
        var commands = new List<IReadOnlyList<string>>(asked.Count);
        foreach (var command in asked)
        {
            var prepared = await PrepareCandidateFormatAsync(command, candidate, cancellationToken);
            if (prepared is null) return null;
            commands.Add(prepared);
        }

        // A dropped frame can change alignment later in the file. Each sampled window must
        // measure its own shift against the pictures it will score.
        var frameSeconds = commands.Any(command => command.Any(argument =>
                argument.Contains(MeasurementPlaceholders.DistortedShift, StringComparison.Ordinal)))
            ? await ProbeFrameSecondsAsync(source, cancellationToken) ?? 1d / 25
            : (double?)null;

        var logs = new List<string>(commands.Count);
        for (var index = 0; index < commands.Count; index++)
        {
            string? distortedShift = null;
            if (commands[index].Any(argument =>
                argument.Contains(MeasurementPlaceholders.DistortedShift, StringComparison.Ordinal)))
            {
                distortedShift = await TimelineAlignment.MeasureAsync(
                    transcoder, measurementFfmpegPath ?? ffmpegPath, commands[index], source, candidate, frameSeconds!.Value,
                    scratch, cancellationToken);
                if (distortedShift is null)
                {
                    Say(assignment, "measure", $"window {index} could not be aligned; "
                        + (assignment.FullVerification is null
                            ? "the server will score this itself"
                            : "strict verification will fail without server fallback"), JobLogLevel.Warning);
                    return null;
                }
            }

            Say(assignment, "measure", $"measuring window {index + 1}/{commands.Count}, "
                + $"distorted shift {distortedShift ?? "none"}");
            if (MeasurementCommand.Refuse(commands[index]) is { } refused)
            {
                Say(assignment, "measure", $"the command to measure window {index} was refused. {refused.Reason}", JobLogLevel.Warning);
                return null;
            }

            var log = Path.Combine(scratch, $"vmaf-{index}.json");
            var scored = await transcoder.RunAsync(
                measurementFfmpegPath ?? ffmpegPath,
                MeasurementPlaceholders.Resolve(
                    commands[index], candidate, source, log, distortedShift),
                null,
                cancellationToken);

            if (!scored.Succeeded || !File.Exists(log))
            {
                Say(assignment, "measure", $"window {index} could not be measured "
                    + $"(FFmpeg exit {scored.ExitCode}): {scored.ErrorTail}", JobLogLevel.Warning);
                return null;
            }

            var contents = await File.ReadAllTextAsync(log, cancellationToken);
            if (contents.Length == 0)
            {
                Say(assignment, "measure", $"window {index} produced an empty libvmaf log", JobLogLevel.Warning);
                return null;
            }

            // Said per window, because a measurement that comes back wrong is otherwise
            // undiagnosable after the fact: the scratch directory goes on every exit path, so the
            // log this score came from exists nowhere once the job ends. A window full of
            // zero-scoring frames beside a respectable average is the signature of two timelines
            // misaligned rather than of a bad encode, and knowing which window is the diagnosis.
            if (VmafLogSummary.Of(contents) is { } summary)
            {
                Say(assignment, "measure", $"window {index} {summary}");
            }

            logs.Add(contents);
            TryDeleteFile(log);
        }

        return logs;
    }

    /// <summary>
    /// The frame-by-frame windows when the candidate holds exactly the source's frames, otherwise
    /// the timestamp-paired ones. An encode can keep every frame and still stamp stretches of them a
    /// frame early; pairing on timestamps then compares each picture with its neighbour (#269). A
    /// count that cannot be read keeps the timestamp pairing every older server asked for.
    /// </summary>
    private async Task<IReadOnlyList<IReadOnlyList<string>>> ChooseCommandsAsync(
        Assignment assignment, string source, string candidate, CancellationToken cancellationToken)
    {
        if (assignment.Quality.FramePairedCommands is not { Count: > 0 } framePaired
            || framePaired.Count != assignment.Quality.Commands.Count)
        {
            return assignment.Quality.Commands;
        }

        var sourceFrames = await CountFramesAsync(source, cancellationToken);
        var candidateFrames = await CountFramesAsync(candidate, cancellationToken);
        var paired = FramePairing.Applies(sourceFrames, candidateFrames);
        Say(assignment, "measure", $"{candidateFrames?.ToString() ?? "unknown"} candidate frames, "
            + $"{sourceFrames?.ToString() ?? "unknown"} source frames; pairing "
            + (paired ? "frames by number" : "by timestamp"));
        if (!paired)
        {
            return assignment.Quality.Commands;
        }

        // The server placed these windows at the rate the source reports, before anyone counted it.
        // A variable-frame-rate source holds fewer pictures than that, and a window past its last
        // frame scores nothing, so such a window is measured by timestamp instead.
        var chosen = framePaired
            .Select((command, index) => FramePairing.FitsWithin(command, sourceFrames!.Value)
                ? command
                : assignment.Quality.Commands[index])
            .ToList();
        var outside = chosen.Where((command, index) => !ReferenceEquals(command, framePaired[index])).Count();
        if (outside > 0)
        {
            Say(assignment, "measure", $"{outside} frame window(s) reach past the source's "
                + $"{sourceFrames} frames; measuring them by timestamp");
        }
        return chosen;
    }

    private async Task<int?> CountFramesAsync(string file, CancellationToken cancellationToken)
    {
        if (FfprobeBeside(ffmpegPath) is not { } probe)
        {
            return null;
        }

        var result = await transcoder.ProbeAsync(probe, FramePairing.CountArguments(file), cancellationToken);
        return result.ExitCode == 0 ? FramePairing.ParseCount(result.Output) : null;
    }

    /// <summary>How long one picture of this file lasts, or null when ffprobe cannot say.</summary>
    private async Task<double?> ProbeFrameSecondsAsync(string file, CancellationToken cancellationToken)
    {
        var probe = FfprobeBeside(ffmpegPath);
        if (probe is null)
        {
            return null;
        }

        var result = await transcoder.ProbeAsync(
            probe, TimelineAlignment.FrameRateArguments(file), cancellationToken);
        return result.ExitCode == 0 ? TimelineAlignment.FrameSeconds(result.Output) : null;
    }


    /// <summary>
    /// ffprobe next to the FFmpeg this machine was told to use, or nothing.
    ///
    /// <para>Next to it rather than from the PATH: a sidecar with a bundled FFmpeg and a different
    /// FFmpeg on the PATH would otherwise probe with one and encode with the other, and the whole
    /// point of the lead is that it describes these two files as this FFmpeg reads them.</para>
    /// </summary>
    internal static string? FfprobeBeside(string ffmpeg)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(ffmpeg));
        if (string.IsNullOrEmpty(directory))
        {
            return null;
        }

        var name = Path.GetFileName(ffmpeg);
        var probe = Path.Combine(
            directory,
            name.Replace("ffmpeg", "ffprobe", StringComparison.OrdinalIgnoreCase));
        return File.Exists(probe) ? probe : null;
    }

    /// <summary>
    /// What measuring one candidate produced, or why it produced nothing.
    ///
    /// <para><see cref="Reason"/> is the whole point. Every failure below used to return a bare
    /// null, which the search turned into "a sample encode or its measurement could not be
    /// completed" — five different problems wearing one sentence, and none of them naming the
    /// window, the quality, or a word of what FFmpeg said. PICARD handed back every job it was
    /// ever offered with exactly that line and nothing else to go on.</para>
    /// </summary>
    private readonly record struct CandidateMeasurement(
        IReadOnlyList<long>? WindowBytes, IReadOnlyList<string>? Logs, string? Reason)
    {
        public static CandidateMeasurement Failed(string reason) => new(null, null, reason);

        /// <summary>
        /// One byte count per sample window, in command order, so the server's size forecast can
        /// compare each with the source's own bytes over the same scenes.
        /// </summary>
        public static CandidateMeasurement Ok(IReadOnlyList<long> windowBytes, IReadOnlyList<string> logs) =>
            new(windowBytes, logs, null);

        public bool Measured => Reason is null;
    }

    private async Task<CandidateMeasurement> MeasureCandidateAsync(
        AdaptiveSearchStep step,
        Assignment assignment,
        string scratch,
        string source,
        CancellationToken cancellationToken)
    {
        if (step.SampleCommands.Count != step.Measurement.Commands.Count)
        {
            return CandidateMeasurement.Failed(
                $"The server sent {step.SampleCommands.Count} sample encode(s) and "
                + $"{step.Measurement.Commands.Count} command(s) to score them with.");
        }

        var windowBytes = new List<long>(step.SampleCommands.Count);
        var logs = new List<string>(step.SampleCommands.Count);

        for (var index = 0; index < step.SampleCommands.Count; index++)
        {
            var samplePrefix = Path.Combine(scratch, $"sample-q{step.Quality}-{index}");
            var sample = CandidatePath.For(samplePrefix, assignment.OutputExtension);
            var log = Path.Combine(scratch, $"sample-vmaf-q{step.Quality}-{index}.json");

            // A sample encode is the same contract as the real one — same placeholders, same
            // machine — and there are a dozen of them per job, so it is the larger surface of the
            // two rather than the smaller.
            if (AssignmentCommand.Refuse(step.SampleCommands[index], assignment.OutputExtension, allowLinuxDevices) is { } refused)
            {
                return CandidateMeasurement.Failed(
                    $"The sample encode for quality {step.Quality} was refused. {refused.Reason}");
            }

            var encode = await transcoder.RunAsync(
                ffmpegPath,
                AssignmentPlaceholders.Resolve(step.SampleCommands[index], source, samplePrefix),
                null,
                cancellationToken);
            if (!encode.Succeeded)
            {
                return CandidateMeasurement.Failed(
                    $"Sample {index + 1} at quality {step.Quality} would not encode "
                    + $"(FFmpeg exit {encode.ExitCode}): {encode.ErrorTail}");
            }

            if (!File.Exists(sample) || new FileInfo(sample).Length <= 0)
            {
                return CandidateMeasurement.Failed(
                    $"Sample {index + 1} at quality {step.Quality} encoded to nothing at all.");
            }

            windowBytes.Add(new FileInfo(sample).Length);

            // A sample begins at its own first picture, so there is no lead to remove — unlike a
            // finished candidate, where the measured window is a slice of a whole file.
            if (MeasurementCommand.Refuse(step.Measurement.Commands[index]) is { } refusedScore)
            {
                return CandidateMeasurement.Failed(
                    $"The command to score sample {index + 1} was refused. {refusedScore.Reason}");
            }

            var prepared = await PrepareCandidateFormatAsync(step.Measurement.Commands[index], sample, cancellationToken);
            if (prepared is null) return CandidateMeasurement.Failed("The sample's actual format could not be established for VMAF v1.");
            var scored = await transcoder.RunAsync(
                measurementFfmpegPath ?? ffmpegPath,
                MeasurementPlaceholders.Resolve(
                    prepared, sample, source, log),
                null,
                cancellationToken);
            if (!scored.Succeeded)
            {
                return CandidateMeasurement.Failed(
                    $"Sample {index + 1} at quality {step.Quality} would not score "
                    + $"(FFmpeg exit {scored.ExitCode}): {scored.ErrorTail}");
            }

            if (!File.Exists(log))
            {
                return CandidateMeasurement.Failed(
                    $"Scoring sample {index + 1} at quality {step.Quality} wrote no libvmaf log.");
            }

            var sampleLog = await File.ReadAllTextAsync(log, cancellationToken);
            // The search is most of what a job spends its time on, and a sample window that scores
            // near zero is why a search settles somewhere absurd. Said here as well as for the
            // final measurement, so the two can be compared.
            if (VmafLogSummary.Of(sampleLog) is { } summary)
            {
                Say(assignment, "measure", $"quality {step.Quality} window {index} {summary}");
            }

            logs.Add(sampleLog);

            // Removed as they are measured. Four candidates across three windows is a dozen sample
            // encodes, and keeping them would need as much scratch again as the job itself.
            TryDeleteFile(sample);
            TryDeleteFile(log);
        }

        return CandidateMeasurement.Ok(windowBytes, logs);
    }

    private async Task<IReadOnlyList<string>?> PrepareCandidateFormatAsync(
        IReadOnlyList<string> command, string candidate, CancellationToken cancellationToken)
    {
        if (!CandidateVideoFormat.Required(command)) return command;
        if (MeasurementCommand.Refuse(command) is not null || FfprobeBeside(ffmpegPath) is not { } probe) return null;
        var result = await transcoder.ProbeAsync(probe, CandidateVideoFormat.ProbeArguments(candidate), cancellationToken);
        var prepared = result.ExitCode == 0 ? CandidateVideoFormat.Resolve(command, result.Output) : null;
        if (prepared is null)
        {
            const string problem = "VMAF v1 requires a valid candidate width, height and 8/10-bit format; measurement stopped.";
            report?.Invoke(problem);
            JobLogWriter.Say("measure", problem, JobLogLevel.Warning);
        }
        return prepared;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Offers the scores, and says whether the server took them.</summary>
    private async Task OfferQualityAsync(
        StoredPairing pairing, Assignment assignment, string sourceHash, string candidateHash, IReadOnlyList<string> logs, CancellationToken token)
    {
        var offered = await client.ReportQualityAsync(pairing, assignment.LeaseId, sourceHash, candidateHash, logs, token);
        Say(assignment, "measure", offered
            ? "quality evidence accepted, so the server need not measure"
            : assignment.FullVerification is null
                ? "quality evidence was not accepted; the server will measure"
                : "quality evidence was not accepted; strict verification will fail this job",
            offered ? JobLogLevel.Info : JobLogLevel.Warning);
    }

    /// <summary>
    /// Tells the server something the job cannot go on without, again and again while it is away. The
    /// lease is kept alive meanwhile, and losing it ends the wait.
    /// </summary>
    /// <param name="unsent">What to do instead of failing when the server never takes the report. A lost lease still fails.</param>
    private Task ReportAsync(StoredPairing pairing, Assignment assignment, RemoteStage stage, CancellationToken cancellationToken,
        Func<CancellationToken, Task> send, Action<SidecarException>? unsent = null) =>
        WhileRenewing(pairing, assignment, stage, null, cancellationToken, async token =>
        {
            try
            {
                return await ServerRetry.RunAsync(async () => { await send(token); return true; }, _retryPause, _leaseLifetime, ServerRetry.SayWaiting, token);
            }
            catch (SidecarException problem) when (unsent is not null)
            {
                unsent(problem);
                return false;
            }
        });

    /// <summary>Hands the job back while the server could still be holding it, which is counted from when the lease was last heard of.</summary>
    private Task HandBackAsync(Assignment assignment, Func<Task> release, CancellationToken stopping) =>
        ServerRetry.HandBackAsync(release, stopping, _leaseLifetime - SinceHeard(assignment), _retryPause);

    /// <summary>
    /// Hands the job back because this worker is stopping, which is no opinion about the file. It is asked only
    /// once: without an answer the server takes the job back by itself when the lease ends.
    /// </summary>
    private async Task<bool> HandBackWhileStoppingAsync(StoredPairing pairing, Assignment assignment)
    {
        using var limit = new CancellationTokenSource(_stoppingLimit);
        try
        {
            await client.ReleaseForInterruptionAsync(pairing, assignment.LeaseId, limit.Token);
            return true;
        }
        catch (Exception problem) when (problem is HttpRequestException or OperationCanceledException or IOException)
        {
            JobLogWriter.Say("connection", $"The job could not be handed back, so the server holds it until its lease ends: {problem.Message}", JobLogLevel.Warning);
            return false;
        }
    }

    private TimeSpan SinceHeard(Assignment assignment) =>
        _lastHeard.TryGetValue(assignment.LeaseId, out var heard) ? Stopwatch.GetElapsedTime(heard) : TimeSpan.Zero;

    /// <summary>
    /// Runs one stage while keeping the lease alive, and stops the stage the moment the lease is
    /// refused.
    /// </summary>
    private async Task<T> WhileRenewing<T>(
        StoredPairing pairing,
        Assignment assignment,
        RemoteStage stage,
        Func<double>? encodedSeconds,
        CancellationToken cancellationToken,
        Func<CancellationToken, Task<T>> work)
    {
        observe?.Invoke(new MonitorJob(assignment.JobId, assignment.Title, assignment.Encoder, stage, encodedSeconds?.Invoke(), Kind: assignment.Kind));
        using var stageCancelled = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        // Half the window the server allows, bounded: often enough that a slow renewal still lands
        // before the lease lapses, rarely enough not to be chatter.
        var interval = TimeSpan.FromSeconds(Math.Clamp(assignment.RenewWithinSeconds / 2.0, 5, 15));

        // The lease is only really gone when the server says so, or when it has lasted as long as it
        // can without a renewal. RenewWithinSeconds is only how often the server wants to hear from
        // this worker: giving up then threw away every job, an upscale's hours included, whenever the
        // server took longer than that to restart.
        var window = _leaseLifetime;
        var renewing = Task.Run(async () =>
        {
            var outOfTouch = false;
            while (!stageCancelled.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(interval, stageCancelled.Token);
                    observe?.Invoke(new MonitorJob(assignment.JobId, assignment.Title, assignment.Encoder, stage, encodedSeconds?.Invoke(), Kind: assignment.Kind));
                    await client.RenewAsync(
                        pairing, assignment.LeaseId, stage, encodedSeconds?.Invoke(), load(),
                        stageCancelled.Token);
                    _lastHeard[assignment.LeaseId] = Stopwatch.GetTimestamp();
                    if (outOfTouch) JobLogWriter.Say("connection", "Back in touch with the server");
                    outOfTouch = false;
                    continue;
                }
                // Only the end of the stage. A renewal that timed out is cancelled too, and it is one that
                // did not happen, like any other.
                catch (OperationCanceledException) when (stageCancelled.IsCancellationRequested)
                {
                    return;
                }
                catch (SidecarException problem) when (!problem.Recoverable)
                {
                    // The lease is no longer ours. Stop the work rather than finish an encode
                    // nobody will accept.
                    JobLogWriter.Say("connection", problem.Message, JobLogLevel.Warning);
                    await stageCancelled.CancelAsync();
                    return;
                }
                catch (Exception problem)
                {
                    if (!outOfTouch)
                        JobLogWriter.Say("connection", $"Lost touch with the server. Carrying on for up to {LogText.Duration(window)}: {problem.Message}", JobLogLevel.Warning);
                    outOfTouch = true;
                    // Every other reason is the same reason: a renewal that did not happen. What
                    // stopped it says nothing about whether the lease survives; only how long it
                    // has now been since one landed does.
                }

                if (SinceHeard(assignment) >= window)
                {
                    await stageCancelled.CancelAsync();
                    return;
                }
            }
        }, CancellationToken.None);

        try
        {
            return await work(stageCancelled.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new SidecarException(
                "The lease lapsed while this stage was running, so the work was stopped.",
                recoverable: false);
        }
        finally
        {
            await stageCancelled.CancelAsync();
            await renewing;
        }
    }

    private static string FirstLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Trim() ?? string.Empty;

    private static void TryDelete(string directory)
    {
        try
        {
            JobScratch.Delete(directory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            // A file still held open by a process that has not quite exited. The next run's sweep
            // will get it; failing the job over tidying would be absurd.
        }
    }
    // Progress<T> queues callbacks after a short encode can already have finished. Keeping this
    // small observer inline prevents stale encoding state arriving after verification or cleanup.
    private async Task FetchArtworkAsync(
        StoredPairing pairing,
        Assignment assignment,
        Action<int, byte[]> publish,
        CancellationToken cancellationToken)
    {
        try
        {
            var artwork = await client.ArtworkAsync(pairing, assignment.LeaseId, cancellationToken);
            if (artwork is { Bytes.Length: > 0 and <= MonitorProtocol.MaximumArtworkBytes }
                && !cancellationToken.IsCancellationRequested)
            {
                publish(assignment.JobId, artwork.Bytes);
            }
        }
        catch (Exception)
        {
            // Artwork is optional decoration for the local tray card; never disrupt the job.
        }
    }

    private static IDisposable? StartMeasuringPreviewLoop(
        JobPreviewSampler? previews, string source, CancellationToken parentToken)
    {
        if (previews is null) return null;
        var cts = CancellationTokenSource.CreateLinkedTokenSource(parentToken);
        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            double[] offsets = [0, 10, 20, 30, 45];
            var step = 0;
            while (!token.IsCancellationRequested)
            {
                await previews.TrySampleAsync(source, offsets[step % offsets.Length], token);
                step++;
                try { await Task.Delay(TimeSpan.FromSeconds(2), token); }
                catch (OperationCanceledException) { return; }
            }
        }, CancellationToken.None);
        return new CancelOnDispose(cts);
    }

    private sealed class CancelOnDispose(CancellationTokenSource cts) : IDisposable
    {
        public void Dispose()
        {
            cts.Cancel();
            cts.Dispose();
        }
    }

    private sealed class InlineProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
}
