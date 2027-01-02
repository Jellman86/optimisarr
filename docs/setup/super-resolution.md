# AI super-resolution — experimental

Optimisarr can upscale the video of a library that opts in, with one of two engines:

- [Real-CUGAN](https://github.com/bilibili/ailab/tree/main/Real-CUGAN), using
  [nihui's realcugan-ncnn-vulkan](https://github.com/nihui/realcugan-ncnn-vulkan) (MIT licensed;
  the models are MIT licensed by Bilibili). It is trained for anime and other drawn content.
- [Real-ESRGAN](https://github.com/xinntao/Real-ESRGAN), using
  [realesrgan-ncnn-vulkan](https://github.com/xinntao/Real-ESRGAN-ncnn-vulkan) (MIT licensed; the
  project and its models are BSD-3 licensed). Its general model suits live action.

| Library holds | Choose | Scales |
|---|---|---|
| Live-action film and TV | Real-ESRGAN `x4plus` | 4× |
| Drawn content, where speed matters | Real-ESRGAN `animevideov3` | 2×, 3×, 4× |
| Drawn content, fixed 4× | Real-ESRGAN `x4plus anime` | 4× |
| Drawn content, with denoise control | Real-CUGAN | 2×, 3×, 4× |

A model trained on drawn content can make live action look painted, so check a short file before
committing a library to it.

It is **experimental and off by default**. One switch controls everything: while it is off,
its settings are hidden, nothing runs the engine, and a library that opted in behaves exactly
like any other library. Each library keeps its own choice for when you turn it back on.

This is not a video encoder and never replaces NVENC/QSV/VA-API. It replaces the picture only:
frames are upscaled by the engine and re-encoded into a candidate that then passes the same
verification and safe replacement as any other job.

## What you need

The server image for x86-64 includes both engines, each pinned to a release and checked against
its checksum: Real-CUGAN `20220728` and its three model sets under `/opt/realcugan`, and Real-ESRGAN
`20220424` and its models under `/opt/realesrgan`. The image also includes the Vulkan loader and
Mesa drivers.

- **Intel or AMD GPU:** pass the render device to the container (`/dev/dri`), as for hardware
  encoding. Optimisarr adds its user to the device's group at start-up.
- **NVIDIA GPU:** the container runtime must inject the NVIDIA driver with the `graphics`
  capability (for example `NVIDIA_DRIVER_CAPABILITIES=compute,video,utility,graphics`). Render
  group membership alone is not enough.
- **Other architectures:** no engine is bundled, and the settings report it as not installed.
- **CPU:** Real-CUGAN has a CPU mode. Real-ESRGAN has none, so its jobs need a Vulkan GPU.
- **Remote workers:** a Windows or Linux worker can do the upscaling instead, on its own GPU. See
  [On a remote worker](#on-a-remote-worker). The Mac worker cannot.

Optimisarr does not change your Docker permissions, device mappings or host drivers; the
settings page tells you what it finds.

### How fast it is

Upscaling is slow, and the model matters more than anything else. Time per frame, and what that
means for one minute of 24 fps video:

| Engine and model | Upscale | Intel Arrow Lake integrated GPU | NVIDIA RTX 4070 |
|---|---|---|---|
| Real-CUGAN SE | 1080p, 2× | about 6 s (2.5 hours) | about 0.3 s (8 minutes) |
| Real-ESRGAN `animevideov3` | 1080p, 2× | not measured | about 0.2 s (4 minutes) |
| Real-ESRGAN `animevideov3` | 720p, 2× | about 2.5 s (1 hour) | about 1.2 s (30 minutes) |
| Real-ESRGAN `animevideov3` | 720p, 4× | about 3.5 s (1.5 hours) | about 1.3 s (30 minutes) |
| Real-ESRGAN `x4plus anime` | 720p, 4× | about 21 s (8 hours) | about 2.7 s (1 hour) |
| Real-ESRGAN `x4plus` | 720p, 4× | about 66 s (26 hours) | about 7 s (3 hours) |

The 1080p figures for the RTX 4070 come from whole 17-second film clips, from reading to encoding, on
a PC with 16 processor threads. The other Real-ESRGAN figures come from short runs on synthetic
frames, with the engine started for each run, so they look slower than a real film. Treat them all as
a guide. Time grows with the source's size. `x4plus` is impractical on an integrated GPU for anything
but short files. Plan for long jobs, and try a short file first.

Compressing a 4K picture takes a processor core about half a second, so the engine saves its pictures on
half of the processor threads (at least two, at most eight). Results larger than 4K use fewer, to limit
memory; at 4K, eight pictures at once take about 300 MB more than two. On the server, the **CPU thread
limit** setting counts here too. Workers use half of their own processor threads.

## Turn it on

In **Settings → AI super-resolution**, switch on **Enable AI super-resolution (experimental)** and
save. The engine settings then appear, and the status card checks the machine. Choose which engine
to check, and **Test with a small picture** upscales one small picture: the only check that proves
the Vulkan runtime and device work. For Real-ESRGAN it runs `animevideov3` at 2×, and the status
checks that the files for every model are present.

The model, size and noise removal below are Real-CUGAN's, used by a library that has not chosen
Real-ESRGAN. **Runs on** applies to both engines. Only combinations the chosen model has are offered: if
you change the model or the size, the noise level moves to the nearest one it has.

| Setting | Values | Notes |
|---|---|---|
| Real-CUGAN model | SE (default) / Pro / NoSE | The model sets that come with Real-CUGAN: SE is its folder `models-se` (every size and noise level), Pro is `models-pro` (2× or 3×, without Light and Medium), NoSE is `models-nose` (2× only, no noise removal). |
| How much larger | 2× (default) / 3× / 4× | Every picture is made larger by this much. |
| Noise removal | Careful / None / Light (default) / Medium / Strong | Careful changes the picture least. Light and Medium exist only for SE at 2×. |
| Runs on | Automatic (default) / Processor / Graphics card 0–3 | Automatic lets the engine pick. Only choose a card that the test below has used. |
| Program / models folder | empty or absolute paths | Empty uses the bundled engine. Set these only to use a different installation. Each engine has its own pair. Real-ESRGAN's models directory must contain a folder named `models`. |

**Restore defaults** resets the engine settings but leaves the switch as it is. Backups keep
Real-CUGAN's model, size and noise level and each library's model choice. They never turn the
engine on or set what it runs on or its paths, because those depend on the machine.

## Enable per library

While the feature is on, each library has an **AI super-resolution (experimental)** section in its
video settings. Tick **Super-resolution** for libraries whose files you want upscaled, and choose
its **Engine and model**. A library that has not chosen uses Real-CUGAN with the server's settings.
The job's details in the Queue record the engine, model and scale that made its result.

The two Real-ESRGAN `x4plus` models are fixed 4× networks. Asked for a smaller scale, the engine
exits successfully but crops and misstitches the picture, and no later check can tell, so Optimisarr
refuses those combinations.

When a library opts in, also choose **How upscaled video is checked**:

| Choice | What it does |
|---|---|
| Catch broken pictures (recommended, default) | VMAF is measured and recorded, and only its broken-frame floor applies: the lowest frame must stay above the library's catastrophic floor (40 if none is set). It catches corrupted or glitched output without refusing the intended changes. |
| Must meet the quality target | The library's normal VMAF gates apply. Most upscales will be refused. |
| Don't compare pictures | No VMAF; only the structural checks apply. |

VMAF measures how close a result stays to the original, and an AI upscale changes the picture on
purpose. On real anime, a good Real-CUGAN upscale scored about 72 on VMAF v1 where a plain
re-encode of the same frames scored 97 and an ordinary Lanczos upscale 99. Frame, duration,
track, A/V sync, colour and font checks apply whatever you choose.

**Upscaled results always wait for you to review them** before the original is replaced, even
when the library replaces automatically: no metric can prove an upscale looks better.

Only the library's ordinary video jobs run the pipeline; previews, calibration samples and
non-video jobs never do.

## On a remote worker

A paired Windows or Linux worker on protocol 18 or newer can run these jobs. Both packages include
the same two engines, so there is nothing to install apart from the graphics driver. The Linux image
is x86-64 only, and needs the GPU passed in as [described for that image](linux-sidecar.md#ai-upscaling).

**What a worker has to prove.** When it starts, the worker upscales a small picture on its GPU with
every engine, model, scale and denoise level it has, and checks the size that comes back. Only the
combinations that worked are reported. This usually takes a minute or so, during which it does its
other work but is not offered upscales. Software Vulkan (`llvmpipe`) does not count, and workers never use
Real-CUGAN's CPU mode. With more than one GPU, the worker times them and uses the fastest. What it proved, or that it
proved nothing, is in its log under **Settings → Remote workers**. If the test could not run at all, for
example because the work folder was unavailable, the worker says so and tries again every ten minutes.
An engine that failed the test or could not be started is not tried again until the worker restarts.

**Which machine gets the job** follows the library's [placement](remote-workers.md#placement):

| Placement | What happens to an upscale |
|---|---|
| **Here or on a worker** | The server or a worker that proved this engine, model and scale, whichever is free first. |
| **Prefer a worker** | A worker that proved it goes first. The server takes the job after ten minutes, or straight away if no such worker is online. |
| **Only on workers** | It waits for a worker that proved it, and the queue says so if no available worker has. It is never sent as an ordinary encode. The server only does it if remote workers are switched off, because every library then runs on the server. |
| **Only on this server** | The server. |

Before this release every upscale ran on the server, even in a library set to **Only on workers**. Those
libraries now wait for a worker, so change the placement if you have none that can upscale. A library
that also deinterlaces or reduces noise still does all of its work on the server.

**Working space.** An upscaled file is far larger than its source, so the server estimates the source's size
times the square of the scale, plus 64 MiB. A worker needs room for the source, that estimate (twice
if the file carries attachments such as fonts) and one batch of pictures. The server needs room for
the estimate too. A job that does not fit is not offered, or is handed back and tried again later. If the
space runs out after part of the film is upscaled, it counts as a failed attempt. The same worker then
waits before it is offered the film again, from ten minutes up to six hours, and after three different
workers have failed it no worker is offered it. In a library set to **Only on workers** with one or two
workers it keeps being tried, and each try uses the GPU for as long as the last. If the job's earlier
attempts keep saying the working space ran out, give the worker more room or remove the job.

**Checks.** The worker only makes the file. The server measures and checks every upscale itself, even when
**Workers check what they encode** is on, so allow for that work on the server. The original stays where
it is until the result passes and you accept it.

**If the worker stops.** Its programs are ended with it, and it clears the leftover pictures when it next
starts. The server then offers the job again. If only the server restarts, the worker carries on for up to
five minutes and delivers once it is back. After that the job is offered again from the start.

The program paths, **Runs on** and test in the settings above are for the server. A worker uses its
own; `OPTIMISARR_REALCUGAN` and `OPTIMISARR_REALESRGAN` point it at a different copy.

## What a job does

1. Checks the engine, its models and the source before starting. A source the pipeline cannot
   reproduce, or a machine without room for a batch, fails the job with the reason.
2. Decodes the source and upscales it **in batches**: a batch of frames is written to scratch,
   the engine upscales it, the upscaled frames are encoded, and the batch is deleted. Scratch
   therefore stays within one batch (at most 4 GiB, and always above the queue's free-space
   reserve) however long the video is.
3. Encodes the upscaled frames with the selected software or NVIDIA NVENC encoder and quality, and copies the
   source's audio, subtitles, chapters and metadata. For Matroska it also keeps attachments such
   as subtitle fonts; a candidate missing any of them is not accepted. They are copied in once the
   encode has finished, which keeps the audio in step with the picture, so a source with
   attachments briefly needs room for two copies of the upscaled file. Audio is copied even if
   the library normally converts it to AAC or Opus. Container selection follows that copied
   audio, falling back to Matroska when needed, including the Matroska ALAC safeguard.
4. Hands the candidate to the normal verification. The size-saving gates are off, because
   upscaling grows the file; VMAF follows the library's quality check; every structural gate
   applies. A passing result waits for your review, then the normal safe replacement quarantines
   the original, which can be rolled back as always. Auto-replace and move-on-complete settings
   never bypass this review or overwrite a destination with an unreviewed upscale.

The settings for an attempt are fixed when it starts; editing them affects later attempts.
Turning the feature off stops new super-resolution work; an attempt already running finishes,
or you can cancel it from the Queue. Pausing the queue suspends the engine like any encode.
Each attempt has its own scratch folder under `/work/super-resolution`, which is cleared when
Optimisarr starts, so a crash never leaves frames behind for a retry to reuse.

## What it refuses

The engine works on 8-bit RGB pictures. 8-bit and **10-bit** 4:2:0 video are supported: a 10-bit
source is dithered into the engine's 8-bit pictures and the result is encoded back to 10-bit. Most
anime is mastered in 8-bit and released in 10-bit for compression, so this keeps what the release
carries; the VMAF gate still judges every result. To avoid losing detail or timing, these sources
are refused before anything runs, and are left to the normal pipeline:

- other layouts and depths, such as 4:2:2, 4:4:4 or 12-bit video;
- rotated video, or more than one video stream;
- interlaced video, because the engine would enlarge the combing between fields as if it were detail,
  unless the library deinterlaces it first (see [Interlaced video](configuration.md#interlaced-video));
- HDR and variable-frame-rate video;
- libraries whose rules crop, downscale or cap the frame rate;
- Intel QSV, VA-API and VideoToolbox encoders. Choose **CPU only** or **NVIDIA NVENC** in the queue's
  encoder settings for super-resolution. Automatic selection also works when it selects a supported encoder.

Video with non-square pixels, such as a widescreen DVD (720x576 shown at 1024x576), is supported.
The stored picture is upscaled as it is, so a 2x upscale of that DVD is 1440x1152, and the
original's pixel shape is written on the result, so it plays at 2048x1152 with the same shape as
before. Verification checks the pixel shape survived and refuses a result that would play squashed.
H.264 and HEVC carry the shape in the video itself; AV1 carries it in the container only, so a
player that ignores the container shows an AV1 result squashed. Many DVDs are also interlaced:
those still need the library to deinterlace them.

NVENC accepts the engine's converted frames directly, including 10-bit HEVC and AV1 on GPUs that
support those codecs. It uses the same constant-quality, preset and advanced encoder settings as
an ordinary encode. Upscaling still runs on a Vulkan device; selecting software encoding changes the
final encoding stage, not the upscaling device. A worker uses NVENC if it proved it, and software
otherwise.

[NVENC hardware acceptance and its limits](../engineering/hardware-validation/2026-11-15-super-resolution-nvenc.md).

A library that reduces noise (see [Reduce noise](configuration.md#reduce-noise)) cleans the
pictures before the engine sees them, so the engine does not sharpen noise into false detail.
Real-CUGAN's noise level then applies on top, so a library with both may want a lower one.

The RGB round trip uses the source's colour matrix and range, then restores its colour tags.
Untagged HD sources use BT.709 and untagged SD sources use BT.601 for that conversion; explicit
wide-gamut colour is refused. Executable and model paths must be absolute, or empty to use the
bundled engine. Linked scratch directories are refused and existing attempts are never reused.

Audio and subtitles are copied untouched; the library's audio re-encode rules do not apply.

## Troubleshooting

- **Not installed:** no engine was found. Use the x86-64 image, or set the executable path.
- **Something is not set up correctly:** the chosen combination has no model, a model file is missing, or the
  engine is not executable. The status names what is missing.
- **Vulkan was not found:** the image includes it, so this means a custom
  installation without `libvulkan.so.1`.
- **The test fails with `vkCreateInstance failed`:** no GPU driver is reachable. Check the
  device mapping, or the NVIDIA `graphics` capability.
- **The test warns about software Vulkan (`llvmpipe`):** the engine used CPU rendering.
  On NVIDIA in Docker, check that `NVIDIA_DRIVER_CAPABILITIES` includes `graphics`
  (`compute,video,utility,graphics`); on Intel or AMD, pass `/dev/dri`.
  If NVIDIA encoding works and the warning persists with `graphics` enabled, temporarily set
  `VK_LOADER_DEBUG=error,warn,driver` in the container environment and repeat the test.
  Open **Technical details** below the result to see which Vulkan driver manifests the loader found
  and any errors loading them.
  On a native Linux host, compare this with `vulkaninfo --summary` on the host. If the GPU appears
  on the host only, check the NVIDIA Container Toolkit version and the driver files it mounts.
  Remove the debug setting after collecting the output.
- **Not enough working space:** free space on the work volume, or lower the queue's free-space
  reserve.
- **An upscale keeps waiting for a worker:** open the worker's log under **Settings → Remote workers**. It
  names the models it proved, or says that no engine could upscale a picture on a Vulkan GPU. After
  fixing the driver or the container's GPU access, restart the worker so it tries again.
