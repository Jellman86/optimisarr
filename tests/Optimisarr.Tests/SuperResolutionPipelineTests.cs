using System.Diagnostics;
using Optimisarr.Core.Queue;
using Optimisarr.Core.SuperResolution;

namespace Optimisarr.Tests;

/// <summary>
/// The bounded super-resolution stream against fake tools: a decoder that writes PNG pictures to
/// stdout, an engine that upscales a directory, and an encoder that counts what arrives on stdin.
/// Scratch must stay within one batch, every process must be gone before scratch is removed, and
/// a stall, a crash, a wrong picture or a full disk must fail the attempt with its reason.
/// </summary>
public sealed class SuperResolutionPipelineTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("optimisarr-sr-pipeline-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private const string PngHelpers = """
        import os, struct, sys, time
        SIG = b'\x89PNG\r\n\x1a\n'
        def chunk(kind, data):
            return struct.pack('>I', len(data)) + kind + data + b'\0\0\0\0'
        def png(w, h, size=16):
            return SIG + chunk(b'IHDR', struct.pack('>II', w, h) + bytes([8, 2, 0, 0, 0])) + chunk(b'IDAT', b'\0' * size) + chunk(b'IEND', b'')
        def read_png(stream):
            sig = stream.read(8)
            if not sig:
                return None
            out = sig
            while True:
                head = stream.read(8)
                n = struct.unpack('>I', head[:4])[0]
                body = stream.read(n + 4)
                out += head + body
                if head[4:8] == b'IEND':
                    return out
        """;

    /// <summary>One fake ffmpeg: decoder when it writes to "-", encoder when it reads "-".</summary>
    private string FakeFfmpeg(int frames, string? decoderMode = null)
    {
        var script = TestPython.Shebang + PngHelpers + $$"""

        args = sys.argv[1:]
        mode = {{(decoderMode is null ? "None" : "'" + decoderMode + "'")}}
        if '-map_chapters' in args and '-' not in args:
            # The finishing copy: the video pass plus the source's attachments.
            if mode == 'finish-fail':
                with open(args[-1], 'w') as f:
                    f.write('partial')
                sys.stderr.write('attachment copy failed\n'); sys.exit(9)
            if mode == 'finish-silent':
                # FFmpeg reads the whole source before it writes the candidate.
                time.sleep(9)
            with open(args[args.index('-i') + 1]) as f:
                video = f.read()
            with open(args[-1], 'w') as f:
                f.write(video + '+attachments')
            sys.exit(0)
        if args[-1] == '-':
            for i in range({{frames}}):
                if mode == 'crash' and i == 3:
                    sys.stderr.write('decoder crashed\n'); sys.exit(7)
                if mode == 'truncate' and i == 10:
                    sys.stdout.buffer.write(png(64, 36)[:40]); sys.stdout.buffer.flush(); sys.exit(0)
                # Each picture is a byte longer than the last, so the encoder can tell their order.
                sys.stdout.buffer.write(png(64, 36, 16 + i)); sys.stdout.buffer.flush()
            sys.exit(0)
        out = args[-1]
        count = 0
        longest = 0
        while (picture := read_png(sys.stdin.buffer)) is not None:
            count += 1
            if len(picture) < longest:
                sys.stderr.write('pictures out of order\n'); sys.exit(8)
            longest = len(picture)
            if mode == 'encoder-crash' and count == 3:
                sys.stderr.write('encoder crashed\n'); sys.exit(8)
            if mode == 'slow-encoder' and count == 1:
                time.sleep(3)
        with open(out, 'w') as f:
            f.write(str(count))
        """;
        return Write("ffmpeg", script);
    }

    /// <summary>A fake engine: upscales each picture's header and records the scratch high-water mark.</summary>
    private string FakeEngine(string mode = "ok")
    {
        var script = TestPython.Shebang + PngHelpers + $$"""

        args = sys.argv[1:]
        src = args[args.index('-i') + 1]; dst = args[args.index('-o') + 1]; scale = int(args[args.index('-s') + 1])
        mode = '{{mode}}'
        if mode == 'stall':
            time.sleep(600)
        if mode == 'fail':
            sys.stderr.write('vkCreateInstance failed\n'); sys.exit(3)
        if mode == 'llvmpipe':
            sys.stderr.write('[0 llvmpipe (LLVM 20.1.2, 256 bits)]  queueC=0[1]  queueG=0[1]  queueT=0[1]\n')
            sys.stderr.flush()
        workspace = os.path.dirname(src)
        def note_scratch():
            files = sum(len(fs) for _, _, fs in os.walk(workspace))
            with open(os.path.join(os.path.dirname(workspace), 'highwater'), 'a') as f:
                f.write(str(files) + '\n')
        note_scratch()
        def note(event):
            with open(os.path.join(os.path.dirname(workspace), 'events'), 'a') as f:
                f.write(event + ' ' + os.path.basename(src) + '\n')
        note('start')
        if mode == 'waits-for-next' and os.path.basename(src) == 'in-000000':
            # Ends only once the following batch has been read, which needs both to run at once.
            following = os.path.join(workspace, 'in-000001')
            deadline = time.time() + 60
            while not (os.path.isdir(following) and len(os.listdir(following)) == 8) and time.time() < deadline:
                time.sleep(0.02)
            note('next-ready' if time.time() < deadline else 'next-missing')
        if mode == 'saves-after-room-check' and os.path.basename(src) != 'in-000004':
            # The next batch has a folder once it has been given room. The fifth is the last.
            following = os.path.join(workspace, 'in-%06d' % (int(src[-6:]) + 1))
            deadline = time.time() + 60
            while not os.path.isdir(following) and time.time() < deadline:
                time.sleep(0.02)
        if mode == 'stall-second' and os.path.basename(src) == 'in-000001':
            time.sleep(600)
        if mode == 'fail-second' and os.path.basename(src) == 'in-000001':
            deadline = time.time() + 60
            while not os.path.exists(os.path.join(os.path.dirname(workspace), 'reporting')) and time.time() < deadline:
                time.sleep(0.02)
            sys.exit(3)
        for name in sorted(os.listdir(src)):
            if (mode == 'loses-last' or mode == 'loses-last-of-second' and src.endswith('1')) and name == max(os.listdir(src)):
                # A picture that could not be saved is only a line in the engine's log.
                sys.stderr.write('encode image ' + name + ' failed\n')
                continue
            w, h = (64, 36) if mode == 'wrong-size' else (64 * scale, 36 * scale)
            picture = png(w, h, os.path.getsize(os.path.join(src, name)) + (200_000 if '--large' in args else 0))
            with open(os.path.join(dst, name), 'wb') as f:
                f.write(picture[:len(picture) // 2] if mode == 'cuts-short' else picture)
            if mode == 'slow':
                time.sleep(1.5)
        note_scratch()
        """;
        return Write("engine", script);
    }

    private string Write(string name, string script)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, script);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        return path;
    }

    private (SuperResolutionRunRequest Request, string Output) Request(string ffmpeg, string engine, int batch = 8, TimeSpan? stall = null,
        bool addsAttachments = false, TimeSpan? readAllowance = null)
    {
        var output = Path.Combine(_root, "candidate.mkv");
        var workspace = Path.Combine(_root, "work", "super-resolution", "1-a");
        var videoPass = Path.Combine(workspace, "video.mkv");
        return (new SuperResolutionRunRequest(
            ffmpeg, engine,
            DecoderArguments: ["-i", "source.mkv", "-f", "image2pipe", "-"],
            EncoderArguments: ["-f", "image2pipe", "-i", "-", addsAttachments ? videoPass : output],
            EngineArguments: (input, outputDir) => ["-i", input, "-o", outputDir, "-s", "2"],
            workspace,
            ExpectedUpscaled: new PictureSize(128, 72),
            ExpectedFrames: 50,
            FramesPerBatch: batch,
            WorstCaseBatchBytes: 1024,
            ReserveBytes: 0,
            StallLimit: stall ?? TimeSpan.FromMinutes(5))
        {
            Finish = addsAttachments
                ? new SuperResolutionFinish(["-i", videoPass, "-i", "source.mkv", "-map", "0", "-map", "1:t?", "-map_chapters", "0", output],
                    output, readAllowance ?? TimeSpan.Zero)
                : null,
        }, output);
    }

    private static readonly List<int> Started = [];

    private static SuperResolutionRunHooks Hooks(Func<long?>? free = null, Func<bool>? paused = null) => new(
        free ?? (() => null),
        paused ?? (() => false),
        pid => { lock (Started) Started.Add(pid); return null; },
        _ => Task.CompletedTask);

    private static void AssertAllStopped(IEnumerable<int> pids)
    {
        foreach (var pid in pids)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                Assert.True(process.HasExited, $"process {pid} was left running");
            }
            catch (ArgumentException)
            {
                // Gone, as required.
            }
        }
    }

    [PosixFact]
    public async Task Only_the_encoder_uses_the_hardware_registration_and_every_registration_is_released()
    {
        var (request, output) = Request(FakeFfmpeg(16), FakeEngine(), batch: 8);
        var registry = new Optimisarr.Api.Realtime.ActiveEncodeRegistry();
        var encoders = 0;
        var others = 0;
        var hooks = Hooks() with
        {
            TrackProcess = pid => { others++; return registry.Track(pid, hardwareEncoder: false); },
            TrackEncoder = pid => { encoders++; return registry.Track(pid, hardwareEncoder: true); },
        };

        var run = await SuperResolutionPipeline.RunAsync(request, hooks, CancellationToken.None);

        Assert.True(run.ExitCode == 0, run.Error);
        Assert.Equal("16", await File.ReadAllTextAsync(output));
        Assert.Equal(1, encoders);
        Assert.Equal(3, others);
        Assert.Equal(0, registry.Count);
        Assert.False(registry.AnyHardware);
    }

    [PosixFact]
    public async Task Attachments_are_copied_in_after_the_encode_and_the_video_pass_leaves_with_the_scratch()
    {
        var (request, output) = Request(FakeFfmpeg(16), FakeEngine(), batch: 8, addsAttachments: true);

        var run = await SuperResolutionPipeline.RunAsync(request, Hooks(), CancellationToken.None);

        Assert.True(run.ExitCode == 0, run.Error);
        Assert.Equal("16+attachments", await File.ReadAllTextAsync(output));
        Assert.False(Directory.Exists(request.Workspace));
    }

    [PosixFact]
    public async Task A_failed_attachment_copy_fails_the_attempt_and_leaves_no_video_pass_behind()
    {
        var (request, output) = Request(FakeFfmpeg(16, "finish-fail"), FakeEngine(), batch: 8, addsAttachments: true);

        var run = await SuperResolutionPipeline.RunAsync(request, Hooks(), CancellationToken.None);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("attachments", run.Error);
        Assert.Contains("attachment copy failed", run.Log);
        Assert.False(File.Exists(output));
        Assert.False(Directory.Exists(request.Workspace));
    }

    // Well under the silent copy's nine seconds, with room for a busy machine to start each program.
    private static readonly TimeSpan SilenceLimit = TimeSpan.FromSeconds(5);

    [PosixFact]
    public async Task An_attachment_copy_reading_a_large_source_in_silence_is_given_its_read_allowance()
    {
        var (request, output) = Request(FakeFfmpeg(4, "finish-silent"), FakeEngine(), batch: 4,
            stall: SilenceLimit, addsAttachments: true, readAllowance: TimeSpan.FromSeconds(30));

        var run = await SuperResolutionPipeline.RunAsync(request, Hooks(), CancellationToken.None);

        Assert.True(run.ExitCode == 0, run.Error);
        Assert.Equal("4+attachments", await File.ReadAllTextAsync(output));
    }

    [PosixFact]
    public async Task An_attachment_copy_silent_past_its_allowance_is_stopped_as_a_stall()
    {
        var (request, _) = Request(FakeFfmpeg(4, "finish-silent"), FakeEngine(), batch: 4,
            stall: SilenceLimit, addsAttachments: true, readAllowance: TimeSpan.Zero);

        var run = await SuperResolutionPipeline.RunAsync(request, Hooks(), CancellationToken.None);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("no progress", run.Error);
        Assert.False(Directory.Exists(request.Workspace));
    }

    [Fact]
    public void The_read_allowance_assumes_a_slow_disk()
    {
        Assert.Equal(TimeSpan.FromMinutes(34), TimeSpan.FromMinutes(Math.Round(
            SuperResolutionFinish.AllowanceFor(40L * 1024 * 1024 * 1024).TotalMinutes)));
        Assert.Equal(TimeSpan.Zero, SuperResolutionFinish.AllowanceFor(0));
    }

    [PosixFact]
    public async Task Every_picture_reaches_the_encoder_while_scratch_stays_within_one_batch()
    {
        var (request, output) = Request(FakeFfmpeg(50), FakeEngine(), batch: 8);

        var run = await SuperResolutionPipeline.RunAsync(request, Hooks(), CancellationToken.None);

        Assert.True(run.ExitCode == 0, run.Error);
        Assert.Equal("50", await File.ReadAllTextAsync(output));
        Assert.InRange(await MostFilesInScratchAsync(), 1, 2 * 8);
        Assert.False(Directory.Exists(request.Workspace));
    }

    /// <summary>Counted as each engine run starts and ends.</summary>
    private async Task<int> MostFilesInScratchAsync() =>
        (await File.ReadAllLinesAsync(Path.Combine(_root, "work", "super-resolution", "highwater"))).Select(int.Parse).Max();

    // More than a pipe holds, so a batch cannot be handed over before the encoder reads it.
    private static IReadOnlyList<string> LargePictures(string input, string output) => ["-i", input, "-o", output, "-s", "2", "--large"];

    private async Task<string[]> EngineEventsAsync() =>
        await File.ReadAllLinesAsync(Path.Combine(_root, "work", "super-resolution", "events"));

    [PosixFact]
    public async Task The_next_pictures_are_read_while_the_engine_works()
    {
        var (request, output) = Request(FakeFfmpeg(24), FakeEngine("waits-for-next"), batch: 16);

        var run = await SuperResolutionPipeline.RunAsync(request, Hooks(), CancellationToken.None);

        Assert.True(run.ExitCode == 0, run.Error);
        Assert.Equal("24", await File.ReadAllTextAsync(output));
        Assert.Equal(["start in-000000", "next-ready in-000000", "start in-000001", "start in-000002"], await EngineEventsAsync());
    }

    [PosixFact]
    public async Task The_engine_starts_its_next_batch_while_the_last_one_is_encoded()
    {
        // The encoder sits on the first picture for three seconds, and the engine does not wait for it.
        var (request, output) = Request(FakeFfmpeg(16, "slow-encoder"), FakeEngine(), batch: 16);
        var secondStarted = TimeSpan.MaxValue;
        var firstEncoded = TimeSpan.Zero;
        var watch = Stopwatch.StartNew();
        var engines = 0;
        var hooks = Hooks() with
        {
            // The decoder is tracked first, then one engine a batch.
            TrackProcess = _ => { if (++engines == 3) secondStarted = watch.Elapsed; return null; },
            TrackEncoder = _ => null,
            ReportBatchCompleted = (batch, _, _) => { if (batch == 1) firstEncoded = watch.Elapsed; },
        };
        request = request with { EngineArguments = LargePictures };

        var run = await SuperResolutionPipeline.RunAsync(request, hooks, CancellationToken.None);

        Assert.True(run.ExitCode == 0, run.Error);
        Assert.Equal("16", await File.ReadAllTextAsync(output));
        Assert.True(secondStarted < firstEncoded, $"the second batch started at {secondStarted}, after the first was encoded at {firstEncoded}");
    }

    [PosixTheory]
    [InlineData(16, 50)]
    [InlineData(16, 48)]
    [InlineData(17, 40)]
    [InlineData(40, 7)]
    public async Task Overlapping_batches_keep_every_picture_in_order_within_the_same_scratch(int batch, int frames)
    {
        var (request, output) = Request(FakeFfmpeg(frames), FakeEngine(), batch: batch);
        var reported = new List<double>();
        var batches = new List<int>();
        var hooks = Hooks() with
        {
            ReportProgress = fraction => { reported.Add(fraction); return Task.CompletedTask; },
            ReportBatchCompleted = (_, written, _) => batches.Add(written),
        };

        var run = await SuperResolutionPipeline.RunAsync(request with { ExpectedFrames = frames }, hooks, CancellationToken.None);

        Assert.True(run.ExitCode == 0, run.Error);
        Assert.Equal(frames.ToString(), await File.ReadAllTextAsync(output));
        Assert.Equal(frames, batches[^1]);
        Assert.Equal(1.0, reported[^1]);
        Assert.Equal(reported.Order(), reported);
        // A batch is its source pictures and their upscales, so it is two files a picture.
        Assert.InRange(await MostFilesInScratchAsync(), 1, 2 * batch);
        Assert.False(Directory.Exists(request.Workspace));
    }

    [PosixFact]
    public async Task A_slow_encoder_receives_the_batches_in_order_and_holds_back_the_engine()
    {
        // The encoder sits on the first picture for three seconds. Without waiting for it, the batches
        // after it would be read, upscaled and handed over meanwhile.
        var (request, output) = Request(FakeFfmpeg(48, "slow-encoder"), FakeEngine(), batch: 16);
        request = request with { EngineArguments = LargePictures };

        var run = await SuperResolutionPipeline.RunAsync(request, Hooks(), CancellationToken.None);

        Assert.True(run.ExitCode == 0, run.Error + run.Log);
        Assert.Equal("48", await File.ReadAllTextAsync(output));
        Assert.InRange(await MostFilesInScratchAsync(), 1, 2 * 16);
    }

    [PosixFact]
    public async Task Nothing_of_the_attempt_is_still_running_once_it_has_failed()
    {
        // The engine fails on the second batch while the first is still being reported as encoded.
        var (request, _) = Request(FakeFfmpeg(16), FakeEngine("fail-second"), batch: 16);
        var reported = false;
        var hooks = Hooks() with
        {
            ReportBatchCompleted = (_, _, _) =>
            {
                File.WriteAllText(Path.Combine(_root, "work", "super-resolution", "reporting"), "");
                Thread.Sleep(1500);
                Volatile.Write(ref reported, true);
            },
        };

        var run = await SuperResolutionPipeline.RunAsync(request, hooks, CancellationToken.None);

        Assert.Equal(3, run.ExitCode);
        Assert.Equal(8, run.PicturesUpscaled);
        Assert.True(Volatile.Read(ref reported));
    }

    [PosixTheory]
    [InlineData("encoder-crash", "stall-second", "encoder crashed")]
    [InlineData("truncate", "stall", "middle of a picture")]
    public async Task A_stage_that_fails_stops_the_engine_working_beside_it(string ffmpegMode, string engineMode, string reason)
    {
        // The engine would work for ten minutes; only the failure beside it can end the attempt.
        var (request, _) = Request(FakeFfmpeg(24, ffmpegMode), FakeEngine(engineMode), batch: 16);
        request = request with { EngineArguments = LargePictures };
        int[] before;
        lock (Started) before = [.. Started];

        var run = await SuperResolutionPipeline.RunAsync(request, Hooks(), CancellationToken.None).WaitAsync(TimeSpan.FromMinutes(1));

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains(reason, run.Error + run.Log);
        lock (Started) AssertAllStopped(Started.Except(before));
        Assert.False(Directory.Exists(request.Workspace));
    }

    [PosixFact]
    public async Task Pictures_already_on_disk_are_not_counted_against_the_room_for_the_next_batch()
    {
        // Exactly the planned room, less what this attempt's pictures use. The engine saves nothing while
        // the room is measured: a picture saved between the count and the reading would be in neither.
        var (request, output) = Request(FakeFfmpeg(40), FakeEngine("saves-after-room-check"), batch: 16);
        request = request with { WorstCaseBatchBytes = 50_000, ReserveBytes = 10_000 };

        var run = await SuperResolutionPipeline.RunAsync(request, Hooks(free: () => 60_000 - BytesIn(request.Workspace)), CancellationToken.None);

        Assert.True(run.ExitCode == 0, run.Error);
        Assert.Equal("40", await File.ReadAllTextAsync(output));
    }

    private static long BytesIn(string workspace) => Directory.GetFiles(workspace, "*.png", SearchOption.AllDirectories).Sum(path =>
    {
        // The attempt is running, and deletes each batch it has finished with.
        try { return new FileInfo(path).Length; }
        catch (FileNotFoundException) { return 0; }
    });

    [PosixFact]
    public async Task Pictures_that_could_not_be_deleted_use_up_the_room_like_any_other_file()
    {
        // Room above the reserve for twice the allowance. The eighty pictures and their upscales need more.
        var (request, _) = Request(FakeFfmpeg(80), FakeEngine(), batch: 16);
        request = request with { WorstCaseBatchBytes = 8_000, ReserveBytes = 10_000 };
        var least = long.MaxValue;
        var hooks = Hooks(free: () =>
        {
            var left = 26_000 - BytesIn(request.Workspace);
            least = Math.Min(least, left);
            return left;
        }) with { DeleteDirectory = _ => throw new IOException("a picture is open in another program") };

        var run = await SuperResolutionPipeline.RunAsync(request, hooks, CancellationToken.None);

        Assert.NotEqual(0, run.ExitCode);
        Assert.True(run.OutOfSpace, run.Error);
        Assert.InRange(least, request.ReserveBytes, long.MaxValue);
    }

    [PosixFact]
    public async Task A_batch_that_could_not_be_deleted_is_tried_again_with_the_next()
    {
        var (request, _) = Request(FakeFfmpeg(48), FakeEngine(), batch: 16);
        var refusals = 0;
        var leftWhenDone = Array.Empty<string>();
        var hooks = Hooks() with
        {
            DeleteDirectory = path =>
            {
                if (path == request.Workspace) leftWhenDone = Directory.GetDirectories(path);
                if (Path.GetFileName(path) == "in-000000" && refusals++ == 0) throw new IOException("a picture is open in another program");
                Directory.Delete(path, recursive: true);
            },
        };

        var run = await SuperResolutionPipeline.RunAsync(request, hooks, CancellationToken.None);

        Assert.True(run.ExitCode == 0, run.Error);
        Assert.Equal(2, refusals);
        Assert.Empty(leftWhenDone);
    }

    [PosixTheory]
    [InlineData("loses-last", 8, "did not produce picture 4")]
    [InlineData("cuts-short", 8, "picture 1 is incomplete")]
    [InlineData("loses-last", 16, "did not produce picture 8")]
    public async Task A_picture_lost_to_a_full_disk_is_reported_as_the_lack_of_space(string engineMode, int batch, string reason)
    {
        // The disk is full while the batch is there, and has room again once any of it is deleted.
        var (request, _) = Request(FakeFfmpeg(batch / 2), FakeEngine(engineMode), batch: batch);
        request = request with { WorstCaseBatchBytes = 1_000, ReserveBytes = 10_000 };
        var pictures = batch / 2;
        var engineDone = false;
        var hooks = Hooks(free: () => Directory.Exists(Path.Combine(request.Workspace, "in-000000"))
            && Directory.GetFiles(Path.Combine(request.Workspace, "in-000000")).Length == pictures && Volatile.Read(ref engineDone) ? 0 : 50_000) with
        {
            ReportProgress = _ => { Volatile.Write(ref engineDone, true); return Task.CompletedTask; },
        };

        var run = await SuperResolutionPipeline.RunAsync(request, hooks, CancellationToken.None);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains(reason, run.Error);
        Assert.True(run.OutOfSpace);
    }

    [PosixFact]
    public async Task A_disk_that_was_full_until_the_batch_before_was_deleted_still_counts_as_lack_of_space()
    {
        // The engine loses its last picture of the second batch while the first still fills the disk.
        // The first is then encoded and deleted before anybody looks.
        var (request, _) = Request(FakeFfmpeg(16), FakeEngine("loses-last-of-second"), batch: 16);
        request = request with { WorstCaseBatchBytes = 1_000, ReserveBytes = 10_000 };
        var first = Path.Combine(request.Workspace, "out-000000");
        var hooks = Hooks(free: () => Directory.Exists(first) && Directory.GetFiles(first).Length == 8
            && !Directory.Exists(Path.Combine(request.Workspace, "in-000000")) ? 0 : 50_000);

        var run = await SuperResolutionPipeline.RunAsync(request, hooks, CancellationToken.None);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("did not produce picture 16", run.Error);
        Assert.True(run.OutOfSpace);
        Assert.Equal(8, run.PicturesUpscaled);
    }

    [PosixFact]
    public async Task A_later_batch_without_room_stops_the_attempt_as_out_of_space()
    {
        var (request, _) = Request(FakeFfmpeg(40), FakeEngine(), batch: 16);
        request = request with { WorstCaseBatchBytes = 50_000, ReserveBytes = 10_000 };
        var calls = 0;

        var run = await SuperResolutionPipeline.RunAsync(request, Hooks(free: () => ++calls == 1 ? 60_000 : 20_000), CancellationToken.None);

        Assert.NotEqual(0, run.ExitCode);
        Assert.True(run.OutOfSpace);
        Assert.Contains("reserve", run.Error);
        Assert.False(Directory.Exists(request.Workspace));
    }

    [PosixFact]
    public async Task Pictures_the_engine_finished_are_counted_even_before_they_are_encoded()
    {
        // The room runs out for the third batch while the encoder is still on the first picture.
        var (request, _) = Request(FakeFfmpeg(24, "slow-encoder"), FakeEngine(), batch: 16);
        request = request with { EngineArguments = LargePictures, WorstCaseBatchBytes = 10_000_000, ReserveBytes = 10_000 };
        var encoded = 0;
        var hooks = Hooks(free: () => Directory.Exists(Path.Combine(request.Workspace, "in-000001")) ? 0 : 20_000_000) with
        {
            ReportBatchCompleted = (_, written, _) => encoded = written,
        };

        var run = await SuperResolutionPipeline.RunAsync(request, hooks, CancellationToken.None);

        Assert.True(run.OutOfSpace, run.Error);
        Assert.Equal(0, encoded);
        Assert.Equal(8, run.PicturesUpscaled);
    }

    [PosixFact]
    public async Task A_slow_model_reports_each_picture_and_is_not_mistaken_for_a_stall()
    {
        // The batch takes twice the stall limit, as a large batch of a slow model does for real.
        var (request, output) = Request(FakeFfmpeg(4), FakeEngine("slow"), batch: 4, stall: TimeSpan.FromSeconds(3));
        var reported = new List<double>();
        var hooks = Hooks() with { ReportProgress = fraction => { lock (reported) reported.Add(fraction); return Task.CompletedTask; } };

        var run = await SuperResolutionPipeline.RunAsync(request, hooks, CancellationToken.None);

        Assert.True(run.ExitCode == 0, run.Error);
        Assert.Equal("4", await File.ReadAllTextAsync(output));
        Assert.Contains(reported, fraction => fraction < 4.0 / 50);
        Assert.Equal(reported.Order(), reported);
    }

    [PosixFact]
    public async Task A_stalled_engine_is_stopped_and_its_scratch_removed()
    {
        var (request, _) = Request(FakeFfmpeg(20), FakeEngine("stall"), stall: TimeSpan.FromSeconds(3));
        int[] before;
        lock (Started) before = [.. Started];

        var run = await SuperResolutionPipeline.RunAsync(request, Hooks(), CancellationToken.None);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("no progress", run.Error);
        lock (Started) AssertAllStopped(Started.Except(before));
        Assert.False(Directory.Exists(request.Workspace));
    }

    [PosixFact]
    public async Task A_paused_queue_is_not_mistaken_for_a_stall()
    {
        var (request, output) = Request(FakeFfmpeg(16), FakeEngine(), stall: TimeSpan.FromSeconds(2));
        var pausedUntil = Stopwatch.StartNew();

        var run = await SuperResolutionPipeline.RunAsync(request,
            Hooks(paused: () => pausedUntil.Elapsed < TimeSpan.FromSeconds(4)), CancellationToken.None);

        Assert.True(run.ExitCode == 0, run.Error);
        Assert.Equal("16", await File.ReadAllTextAsync(output));
    }

    [PosixFact]
    public async Task Cancellation_stops_every_process_before_scratch_is_removed()
    {
        var (request, _) = Request(FakeFfmpeg(20), FakeEngine("stall"));
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        int[] before;
        lock (Started) before = [.. Started];

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SuperResolutionPipeline.RunAsync(request, Hooks(), cancel.Token));

        lock (Started) AssertAllStopped(Started.Except(before));
        Assert.False(Directory.Exists(request.Workspace));
    }

    [PosixFact]
    public async Task An_engine_failure_is_reported_with_its_exit_code_and_log()
    {
        var (request, _) = Request(FakeFfmpeg(10), FakeEngine("fail"));
        var run = await SuperResolutionPipeline.RunAsync(request, Hooks(), CancellationToken.None);
        Assert.Equal(3, run.ExitCode);
        Assert.Contains("vkCreateInstance", run.Log);
    }

    [PosixFact]
    public async Task A_picture_of_the_wrong_size_fails_the_attempt()
    {
        var (request, _) = Request(FakeFfmpeg(10), FakeEngine("wrong-size"));
        var run = await SuperResolutionPipeline.RunAsync(request, Hooks(), CancellationToken.None);
        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("64x36", run.Error);
    }

    [PosixFact]
    public async Task A_crashed_decoder_fails_the_attempt()
    {
        var (request, _) = Request(FakeFfmpeg(10, decoderMode: "crash"), FakeEngine());
        var run = await SuperResolutionPipeline.RunAsync(request, Hooks(), CancellationToken.None);
        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("decoder crashed", run.Log);
    }

    [PosixFact]
    public async Task A_batch_that_would_eat_into_the_free_space_reserve_is_refused()
    {
        var (request, _) = Request(FakeFfmpeg(10), FakeEngine());
        request = request with { WorstCaseBatchBytes = 5_000, ReserveBytes = 10_000 };
        var run = await SuperResolutionPipeline.RunAsync(request, Hooks(free: () => 12_000), CancellationToken.None);
        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("reserve", run.Error);
        Assert.False(File.Exists(Path.Combine(_root, "work", "super-resolution", "highwater")));
    }

    [PosixFact]
    public async Task Linked_scratch_roots_and_attempts_are_refused_before_starting_tools()
    {
        var outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(outside);
        var original = Path.Combine(outside, "original.mkv");
        await File.WriteAllTextAsync(original, "retain original");
        var (request, _) = Request("must-not-start", "must-not-start");
        var scratchRoot = Path.GetDirectoryName(request.Workspace)!;
        Directory.CreateDirectory(Path.GetDirectoryName(scratchRoot)!);
        Directory.CreateSymbolicLink(scratchRoot, outside);

        var throughRoot = await SuperResolutionPipeline.RunAsync(request, Hooks(), CancellationToken.None);

        Assert.NotEqual(0, throughRoot.ExitCode);
        Assert.Contains("linked", throughRoot.Error);
        Assert.Equal("retain original", await File.ReadAllTextAsync(original));
        Assert.Single(Directory.GetFileSystemEntries(outside));
        Directory.Delete(scratchRoot);
        Directory.CreateDirectory(scratchRoot);
        Directory.CreateSymbolicLink(request.Workspace, outside);

        var throughAttempt = await SuperResolutionPipeline.RunAsync(request, Hooks(), CancellationToken.None);

        Assert.NotEqual(0, throughAttempt.ExitCode);
        Assert.Contains("linked", throughAttempt.Error);
        Assert.Equal("retain original", await File.ReadAllTextAsync(original));
    }

    [Fact]
    public async Task Existing_attempt_directories_are_retained_instead_of_reused()
    {
        var (request, _) = Request("must-not-start", "must-not-start");
        Directory.CreateDirectory(request.Workspace);
        var retained = Path.Combine(request.Workspace, "evidence.txt");
        await File.WriteAllTextAsync(retained, "do not reuse");

        var run = await SuperResolutionPipeline.RunAsync(request, Hooks(), CancellationToken.None);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Equal("do not reuse", await File.ReadAllTextAsync(retained));
    }

    [PosixFact]
    public async Task Finishing_the_last_batch_never_needs_room_for_another()
    {
        // Writing the batch and the candidate uses space; the end of the video must not then be
        // refused for lacking room for a batch that will never be read.
        var (request, output) = Request(FakeFfmpeg(6), FakeEngine(), batch: 8);
        request = request with { WorstCaseBatchBytes = 5_000, ReserveBytes = 10_000 };
        var calls = 0;
        var run = await SuperResolutionPipeline.RunAsync(request, Hooks(free: () => ++calls == 1 ? 15_000 : 12_000), CancellationToken.None);
        Assert.True(run.ExitCode == 0, run.Error);
        Assert.Equal("6", await File.ReadAllTextAsync(output));
    }

    [PosixFact]
    public async Task Engine_device_output_and_completed_batches_are_reported_during_the_run()
    {
        var (request, _) = Request(FakeFfmpeg(10), FakeEngine("llvmpipe"), batch: 4);
        request = request with { ExpectedFrames = 10 };
        var reportedLogs = new List<string>();
        var batches = new List<(int Batch, int Written, int? Expected)>();
        var hooks = Hooks() with
        {
            TryReportEngineOutput = log =>
            {
                if (!log.Contains("llvmpipe"))
                {
                    return false;
                }
                reportedLogs.Add(log);
                return true;
            },
            ReportBatchCompleted = (batch, written, expected) => batches.Add((batch, written, expected)),
        };

        var run = await SuperResolutionPipeline.RunAsync(request, hooks, CancellationToken.None);

        Assert.True(run.ExitCode == 0, run.Error);
        Assert.Single(reportedLogs);
        Assert.Contains("llvmpipe", reportedLogs[0]);
        Assert.Equal([(1, 4, 10), (2, 8, 10), (3, 10, 10)], batches);
    }
}
