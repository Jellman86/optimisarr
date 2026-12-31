using Optimisarr.Core.Domain;
using Optimisarr.Core.Queue;
using Optimisarr.Core.SuperResolution;

namespace Optimisarr.Core.Workers;

/// <summary>The batch a worker's scratch allows, and the total space the whole job then needs.</summary>
public sealed record SuperResolutionBatchAllocation(
    int FramesPerBatch,
    long WorstCaseBatchBytes,
    long RequiredScratchBytes);

/// <summary>Peak working-space admission, including measurements and super-resolution batches.</summary>
public static class WorkerScratchBudget
{
    private const long MiB = 1024 * 1024;

    /// <summary>Kept free on a worker's scratch volume while a super-resolution job runs.</summary>
    public const long WorkerSuperResolutionReserveBytes = 64L * MiB;

    /// <summary>Free space a worker must report beyond a super-resolution job's requirement.</summary>
    public const long WorkerSuperResolutionSlackBytes = 256L * MiB;

    public static long? RequiredBytes(long sourceBytes, long? maximumCandidateBytes, RemotePerceptualSearchContract? search)
    {
        if (sourceBytes <= 0 || maximumCandidateBytes is <= 0) return null;
        try
        {
            checked
            {
                // Preserve the established estimate for assignments without the new workspace.
                if (search is null) return sourceBytes + sourceBytes / 2;
                if (!RemotePerceptualProbeValidator.ValidContract(search)) return null;
                var image = search.Kind == MediaKind.Image;
                // Without a size-saving ceiling, allow the full native-image read budget or
                // the highest audio bitrate over the duration, plus original embedded artwork.
                var output = maximumCandidateBytes ?? (image ? RemotePerceptualProbeValidator.MaximumSampleBytes
                    : sourceBytes + (long)Math.Ceiling(search.SourceAudio!.DurationSeconds * search.Plan.Values.Max() * 1000 / 8) + 16 * MiB);
                var samples = (image ? 1 : search.AudioWindows.Count) * RemotePerceptualProbeValidator.MaximumSampleBytes;
                var references = image ? 0 : search.AudioWindows.Count * RemotePerceptualSearchPlanner.MaximumReferenceBytes;
                var metricScratch = image ? 0 : 24 * MiB;
                // ExifTool atomically rewrites the candidate; both inodes can exist together.
                var metadataRewrite = image && search.Policy.ImageMetadataGateEnabled ? output : 0;
                // Probes are removed between settings, so this does not multiply by the four-probe search limit.
                return sourceBytes + output + samples + references + metricScratch + metadataRewrite + 32 * MiB;
            }
        }
        catch (OverflowException) { return null; }
    }

    /// <summary>
    /// Peak scratch for one super-resolution job on a worker: the downloaded source, the upscaled
    /// candidate, one batch of pictures and the reserve. While attachments are copied in, the video
    /// pass and the finished candidate both exist, so that job needs the candidate twice.
    /// </summary>
    public static long? RequiredSuperResolutionBytes(long sourceBytes, int scale, long worstCaseBatchBytes, bool hasAttachments)
    {
        if (sourceBytes <= 0 || scale < 2 || worstCaseBatchBytes <= 0) return null;
        try
        {
            checked
            {
                var candidate = CandidateUploadBudget.EstimatedSuperResolutionCandidateBytes(sourceBytes, scale);
                return sourceBytes + (hasAttachments ? 2 : 1) * candidate + worstCaseBatchBytes + WorkerSuperResolutionReserveBytes;
            }
        }
        catch (OverflowException) { return null; }
    }

    /// <summary>
    /// The largest batch that fits a worker's free scratch beside everything else the job needs, or
    /// null when not even the smallest does. The slack is left out of the requirement, so a job is not
    /// handed back because the volume lost a little space between the check-in and the claim.
    /// </summary>
    public static SuperResolutionBatchAllocation? PlanSuperResolution(
        long sourceBytes, PictureSize sourcePicture, int scale, bool hasAttachments, long freeScratchBytes)
    {
        if (sourcePicture.Width <= 0 || sourcePicture.Height <= 0
            || RequiredSuperResolutionBytes(sourceBytes, scale, 1, hasAttachments) is not { } besideTheBatch
            || SuperResolutionBatchPlan.FramesPerBatch(sourcePicture, scale, freeScratchBytes - WorkerSuperResolutionSlackBytes, besideTheBatch) is not { } frames)
        {
            return null;
        }

        var batchBytes = frames * SuperResolutionBatchPlan.WorstCaseBytesPerFrame(sourcePicture, scale);
        return RequiredSuperResolutionBytes(sourceBytes, scale, batchBytes, hasAttachments) is { } required
            ? new(frames, batchBytes, required)
            : null;
    }
}
