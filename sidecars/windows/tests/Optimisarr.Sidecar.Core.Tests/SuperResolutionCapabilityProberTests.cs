using Optimisarr.Core.SuperResolution;
using Optimisarr.Core.Tools;
using Optimisarr.Core.Workers;
using Optimisarr.Sidecar.Core.Capabilities;
using Optimisarr.Sidecar.Core.Session;

namespace Optimisarr.Sidecar.Core.Tests;

/// <summary>
/// A worker says it can upscale only after it has: with that model, at that scale, on that GPU, to the
/// right size. Everything short of that leaves it unadvertised, and never as an error.
/// </summary>
[Collection("Native scratch ownership")]
public sealed class SuperResolutionCapabilityProberTests : IDisposable
{
    private const string TwoGpus = "[0 Intel(R) UHD Graphics 770]  queueC=0[1]\n[0 Intel(R) UHD Graphics 770]  fp16=1\n[1 NVIDIA GeForce RTX 4070]  queueC=2[8]\n";
    private const string OneGpu = "[1 NVIDIA GeForce RTX 4070]  queueC=2[8]\n";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "upscale-proof-" + Guid.NewGuid().ToString("N"));
    private readonly string _scratch;
    private readonly List<IReadOnlyList<string>> _runs = [];
    private int _folderReads;

    public SuperResolutionCapabilityProberTests() => Directory.CreateDirectory(_scratch = Path.Combine(_root, "work"));
    public void Dispose() => Directory.Delete(_root, true);

    private SuperResolutionEngineLocation Engine(ISuperResolutionEngine engine) => FixtureEngine.Install(Path.Combine(_root, engine.Name), engine, binary: engine.Name);

    /// <summary>An engine that upscales properly unless told otherwise, listing the devices given.</summary>
    private RunEngine Upscaling(string devices, Func<IReadOnlyList<string>, bool>? fails = null, Func<string, int, int>? side = null, Func<string?, TimeSpan>? takes = null) =>
        async (_, arguments, token) =>
        {
            lock (_runs) _runs.Add(arguments);
            string? After(string option) => arguments.ToList().IndexOf(option) is >= 0 and var at ? arguments[at + 1] : null;
            if (takes is not null) await Task.Delay(takes(After("-g")), token);
            if (fails?.Invoke(arguments) == true) return new(255, "", devices + "vkAllocateMemory failed");
            var input = Assert.Single(Directory.GetFiles(After("-i")!));
            var size = PngStreamReader.Dimensions(await File.ReadAllBytesAsync(input, token)).Width;
            var upscaled = side?.Invoke(After("-n")!, size) ?? size * int.Parse(After("-s")!);
            await File.WriteAllBytesAsync(Path.Combine(After("-o")!, Path.GetFileName(input)), ProbePicture.Gradient(upscaled, upscaled), token);
            return new(0, "", devices);
        };

    private Task<WorkerSuperResolutionCapabilities?> Probe(RunEngine run, params ISuperResolutionEngine[] engines) =>
        new SuperResolutionCapabilityProber([.. engines.Select(Engine)], run).ProbeAsync(_scratch, CancellationToken.None);

    [Fact]
    public async Task Every_advertised_combination_was_upscaled_on_the_gpu_it_names()
    {
        var proof = await Probe(Upscaling(OneGpu), RealCuganEngine.Instance, RealEsrganEngine.Instance);

        Assert.True(proof!.Valid());
        Assert.Equal(["realcugan", "realesrgan"], proof.Engines.Select(engine => engine.Engine));
        Assert.All(proof.Engines, engine => Assert.Equal(new(1, "NVIDIA GeForce RTX 4070"), engine.Device));
        Assert.True(proof.Supports(new("realcugan", "mixed", 2, 1)));
        Assert.True(proof.Supports(new("realcugan", "pro", 3, 3)));
        Assert.False(proof.Supports(new("realcugan", "mixed", 4, 1)));
        Assert.True(proof.Supports(new("realesrgan", RealEsrganEngine.LiveActionModel, 4, 0)));
        Assert.False(proof.Supports(new("realesrgan", RealEsrganEngine.LiveActionModel, 2, 0)));

        // One listing run per engine names no device. Each combination then has a run of its own on GPU 1.
        Assert.Equal(2, _runs.Count(run => !run.Contains("-g")));
        Assert.Equal(18 + 5, _runs.Count(run => run.Contains("-g")));
        Assert.All(_runs.Where(run => run.Contains("-g")), run => Assert.Equal("1", run[run.ToList().IndexOf("-g") + 1]));
        Assert.DoesNotContain(Directory.GetFileSystemEntries(_scratch), entry => Path.GetFileName(entry).StartsWith("native-capability-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_model_that_fails_or_returns_the_wrong_size_is_not_advertised_and_costs_the_others_nothing()
    {
        var proof = await Probe(
            Upscaling(OneGpu,
                fails: run => run.Contains(RealEsrganEngine.DrawnModel),
                side: (model, size) => model == RealEsrganEngine.LiveActionModel ? size * 2 : size * int.Parse(_runs[^1][_runs[^1].ToList().IndexOf("-s") + 1])),
            RealEsrganEngine.Instance);

        Assert.Equal([RealEsrganEngine.DrawnVideoModel], proof!.Engines.Single().Models.Select(model => model.Model).Distinct());
    }

    [Theory]
    [InlineData("[0 llvmpipe (LLVM 19.1.7, 256 bits)]  queueC=0[1]\n")]
    [InlineData("[0 Microsoft Basic Render Driver]  queueC=0[1]\n")]
    [InlineData("vkCreateInstance failed -9\n")]
    [InlineData("")]
    public async Task Without_a_real_gpu_nothing_is_advertised_and_no_model_is_tried(string devices)
    {
        Assert.Null(await Probe(Upscaling(devices), RealEsrganEngine.Instance));
        Assert.Single(_runs);
    }

    [Fact]
    public async Task With_two_gpus_the_faster_one_is_used_even_when_it_is_listed_second()
    {
        var proof = await Probe(
            Upscaling(TwoGpus, takes: gpu => TimeSpan.FromMilliseconds(gpu == "0" ? 400 : 1)), RealEsrganEngine.Instance);

        Assert.Equal(1, proof!.Engines.Single().Device.Index);
    }

    [Fact]
    public async Task With_two_gpus_one_that_cannot_run_the_model_is_passed_over()
    {
        var proof = await Probe(
            Upscaling(TwoGpus, fails: run => run.Contains("-g") && run[run.ToList().IndexOf("-g") + 1] == "1"), RealEsrganEngine.Instance);

        Assert.Equal(new(0, "Intel(R) UHD Graphics 770"), proof!.Engines.Single().Device);
    }

    [Fact]
    public async Task An_engine_that_hangs_is_given_up_on_and_what_it_had_proved_is_kept()
    {
        var finished = 0;
        var upscale = Upscaling(OneGpu);
        RunEngine run = async (binary, arguments, token) =>
        {
            if (arguments.Contains("-g") && Interlocked.Increment(ref finished) > 2) await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return await upscale(binary, arguments, token);
        };

        var proof = await new SuperResolutionCapabilityProber([Engine(RealEsrganEngine.Instance)], run, limit: TimeSpan.FromSeconds(2))
            .ProbeAsync(_scratch, CancellationToken.None);

        Assert.Equal(2, proof!.Engines.Single().Models.Count);
    }

    [Fact]
    public async Task A_worker_told_to_stop_keeps_no_partial_proof_and_leaves_no_scratch()
    {
        using var stop = new CancellationTokenSource();
        var upscale = Upscaling(OneGpu);
        RunEngine run = async (binary, arguments, token) =>
        {
            if (_runs.Count == 3) await stop.CancelAsync();
            return await upscale(binary, arguments, token);
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new SuperResolutionCapabilityProber([Engine(RealEsrganEngine.Instance)], run).ProbeAsync(_scratch, stop.Token));
        Assert.DoesNotContain(Directory.GetFileSystemEntries(_scratch), entry => Path.GetFileName(entry).StartsWith("native-capability-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_device_name_that_cannot_be_printed_is_cleaned_before_it_is_sent()
    {
        var proof = await Probe(Upscaling("[0 GPU\u202E\u00e9 " + new string('x', 300) + "]  queueC=0[1]\n"), RealEsrganEngine.Instance);

        Assert.True(proof!.Valid());
        Assert.StartsWith("GPU?? xxx", proof.Engines.Single().Device.Name);
    }

    [Fact]
    public async Task Missing_model_files_are_never_tried()
    {
        var engine = Engine(RealEsrganEngine.Instance);
        foreach (var file in Directory.GetFiles(Path.Combine(engine.ModelsRoot, "models"), "realesrgan-x4plus*")) File.Delete(file);

        var proof = await new SuperResolutionCapabilityProber([engine], Upscaling(OneGpu)).ProbeAsync(_scratch, CancellationToken.None);

        Assert.Equal(3, proof!.Engines.Single().Models.Count);
        Assert.DoesNotContain(_runs, run => run.Contains(RealEsrganEngine.LiveActionModel));
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("crash", false)]
    [InlineData("wrong-size", false)]
    [InlineData("drop", false)]
    public async Task A_real_engine_process_is_proved_by_its_output_alone(string behaviour, bool proved)
    {
        var engine = FixtureEngine.Install(Path.Combine(_root, "installed"), RealEsrganEngine.Instance, behaviour);

        var proof = await new SuperResolutionCapabilityProber([engine]).ProbeAsync(_scratch, CancellationToken.None);

        Assert.Equal(proved, proof is not null);
        if (proved) Assert.Equal(new(0, "Fixture GPU"), proof!.Engines.Single().Device);
    }

    [Fact]
    public async Task An_engine_that_cannot_be_started_proves_nothing()
    {
        var engine = FixtureEngine.Install(Path.Combine(_root, "installed"), RealEsrganEngine.Instance, binary: Path.Combine(_root, "missing-engine"));

        Assert.Null(await new SuperResolutionCapabilityProber([engine]).ProbeAsync(_scratch, CancellationToken.None));
    }

    [Fact]
    public async Task An_engine_that_cannot_be_started_does_not_cost_the_other_its_proof()
    {
        var missing = FixtureEngine.Install(Path.Combine(_root, "missing"), RealCuganEngine.Instance, binary: Path.Combine(_root, "missing-engine"));
        var working = FixtureEngine.Install(Path.Combine(_root, "installed"), RealEsrganEngine.Instance);

        var proof = await new SuperResolutionCapabilityProber([missing, working]).ProbeAsync(_scratch, CancellationToken.None);

        Assert.Equal("realesrgan", proof?.Engines.Single().Engine);
    }

    [Fact]
    public async Task A_picture_that_cannot_be_removed_yet_costs_no_proof()
    {
        var deletes = 0;
        var prober = new SuperResolutionCapabilityProber([Engine(RealEsrganEngine.Instance)], Upscaling(OneGpu), delete: path =>
        {
            if (++deletes == 3) throw new IOException("in use by another process");
            Directory.Delete(path, true);
        });

        var proof = await prober.ProbeAsync(_scratch, CancellationToken.None);

        Assert.Equal(5, proof!.Engines.Single().Models.Count);
        Assert.Empty(Directory.GetDirectories(_scratch, "upscale-*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task What_was_proved_before_the_folder_failed_is_kept()
    {
        var working = Upscaling(OneGpu);
        // The first run lists the devices, so the fourth is the third combination.
        var prober = new SuperResolutionCapabilityProber([Engine(RealEsrganEngine.Instance)], (binary, arguments, token) =>
            _runs.Count == 3 ? throw new IOException("the disk went away") : working(binary, arguments, token));

        var proof = await prober.ProbeAsync(_scratch, CancellationToken.None);

        Assert.Equal(2, proof!.Engines.Single().Models.Count);
    }

    [Fact]
    public async Task An_engine_proved_before_the_folder_failed_for_the_next_one_is_kept()
    {
        var working = Upscaling(OneGpu);
        var proof = await Probe((binary, arguments, token) => Path.GetFileName(binary) == RealCuganEngine.Instance.Name
            ? throw new IOException("the disk went away") : working(binary, arguments, token), RealEsrganEngine.Instance, RealCuganEngine.Instance);

        Assert.Equal("realesrgan", proof?.Engines.Single().Engine);
    }

    [Fact]
    public async Task An_engine_that_could_not_be_tried_is_tried_again_and_the_reason_is_said_once()
    {
        var (attempts, reports) = (0, new List<string>());
        var worker = new WorkerSuperResolution([Engine(RealEsrganEngine.Instance)],
            (_, _) => ++attempts == 1 ? throw new IOException("the disk is busy") : Task.FromResult<WorkerSuperResolutionCapabilities?>(SuperResolutionWork.Proof(0)),
            () => ++_folderReads <= 2 ? null : _scratch, reports.Add, retryAfter: TimeSpan.FromMilliseconds(1));

        await worker.ProveUntilSettledAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.NotNull(worker.Proved);
        Assert.Equal(["Super-resolution is not available: the work folder cannot be used safely.", "Super-resolution is not available: the disk is busy"], reports.SkipLast(1));
        Assert.StartsWith("Super-resolution proved: ", reports[^1]);
    }

    [Fact]
    public async Task Engines_that_ran_and_failed_are_not_tried_again()
    {
        var attempts = 0;
        var worker = new WorkerSuperResolution([Engine(RealEsrganEngine.Instance)],
            (_, _) => { attempts++; return Task.FromResult<WorkerSuperResolutionCapabilities?>(null); }, () => _scratch, retryAfter: TimeSpan.FromMilliseconds(1));

        await worker.ProveUntilSettledAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task A_work_folder_that_cannot_be_used_is_the_reason_given_and_not_the_gpu()
    {
        var engine = FixtureEngine.Install(Path.Combine(_root, "installed"), RealEsrganEngine.Instance);
        var file = Path.Combine(_root, "not-a-folder");
        await File.WriteAllTextAsync(file, "");

        var reports = new List<string>();
        var worker = new WorkerSuperResolution([engine], () => file, reports.Add);

        await worker.ProveAsync(CancellationToken.None);

        Assert.Null(worker.Proved);
        var report = Assert.Single(reports);
        Assert.StartsWith("Super-resolution is not available: ", report);
        Assert.DoesNotContain("GPU", report);
    }

    [Fact]
    public void Engines_are_found_beside_the_worker_then_in_the_container_then_where_they_are_configured()
    {
        var package = Path.Combine(_root, "package");
        var container = Path.Combine(_root, "opt");
        var suffix = OperatingSystem.IsWindows() ? ".exe" : "";
        string Put(string folder, ISuperResolutionEngine engine)
        {
            FixtureEngine.Install(folder, engine);
            var binary = Path.Combine(folder, engine.BinaryName + suffix);
            File.WriteAllText(binary, "");
            return binary;
        }
        IReadOnlyList<SuperResolutionEngineLocation> Find(Func<string, string?>? read = null) => SuperResolutionEngineLocation.FindAll(package, read ?? (_ => null), container);

        Assert.Empty(Find());
        var contained = Put(Path.Combine(container, "realesrgan"), RealEsrganEngine.Instance);
        Assert.Equal(contained, Find().Single().BinaryPath);
        var beside = Put(Path.Combine(package, "realesrgan"), RealEsrganEngine.Instance);
        Assert.Equal((beside, Path.GetDirectoryName(beside)), (Find().Single().BinaryPath, Find().Single().ModelsRoot));

        var elsewhere = Put(Path.Combine(_root, "elsewhere"), RealCuganEngine.Instance);
        Assert.Equal([elsewhere, beside], Find(name => name == "OPTIMISARR_REALCUGAN" ? elsewhere : null).Select(engine => engine.BinaryPath));
        // A configured engine that is not there is reported missing rather than quietly replaced.
        Assert.Empty(Find(name => name == "OPTIMISARR_REALESRGAN" ? Path.Combine(_root, "typo") : null));
        Assert.Empty(Find(name => name == "OPTIMISARR_REALESRGAN" ? "relative/engine" : null));
    }

    [Fact]
    public void A_folder_outside_the_package_is_searched_only_when_the_host_names_it()
    {
        // On Windows "/opt" is a folder any user may create at the root of the drive, and the worker is a service.
        var searched = new List<string>();
        var found = SuperResolutionEngineLocation.FindAll(Path.Combine(_root, "package"), _ => null, containerRoot: null, exists: path =>
        {
            searched.Add(path);
            return false;
        });

        Assert.Empty(found);
        Assert.NotEmpty(searched);
        Assert.All(searched, path => Assert.StartsWith(Path.Combine(_root, "package"), path));
    }

    [Fact]
    public void An_engine_without_its_models_is_not_an_engine()
    {
        var folder = Path.Combine(_root, "package");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, RealEsrganEngine.Instance.BinaryName + (OperatingSystem.IsWindows() ? ".exe" : "")), "");

        Assert.Empty(SuperResolutionEngineLocation.FindAll(folder, _ => null, Path.Combine(_root, "opt")));
    }
}
