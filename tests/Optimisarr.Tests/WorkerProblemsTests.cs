using Optimisarr.Api.Workers;

namespace Optimisarr.Tests;

public sealed class WorkerProblemsTests
{
    [Fact]
    public void Failed_verification_names_the_file_and_the_failed_gates_once()
    {
        var message = WorkerProblems.FailedVerification(
            "music/licensed-speech.wav", 7, "Verification failed: Perceptual audio quality (Zimtohrli).");

        Assert.Equal("Its candidate for licensed-speech.wav failed verification: Perceptual audio quality (Zimtohrli).", message);
    }

    [Fact]
    public void A_worker_that_went_quiet_is_described_before_the_file_it_held()
    {
        Assert.Equal(
            "Stopped answering for 2 minutes, so its job went back to the queue: Example Film.mkv.",
            WorkerProblems.WentQuiet("Films/Example Film (2020)/Example Film.mkv", 7));
        Assert.EndsWith("queue: Example Film.mkv.", WorkerProblems.WentQuiet(@"Films\Example Film.mkv", 7));
        Assert.EndsWith("queue: job 7.", WorkerProblems.WentQuiet(null, 7));
    }

    [Fact]
    public void Failed_verification_without_a_path_or_reason_still_reads_as_a_sentence()
    {
        Assert.Equal(
            "Its candidate for job 12 failed verification: no reason recorded.",
            WorkerProblems.FailedVerification(null, 12, null));
    }
}
