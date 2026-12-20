using Optimisarr.Sidecar.Core.Session;

namespace Optimisarr.Sidecar.Service;

public sealed class WorkerMonitor
{
    private readonly Lock _gate = new();
    private readonly Dictionary<int, MonitorJob> _jobs = [];
    private readonly Dictionary<int, byte[]> _previews = [];
    private readonly Dictionary<int, byte[]> _artwork = [];
    private readonly Func<DateTimeOffset> _now;
    private DateTimeOffset _previewRequested;
    private string? _last;

    public WorkerMonitor(Func<DateTimeOffset>? now = null) => _now = now ?? (() => DateTimeOffset.UtcNow);

    public bool WantsPreviews
    {
        get
        {
            lock (_gate)
            {
                if (_now() - _previewRequested < TimeSpan.FromSeconds(5)) return true;
                _previews.Clear();
                return false;
            }
        }
    }

    public void RequestPreviews()
    {
        lock (_gate)
        {
            var now = _now();
            if (now - _previewRequested >= TimeSpan.FromSeconds(5)) _previews.Clear();
            _previewRequested = now;
        }
    }
    public void EndPreviews() { lock (_gate) { _previewRequested = DateTimeOffset.MinValue; _previews.Clear(); } }

    public void Observe(MonitorJob job) { lock (_gate) { _jobs[job.JobId] = job; } }
    public void Remove(int jobId) { lock (_gate) { _jobs.Remove(jobId); _previews.Remove(jobId); _artwork.Remove(jobId); } }
    public void Complete(int jobId, string detail)
    {
        lock (_gate) { _jobs.Remove(jobId); _previews.Remove(jobId); _artwork.Remove(jobId); _last = $"Job #{jobId}: {detail}"; }
    }
    public bool PublishPreview(int jobId, byte[] jpeg)
    {
        if (jpeg.Length is < 4 or > MonitorProtocol.MaximumPreviewBytes
            || jpeg[0] != 0xff || jpeg[1] != 0xd8 || jpeg[^2] != 0xff || jpeg[^1] != 0xd9)
            return false;
        lock (_gate)
        {
            if (!_jobs.ContainsKey(jobId) || _now() - _previewRequested >= TimeSpan.FromSeconds(5)) return false;
            if (!_previews.ContainsKey(jobId) && _previews.Count >= MonitorProtocol.MaximumPreviewJobs) return false;
            _previews[jobId] = (byte[])jpeg.Clone();
            return true;
        }
    }

    public bool PublishArtwork(int jobId, byte[] image)
    {
        if (!IsSupportedArtwork(image)) return false;
        lock (_gate)
        {
            if (!_jobs.ContainsKey(jobId)) return false;
            if (!_artwork.ContainsKey(jobId) && _artwork.Count >= MonitorProtocol.MaximumPreviewJobs) return false;
            _artwork[jobId] = (byte[])image.Clone();
            return true;
        }
    }

    private static bool IsSupportedArtwork(byte[] data)
    {
        if (data.Length is < 12 or > MonitorProtocol.MaximumArtworkBytes) return false;
        var isJpeg = data[0] == 0xff && data[1] == 0xd8 && data[^2] == 0xff && data[^1] == 0xd9;
        var isPng = data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4e && data[3] == 0x47
            && data[4] == 0x0d && data[5] == 0x0a && data[6] == 0x1a && data[7] == 0x0a;
        var isWebp = data[0] == (byte)'R' && data[1] == (byte)'I' && data[2] == (byte)'F' && data[3] == (byte)'F'
            && data[8] == (byte)'W' && data[9] == (byte)'E' && data[10] == (byte)'B' && data[11] == (byte)'P';
        return isJpeg || isPng || isWebp;
    }

    public (MonitorJob[] Jobs, string? Last) Read(bool includePreviews = false)
    {
        lock (_gate)
        {
            var remaining = includePreviews ? MonitorProtocol.MaximumPreviewJobs : 0;
            var jobs = _jobs.Values.OrderBy(job => job.JobId)
                .Select(job =>
                {
                    if (remaining <= 0)
                        return job with { PreviewJpeg = null, ArtworkBytes = null };
                    var hasPreview = _previews.TryGetValue(job.JobId, out var jpeg);
                    var hasArtwork = _artwork.TryGetValue(job.JobId, out var art);
                    if (hasPreview || hasArtwork) remaining--;
                    return job with
                    {
                        PreviewJpeg = hasPreview ? jpeg : null,
                        ArtworkBytes = hasArtwork ? art : null,
                    };
                }).ToArray();
            return (jobs, _last);
        }
    }
}
