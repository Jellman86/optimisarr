namespace Optimisarr.Sidecar.Core.Session;

/// <summary>
/// The wire contract this sidecar speaks, mirroring <c>Optimisarr.Core.Workers.WorkerProtocol</c>
/// and the macOS sidecar's copy of it.
///
/// The control plane owns the contract: it picks the highest version both ends support, and a
/// sidecar that can only speak something outside its range is refused rather than assumed
/// compatible. Advertising a range rather than a single number is what lets this service keep
/// working across a server upgrade.
/// </summary>
public static class WorkerProtocol
{
    public const int Minimum = 1;
    // Protocol 9 supports preserving MP4 timestamps and decoded-picture evidence.
    // Protocol 12 accepts per-soundtrack bitrates (-b:a:N) chosen by the server.
    // Protocol 14 fixes soundtrack duration qualification and near-start decoder pre-roll.
    // Protocol 15 accepts a bounded keyframe interval (-g).
    // Protocol 16 accepts AMD AMF's constant-quality quantisers (-qp_i, -qp_p).
    // Protocol 17 sends this worker's own lines for a job's log.
    // Protocol 18 runs super-resolution with an engine this worker proved.
    // Protocol 19 accepts SVT-AV1's variance boost (-svtav1-params), for stronger adaptive quantisation.
    public const int Maximum = 19;
}
