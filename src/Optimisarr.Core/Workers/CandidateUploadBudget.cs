using System.Globalization;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Queue;

namespace Optimisarr.Core.Workers;

/// <summary>Why a lease received its cumulative candidate upload byte budget.</summary>
public enum CandidateUploadBudgetMode
{
    /// <summary>Bounded by the size-saving gate plus small container/metadata headroom.</summary>
    SizeSaving,

    /// <summary>
    /// Size-saving gate disabled or disposable preview/calibration run; bounded by a generous
    /// duration/resolution ceiling (or the absolute ceiling when media timing is unavailable).
    /// </summary>
    Unconstrained
}

/// <summary>Server-owned job/assignment facts used to derive a deterministic candidate upload budget.</summary>
public sealed record CandidateUploadContract(
    long SourceBytes,
    long? FrozenMaxCandidateBytes = null,
    bool RequireSizeReduction = true,
    bool IsDisposable = false,
    MediaKind Kind = MediaKind.Video,
    bool IsRemux = false,
    double? MinimumSizeSavingPercent = null,
    double? DurationSeconds = null,
    int? Width = null,
    int? Height = null,
    double? FrameRate = null,
    int? SuperResolutionScale = null);

/// <summary>
/// Outcome of checking whether the staging volume has enough free space for incoming bytes
/// while keeping the configured free-space reserve intact.
/// </summary>
public sealed record StagingSpaceDecision(
    bool Allowed,
    long? AvailableBytes,
    long ReserveBytes,
    long IncomingBytes,
    string? Reason,
    long ReclaimableBytes = 0);

/// <summary>
/// Deterministic server-owned ingestion policy for remote worker candidate uploads.
///
/// <para>Every lease receives a finite cumulative byte ceiling derived solely from the server's
/// assignment contract — never from client headers — so neither a single-shot transfer nor a
/// sequence of resumable chunks can exhaust staging storage. Size-saving jobs stay tightly bound
/// to the size gate plus small container/muxing headroom; jobs with the size-saving gate disabled
/// (such as high-expansion compatibility H.264 re-encodes from AV1/HEVC sources) derive a generous
/// ceiling from duration and picture dimensions (falling back to <see cref="AbsoluteCeilingBytes"/>
/// when timing is unavailable) rather than a low source-size multiplier.</para>
/// </summary>
public sealed record CandidateUploadBudget(
    long MaxBytes,
    CandidateUploadBudgetMode Mode,
    TimeSpan IdleReadTimeout)
{
    private const long KiB = 1024;
    private const long MiB = 1024 * KiB;
    private const long GiB = 1024 * MiB;

    private const double Reference1080pPixels = 1920.0 * 1080.0;

    /// <summary>Reference frame rate (30 fps) for scaling unconstrained video upload ceilings.</summary>
    public const double ReferenceVideoFrameRate = 30.0;

    /// <summary>
    /// Generous 1080p30 video ceiling when the size-saving gate is off (~419 Mbps / 50 MiB/s),
    /// comfortably accommodating high-expansion compatibility encodes (such as AV1 film grain to
    /// H.264 CRF 16 or synthetic CRF 0/10 masters) while still capping runaway uploads by duration,
    /// picture dimensions, and frame rate.
    /// </summary>
    public const long Video1080pCeilingBytesPerSecond = 50L * MiB;

    public const long MinVideoCeilingBytesPerSecond = 16L * MiB;

    public const long MaxVideoCeilingBytesPerSecond = 500L * MiB;

    public const long UnknownResolutionVideoCeilingBytesPerSecond = 100L * MiB;

    /// <summary>Generous audio ceiling when the size-saving gate is off (~16.8 Mbps / 2 MiB/s).</summary>
    public const long AudioCeilingBytesPerSecond = 2L * MiB;

    /// <summary>
    /// Hard upper bound for any candidate upload request (512 GiB), replacing an unbounded
    /// request-body limit while accommodating large high-bitrate and compatibility encodes.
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

    /// <summary>Base container/metadata headroom for unconstrained outputs.</summary>
    public const long ExpandingHeadroomBytes = 64L * MiB;

    /// <summary>
    /// Minimum upload ceiling for unconstrained still-image outputs, matching the native image
    /// perceptual sample budget (<see cref="RemotePerceptualProbeValidator.MaximumSampleBytes"/>).
    /// </summary>
    public const long ExpandingImageFloorBytes = RemotePerceptualProbeValidator.MaximumSampleBytes;

    /// <summary>Default bounded per-read idle timeout when no data arrives from the worker.</summary>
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

        if (contract.RequireSizeReduction && !contract.IsDisposable)
        {
            if (contract.SourceBytes <= 0 && contract.FrozenMaxCandidateBytes is not > 0)
            {
                return null;
            }

            long sizeLimit;
            var videoReencoded = !contract.IsRemux;
            var derivedSizeLimit = SizeBudget.MaxCandidateBytes(
                contract.SourceBytes,
                requireReduction: true,
                disposable: false,
                contract.Kind,
                videoReencoded,
                contract.MinimumSizeSavingPercent);
            if (contract.FrozenMaxCandidateBytes is { } frozen)
            {
                sizeLimit = contract.SourceBytes > 0 ? Math.Min(frozen, contract.SourceBytes) : frozen;
                // Non-video-reencode jobs never apply MinimumSizeSavingPercent in verification, so
                // an over-tight persisted limit must never tighten the upload budget below source - 1.
                if (derivedSizeLimit is { } derived
                    && !SizeBudget.AppliesVideoSavingRules(contract.Kind, videoReencoded)
                    && sizeLimit < derived)
                {
                    sizeLimit = derived;
                }
            }
            else
            {
                sizeLimit = derivedSizeLimit ?? (contract.SourceBytes - 1);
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

        return new CandidateUploadBudget(
            ComputeUnconstrainedMaxBytes(contract),
            CandidateUploadBudgetMode.Unconstrained,
            timeout);
    }

    /// <summary>
    /// Estimates a conservative upper size for an upscaled candidate (<c>scale² × sourceBytes + 64 MiB</c>),
    /// clamped to <see cref="AbsoluteCeilingBytes"/>. Used for both upload budgets and claim-time
    /// staging headroom checks.
    /// </summary>
    public static long EstimatedSuperResolutionCandidateBytes(long sourceBytes, int scale)
    {
        var effectiveScale = Math.Max(1, scale);
        var multiplier = (long)effectiveScale * effectiveScale;
        return MultiplyAddClamped(Math.Max(0L, sourceBytes), multiplier, ExpandingHeadroomBytes);
    }

    private static long ComputeUnconstrainedMaxBytes(CandidateUploadContract contract)
    {
        var sourceFloor = MultiplyAddClamped(contract.SourceBytes, 2, ExpandingHeadroomBytes);
        var srScale = contract.SuperResolutionScale is > 1 and var scale ? scale : 1;
        if (srScale > 1)
        {
            sourceFloor = Math.Max(sourceFloor, EstimatedSuperResolutionCandidateBytes(contract.SourceBytes, srScale));
        }

        if (contract.Kind == MediaKind.Image)
        {
            if (contract.Width is > 0 && contract.Height is > 0)
            {
                // 16 bytes/pixel covers uncompressed 16-bit RGBA plus embedded profile/EXIF metadata.
                var pixels = (double)contract.Width.Value * contract.Height.Value;
                var uncompressed = ScaleDoubleClamped(pixels, 16.0);
                var baseBytes = Math.Max(contract.SourceBytes, uncompressed);
                return Math.Max(AddClamped(baseBytes, ExpandingHeadroomBytes), ExpandingImageFloorBytes);
            }

            return AbsoluteCeilingBytes;
        }

        if (contract.DurationSeconds is not { } duration || !double.IsFinite(duration) || duration <= 0)
        {
            // Without source duration, do not guess a low source-size multiple that could reject
            // legitimate high-expansion compatibility encodes (e.g. AV1 -> H.264 CRF 16).
            return AbsoluteCeilingBytes;
        }

        if (contract.Kind == MediaKind.Audio)
        {
            var audioPayload = ScaleDoubleClamped(duration, AudioCeilingBytesPerSecond);
            var audioTotal = AddClamped(AddClamped(contract.SourceBytes, audioPayload), ExpandingHeadroomBytes);
            return Math.Max(audioTotal, sourceFloor);
        }

        var frameRateScale = contract.FrameRate is { } fps && double.IsFinite(fps) && fps > 0
            ? Math.Max(fps / ReferenceVideoFrameRate, 1.0)
            : 1.0;

        double videoBytesPerSecond;
        if (contract.Width is > 0 && contract.Height is > 0)
        {
            var pixelScale = ((double)contract.Width.Value * srScale * contract.Height.Value * srScale) / Reference1080pPixels;
            videoBytesPerSecond = Math.Clamp(
                pixelScale * frameRateScale * Video1080pCeilingBytesPerSecond,
                MinVideoCeilingBytesPerSecond,
                MaxVideoCeilingBytesPerSecond);
        }
        else
        {
            videoBytesPerSecond = Math.Clamp(
                frameRateScale * srScale * srScale * UnknownResolutionVideoCeilingBytesPerSecond,
                MinVideoCeilingBytesPerSecond,
                MaxVideoCeilingBytesPerSecond);
        }

        var videoPayload = ScaleDoubleClamped(duration, videoBytesPerSecond);
        // Include SourceBytes to cover copied audio/subtitle/attachment tracks alongside video.
        var videoTotal = AddClamped(AddClamped(contract.SourceBytes, videoPayload), ExpandingHeadroomBytes);
        return Math.Max(videoTotal, sourceFloor);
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
    /// dropping below <paramref name="reserveBytes"/>, crediting <paramref name="reclaimableBytes"/>
    /// from an owned unsealed partial file that will be replaced on the same volume. A null probe
    /// allows the write (callers log a warning) rather than permanently halting unmeasurable mounts.
    /// </summary>
    public static StagingSpaceDecision CheckFreeSpace(
        long? availableFreeBytes,
        long reserveBytes,
        long incomingBytes,
        long reclaimableBytes = 0)
    {
        var effectiveReserve = Math.Max(0, reserveBytes);
        var requiredIncoming = Math.Max(0, incomingBytes);
        var reclaimable = Math.Max(0, reclaimableBytes);
        if (availableFreeBytes is not { } free)
        {
            return new StagingSpaceDecision(true, null, effectiveReserve, requiredIncoming, null, reclaimable);
        }

        var effectiveAvailable = free < 0
            ? free
            : free <= long.MaxValue - reclaimable
                ? free + reclaimable
                : long.MaxValue;

        if (effectiveAvailable < effectiveReserve || effectiveAvailable - effectiveReserve < requiredIncoming)
        {
            var reason = effectiveReserve > 0
                ? $"Staging volume has {FormatBytes(free)} free, which is not enough for {FormatBytes(requiredIncoming)} while keeping the {FormatBytes(effectiveReserve)} free-space reserve."
                : $"Staging volume has {FormatBytes(free)} free, which is not enough for {FormatBytes(requiredIncoming)}.";
            return new StagingSpaceDecision(
                false,
                free,
                effectiveReserve,
                requiredIncoming,
                reason,
                reclaimable);
        }

        return new StagingSpaceDecision(true, free, effectiveReserve, requiredIncoming, null, reclaimable);
    }

    private static long ScaleDoubleClamped(double a, double b)
    {
        var product = a * b;
        if (!double.IsFinite(product) || product >= AbsoluteCeilingBytes)
        {
            return AbsoluteCeilingBytes;
        }

        return product <= 0 ? 0 : (long)Math.Ceiling(product);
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

    public static string FormatBytes(long bytes)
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
