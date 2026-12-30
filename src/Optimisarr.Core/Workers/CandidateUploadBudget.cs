using System.Globalization;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Queue;

namespace Optimisarr.Core.Workers;

/// <summary>Why a lease received its cumulative candidate upload byte budget.</summary>
public enum CandidateUploadBudgetMode
{
    /// <summary>Bounded by the size-saving gate plus small container/metadata headroom.</summary>
    SizeSaving,

    /// <summary>Stream-copy remux without a size-saving gate; permits modest container overhead.</summary>
    Remux,

    /// <summary>Size-saving gate disabled or disposable preview/calibration run; permits bounded expansion.</summary>
    Expanding,

    /// <summary>Lossless audio or still-image output without a size-saving gate.</summary>
    Lossless,

    /// <summary>Super-resolution upscale whose pixel area grows quadratically with scale.</summary>
    SuperResolution
}

/// <summary>Server-owned job/assignment facts used to derive a deterministic candidate upload budget.</summary>
public sealed record CandidateUploadContract(
    long SourceBytes,
    long? FrozenMaxCandidateBytes = null,
    bool RequireSizeReduction = true,
    bool IsDisposable = false,
    MediaKind Kind = MediaKind.Video,
    bool IsRemux = false,
    bool IsLosslessOutput = false,
    bool IsSuperResolution = false,
    int? SuperResolutionScale = null,
    double? MinimumSizeSavingPercent = null);

/// <summary>
/// Outcome of checking whether the staging volume has enough free space for incoming bytes
/// while keeping the configured free-space reserve intact.
/// </summary>
public sealed record StagingSpaceDecision(
    bool Allowed,
    long? AvailableBytes,
    long ReserveBytes,
    long IncomingBytes,
    string? Reason);

/// <summary>
/// Deterministic server-owned ingestion policy for remote worker candidate uploads.
///
/// <para>Every lease receives a finite cumulative byte ceiling derived solely from the server's
/// assignment contract — never from client headers — so neither a single-shot transfer nor a
/// sequence of resumable chunks can exhaust staging storage. Valid large sources and intentionally
/// expanding outputs (super-resolution upscales, lossless outputs, remuxes, and jobs whose
/// size-saving gate is off) receive generous but finite ceilings rather than an unbounded body
/// limit.</para>
/// </summary>
public sealed record CandidateUploadBudget(
    long MaxBytes,
    CandidateUploadBudgetMode Mode,
    TimeSpan IdleReadTimeout)
{
    private const long KiB = 1024;
    private const long MiB = 1024 * KiB;
    private const long GiB = 1024 * MiB;

    private const long RemuxMultiplier = 2;
    private const long ExpandingMultiplier = 4;
    private const long LosslessMultiplier = 8;

    /// <summary>
    /// Hard upper bound for any candidate upload request (512 GiB), replacing an unbounded
    /// request-body limit while accommodating large 4K Blu-ray remuxes and upscales.
    /// </summary>
    public const long AbsoluteCeilingBytes = 512L * GiB;

    /// <summary>
    /// Minimum container/muxing headroom added above a size-saving gate so valid candidates with
    /// small metadata or muxer overhead are inspected by the verification size gate rather than
    /// truncated during transport.
    /// </summary>
    public const long MinSizeSavingHeadroomBytes = 4L * MiB;

    /// <summary>Maximum container/muxing headroom added above a size-saving gate (1% of source, capped here).</summary>
    public const long MaxSizeSavingHeadroomBytes = 64L * MiB;

    /// <summary>Base headroom for non-size-saving and intentionally expanding outputs on small sources.</summary>
    public const long ExpandingHeadroomBytes = 64L * MiB;

    /// <summary>
    /// Minimum upload ceiling for non-size-saving still-image outputs, matching the native image
    /// perceptual sample budget (<see cref="RemotePerceptualProbeValidator.MaximumSampleBytes"/>).
    /// </summary>
    public const long ExpandingImageFloorBytes = RemotePerceptualProbeValidator.MaximumSampleBytes;

    /// <summary>Default bounded per-chunk/stream idle read timeout when no progress arrives.</summary>
    public static readonly TimeSpan DefaultIdleReadTimeout = TimeSpan.FromSeconds(60);

    public static readonly TimeSpan MinIdleReadTimeout = TimeSpan.FromSeconds(1);

    public static readonly TimeSpan MaxIdleReadTimeout = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Computes the cumulative byte budget for one lease/upload generation, or <c>null</c> when the
    /// contract lacks valid positive sizing inputs (fail closed).
    /// </summary>
    public static CandidateUploadBudget? Compute(
        CandidateUploadContract contract,
        TimeSpan? idleReadTimeout = null)
    {
        if (contract.SourceBytes < 0 || contract.FrozenMaxCandidateBytes is < 0)
        {
            return null;
        }

        var timeout = ResolveIdleReadTimeout(idleReadTimeout);

        // Upscaling grows the file by construction and turns off the size-saving gate
        // (SuperResolutionPolicy); check it before size-saving so an upscale is never squeezed.
        if (contract.IsSuperResolution)
        {
            if (contract.SourceBytes <= 0)
            {
                return null;
            }

            var scale = Math.Clamp(contract.SuperResolutionScale ?? 2, 2, 4);
            var multiplier = (long)scale * scale;
            return new CandidateUploadBudget(
                MultiplyAddClamped(contract.SourceBytes, multiplier, ExpandingHeadroomBytes),
                CandidateUploadBudgetMode.SuperResolution,
                timeout);
        }

        if (contract.RequireSizeReduction && !contract.IsDisposable)
        {
            if (contract.SourceBytes <= 0 && contract.FrozenMaxCandidateBytes is not > 0)
            {
                return null;
            }

            long sizeLimit;
            if (contract.FrozenMaxCandidateBytes is { } frozen)
            {
                sizeLimit = contract.SourceBytes > 0 ? Math.Min(frozen, contract.SourceBytes) : frozen;
            }
            else
            {
                // Matches VerificationEvaluator.SizeReduced: MinimumSizeSavingPercent applies only
                // to video re-encodes, never to remuxes, audio, or still images.
                var minimumSaving = contract.Kind == MediaKind.Video && !contract.IsRemux
                    ? contract.MinimumSizeSavingPercent
                    : null;
                sizeLimit = SizeBudget.MaxCandidateBytes(
                    contract.SourceBytes,
                    requireReduction: true,
                    disposable: false,
                    minimumSavingPercent: minimumSaving)
                    ?? (contract.SourceBytes - 1);
            }

            var headroom = Math.Clamp(
                contract.SourceBytes / 100,
                MinSizeSavingHeadroomBytes,
                MaxSizeSavingHeadroomBytes);
            return new CandidateUploadBudget(
                AddClamped(sizeLimit, headroom),
                CandidateUploadBudgetMode.SizeSaving,
                timeout);
        }

        if (contract.SourceBytes <= 0)
        {
            return null;
        }

        if (contract.IsLosslessOutput)
        {
            var max = MultiplyAddClamped(contract.SourceBytes, LosslessMultiplier, ExpandingHeadroomBytes);
            if (contract.Kind == MediaKind.Image)
            {
                max = Math.Max(max, ExpandingImageFloorBytes);
            }

            return new CandidateUploadBudget(max, CandidateUploadBudgetMode.Lossless, timeout);
        }

        if (contract.IsRemux)
        {
            return new CandidateUploadBudget(
                MultiplyAddClamped(contract.SourceBytes, RemuxMultiplier, ExpandingHeadroomBytes),
                CandidateUploadBudgetMode.Remux,
                timeout);
        }

        var expandingMax = MultiplyAddClamped(contract.SourceBytes, ExpandingMultiplier, ExpandingHeadroomBytes);
        if (contract.Kind == MediaKind.Image)
        {
            expandingMax = Math.Max(expandingMax, ExpandingImageFloorBytes);
        }

        return new CandidateUploadBudget(expandingMax, CandidateUploadBudgetMode.Expanding, timeout);
    }

    /// <summary>Overflow-safe check for whether appending <paramref name="incomingBytes"/> stays within budget.</summary>
    public static bool CanAppend(long currentBytes, long incomingBytes, long maxBytes) =>
        currentBytes >= 0
        && incomingBytes >= 0
        && maxBytes >= 0
        && currentBytes <= maxBytes
        && incomingBytes <= maxBytes - currentBytes;

    /// <summary>Clamps a configured idle read timeout to a positive, bounded window.</summary>
    public static TimeSpan ResolveIdleReadTimeout(TimeSpan? configured)
    {
        if (configured is not { } timeout || timeout <= TimeSpan.Zero)
        {
            return DefaultIdleReadTimeout;
        }

        if (timeout < MinIdleReadTimeout)
        {
            return MinIdleReadTimeout;
        }

        return timeout > MaxIdleReadTimeout ? MaxIdleReadTimeout : timeout;
    }

    /// <summary>
    /// Checks whether the staging volume has room for <paramref name="incomingBytes"/> without
    /// dropping below <paramref name="reserveBytes"/>. A null probe allows the write rather than
    /// permanently halting unmeasurable virtual mounts (consistent with dispatch policy).
    /// </summary>
    public static StagingSpaceDecision CheckFreeSpace(
        long? availableFreeBytes,
        long reserveBytes,
        long incomingBytes)
    {
        var effectiveReserve = Math.Max(0, reserveBytes);
        var requiredIncoming = Math.Max(0, incomingBytes);
        if (availableFreeBytes is not { } free)
        {
            return new StagingSpaceDecision(true, null, effectiveReserve, requiredIncoming, null);
        }

        if (free < effectiveReserve || free - effectiveReserve < requiredIncoming)
        {
            return new StagingSpaceDecision(
                false,
                free,
                effectiveReserve,
                requiredIncoming,
                $"Staging volume has {FormatBytes(free)} free, which is not enough for {FormatBytes(requiredIncoming)} while keeping the {FormatBytes(effectiveReserve)} free-space reserve.");
        }

        return new StagingSpaceDecision(true, free, effectiveReserve, requiredIncoming, null);
    }

    private static long MultiplyAddClamped(long value, long multiplier, long add)
    {
        if (value <= 0)
        {
            return Math.Min(Math.Max(0, add), AbsoluteCeilingBytes);
        }

        if (multiplier > 0 && value > (AbsoluteCeilingBytes - add) / multiplier)
        {
            return AbsoluteCeilingBytes;
        }

        return Math.Min(value * multiplier + add, AbsoluteCeilingBytes);
    }

    private static long AddClamped(long a, long b)
    {
        if (a >= AbsoluteCeilingBytes || b >= AbsoluteCeilingBytes - a)
        {
            return AbsoluteCeilingBytes;
        }

        return Math.Max(0, a + b);
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        double value = Math.Max(0, bytes);
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return string.Format(CultureInfo.InvariantCulture, "{0:0.#} {1}", value, units[unit]);
    }
}
