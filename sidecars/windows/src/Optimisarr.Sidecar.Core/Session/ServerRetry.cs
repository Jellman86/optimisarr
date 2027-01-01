using System.Diagnostics;
using System.Net;
using Optimisarr.Core.Logging;
using Optimisarr.Core.Workers;

namespace Optimisarr.Sidecar.Core.Session;

/// <summary>
/// Asks the server again for an answer the job cannot go on without, while it is away or restarting.
///
/// <para>For use under the lease's renewal loop, which ends the wait once the server has been away for as
/// long as it holds a job. The limit here only ends a request that keeps failing while renewals succeed.</para>
/// </summary>
public static class ServerRetry
{
    /// <summary>How long to wait before asking a restarting server again.</summary>
    public static readonly TimeSpan DefaultPause = TimeSpan.FromSeconds(3);

    /// <param name="sayWaiting">Told why, once for each request that has to wait and not once for every try.</param>
    /// <param name="reached">How far a request that carries on where it stopped has got. Getting further starts the limit again.</param>
    public static async Task<T> RunAsync<T>(
        Func<Task<T>> request, TimeSpan pause, TimeSpan limit, Action<string> sayWaiting, CancellationToken token,
        Func<long>? reached = null)
    {
        long? failingSince = null;
        long furthest = 0;
        while (true)
        {
            try
            {
                return await request();
            }
            catch (Exception problem) when (MayPass(problem))
            {
                // Whatever the last request died of, the wait was ended from outside.
                token.ThrowIfCancellationRequested();
                if (reached?.Invoke() is { } now && now > furthest)
                {
                    furthest = now;
                    failingSince = null;
                }
                if (failingSince is not { } since)
                {
                    failingSince = Stopwatch.GetTimestamp();
                    sayWaiting(problem.Message);
                }
                else if (Stopwatch.GetElapsedTime(since) >= limit)
                {
                    if (problem is SidecarException) throw;
                    throw new SidecarException($"The server could not be reached: {problem.Message}", recoverable: true);
                }
            }
            await Task.Delay(pause, token);
        }
    }

    /// <summary>
    /// Hands a job back, asking again while the server is away for as long as it could still be holding the
    /// job for this worker. After that the lease has lapsed and the server has taken the job back by itself.
    /// Only a hand-back cut short because this worker is stopping is an error.
    /// </summary>
    /// <param name="held">How much longer the server could hold the job. It is always asked once.</param>
    public static async Task HandBackAsync(Func<Task> release, CancellationToken stopping, TimeSpan? held = null, TimeSpan? pause = null)
    {
        var started = Stopwatch.GetTimestamp();
        for (var waited = false; ; waited = true)
        {
            try
            {
                await release();
                return;
            }
            catch (Exception problem) when (MayPass(problem) && !stopping.IsCancellationRequested)
            {
                if (!waited) SayWaiting(problem.Message);
                if (Stopwatch.GetElapsedTime(started) >= (held ?? WorkerLease.Duration))
                {
                    JobLogWriter.Say("connection", "The server was away for longer than it holds a job, so the job could not be handed back", JobLogLevel.Warning);
                    return;
                }
            }
            // Stopping ends the wait, not the hand-back: it gets one more try.
            await Task.Delay(pause ?? DefaultPause, stopping).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    internal static void SayWaiting(string why) =>
        JobLogWriter.Say("connection", $"The server did not answer and will be asked again: {why}", JobLogLevel.Warning);

    /// <summary>Whether the same request may be answered a little later.</summary>
    public static bool MayPass(Exception problem) => problem switch
    {
        SidecarException refused => refused.Recoverable,
        HttpRequestException { StatusCode: { } status } => MayPass(status),
        // Nothing answered, which is what a restart looks like before a proxy starts to speak for the server.
        HttpRequestException or HttpIOException => true,
        // The time limit of one request. A caller that is stopping checks its own token first.
        OperationCanceledException => true,
        _ => false,
    };

    public static bool MayPass(HttpStatusCode status) =>
        (int)status >= 500 || status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or HttpStatusCode.NotFound;
}
