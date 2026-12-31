# Optimisarr Windows sidecar

A Windows machine that contributes spare encoding capacity to an Optimisarr server, the way the
[macOS sidecar](../macos/README.md) does. Same protocol, same guarantees: the server decides what to
encode, this machine encodes it and returns a candidate with any requested verification evidence.
Only the server can replace or quarantine original library files. The sidecar manages its own
downloaded source, candidate and scratch files.

## Why it is built this way

**A Windows service with a tray companion.** The macOS sidecar is a menu-bar app, so it only works while
someone is logged in. A desktop that spends the night at the login screen is exactly the machine
worth lending to a transcode queue, so the work belongs in a service that starts with the machine.

**A service cannot show a tray icon.** Session 0 has no desktop. So there are two processes: the
service does the work, and a small tray application, launched at logon, shows what it is doing and
talks to it locally. The tray is a window onto the service, never a requirement for it.

**FFmpeg is bundled.** Windows has no equivalent of "the FFmpeg everyone has", and builds vary
enormously in which encoders and which VMAF backends they carry. A pinned build is the only way a
capability probe means anything, and the only way the advertised capabilities can be relied on. The redistributable bundle uses CPU VMAF.

## Layout

```
src/Optimisarr.Sidecar.Core      Protocol, probing and execution; no Windows-only dependencies.
src/Optimisarr.Sidecar.Service   Windows service, pairing and local monitor pipe.
src/Optimisarr.Sidecar.Tray      WPF Compact Monitor and tray controls.
installer/                      MSI build, payload notices and installation tests.
tests/                          Core and local pipe tests.
```

`Optimisarr.Sidecar.Service` hosts the worker; `Optimisarr.Sidecar.Tray` provides the compact
monitor anchored to the notification-area screen. Preferences and diagnostics stay inside the panel.
The active card shows a small frame from the worker's downloaded source while the activity panel
is open (up to 32 KiB, including during quality measurement and verification) and renders a subtle
frosted box-art backdrop from `GET /api/workers/leases/{leaseId}/artwork` with a live-frame
fallback (omitted under reduced transparency or Windows High Contrast); Processing details keeps
each preview with its own job. Sampling is best-effort and never
changes an encode. Standalone audio shows a bounded source spectrogram; unsupported previews keep a labelled fallback.
Changing pages or expanding **Processing details** keeps the rounded panel inside that screen’s
working area. It dismisses on focus loss or Escape and is not an always-on-top window.
The tray, panel, executable and Start shortcut share the main application’s Pulse icon and follow
the server's synced colour scheme (**Pulse**, **Green**, or **Blue**) as well as light/dark mode.
When working, the tray and monitor header logo animate using pre-rendered frames of the Pulse wave
from the web renderer; the bundled static icon remains the idle and reduced-motion frame. Regenerate both
themes' native atlases with `npm run brand:assets`
from `web/` after changing the icon artwork.
The tray is optional: closing it leaves work running. See [installer notes](installer/README.md)
for the unsigned MSI preview, pairing, upgrade safeguards and release limitations.

**Shut down when work is complete** is available from the tray menu and Compact Monitor. The
service immediately stops claiming jobs, reports zero capacity to the server, and keeps current
verification, uploads and result acknowledgement running. Only after the server confirms draining
and no job is held does a 60-second, cancelable countdown begin. A lost connection or an
unacknowledged lease blocks power-off and explains why. Closing the tray leaves the request armed;
canceling restores the previous pause setting. The request is never restored after a service
restart. If Windows denies the shutdown request, the monitor shows the error without retrying.

## The Compact Monitor

Screenshots use fabricated dummy media created for documentation, invented machine names and
example server addresses. No copyrighted media material is used.

See the [sidecar screenshot gallery](../../docs/usage/screenshots.md#windows-tray) for idle,
light appearance, preferences and audio fallback views, and [capture provenance](../../docs/images/README.md#sidecar-captures).

<img src="../../docs/images/optimisarr-sidecar-windows-encoding.png" width="390" alt="Dark Windows Compact Monitor showing a fabricated Prism Field encoding job with frosted preview backdrop and resource readings">

<img src="../../docs/images/optimisarr-sidecar-windows-two-jobs.png" width="390" alt="Expanded Windows Processing details showing two separate fabricated job previews">

<img src="../../docs/images/optimisarr-sidecar-windows-shutdown.png" width="390" alt="Dark Windows Compact Monitor with optional shutdown armed, new assignments stopped, and a cancelable countdown">

<img src="../../docs/images/optimisarr-sidecar-windows-light-shutdown.png" width="390" alt="Light Windows Compact Monitor showing the same cancelable shutdown countdown">

If a frame is unavailable, the monitor keeps a labelled placeholder. Previews are sampled from
the worker's local source only while the activity panel is open; they never affect encoding or
verification.

<img src="../../docs/images/optimisarr-sidecar-windows-light-preferences.png" width="390" alt="Light Windows Preferences showing pairing, worker start and tray sign-in controls inside the native panel">

[Compare native activity, Processing details and Preferences on both platforms](../../docs/design/windows-sidecar/native.html).

**GPU load** comes from the Windows `GPU Engine` performance counters, the source Task Manager
uses, so AMD and Intel GPUs report it as well as NVIDIA. The figure is the busiest encode, decode,
video-processing, 3D, compute or copy engine on any GPU in the machine, including work by other
programs; it is not split per GPU. It is read in the background every five seconds while the
worker is checking in or the tray is open, and shows a dash when it cannot be read or is more
than fifteen seconds old. `nvidia-smi` is used only where
the counters are unavailable. The figure is for display; it does not decide which jobs a worker
is offered.

### Running more than one job at a time

The worker takes one job at a time by default. To let it run up to four together, change it in one
of two ways (the file takes precedence over the environment variable, and both are read when the
service starts):

1. **From the tray (recommended):** open **Preferences** and choose **Change work folder & jobs…**,
   or right-click the notification-area icon and choose **Work folder & jobs… (administrator)**.
   Saving writes `%ProgramData%\Optimisarr\Sidecar\concurrency` (locked to SYSTEM and Administrators),
   restarts `OptimisarrSidecar`, and reads back what the restarted service actually accepted.
2. **From an administrator PowerShell window:** set the machine-wide environment variable
   `OPTIMISARR_SIDECAR_CONCURRENCY` (or write `%ProgramData%\Optimisarr\Sidecar\concurrency` and
   lock it to SYSTEM and Administrators with `icacls`), then restart the service (or restart Windows
   so the service picks up a changed environment variable):

```powershell
[Environment]::SetEnvironmentVariable('OPTIMISARR_SIDECAR_CONCURRENCY', '2', 'Machine')
```

The service trusts the `concurrency` override file only under the same rules as `work-location`: it
must be an ordinary file with one name, owned by Administrators or SYSTEM, and changeable by no
other account. An unusable or untrusted value is ignored: the worker keeps taking one job and writes
a warning to the Event Log (and shows the reason in Preferences). Remove the override file, or the
variable, and restart to return to one job.

The worker reports this number to the server as its job slots. It does not assign jobs to a
particular GPU: two jobs use whichever encoders their libraries chose, so they can share one
GPU. Allow for each job's CPU, GPU and working space. Older NVIDIA consumer drivers cap how many
NVENC encodes can run at once, so keep the number within what your driver allows. The worker takes
at most one new job per check-in (every 30 seconds), so each one is offered against free space that
already counts the jobs started before it. While more than one job is allowed, each job holds the
working space the server estimated for it (one and a half times the source) until it finishes;
quality-first jobs already reserve their own larger workspace. A job that would not fit beside the
others is handed back to the server without being fetched, and the worker says which: other
running jobs, too little free space, space that could not be read, or a job of unknown size.

## Capabilities

Every capability is **proved before it is advertised**, never read from `ffmpeg -encoders`. A build
carrying NVENC lists it on a machine with no NVIDIA card; a driver too old for the build fails when
the encoder is first opened, not when it is listed. The macOS sidecar shipped a bundled libx265 that
segfaulted on its first frame while being offered to the server as a capability, and a job scheduled
against a capability the machine cannot honour can only fail and come back.

So each of these runs for real at service start:

| Capability | How it is proved |
| --- | --- |
| Video encoders | Three frames of synthetic video, at a size that clears NVENC's minimum |
| Audio encoders | A fifth of a second of silence |
| Hardware decoders | Encode a clip, then decode it back with the accelerator engaged |
| VMAF | Score both complete VMAF v1 HD/UHD models on the CPU; require finite frame evidence |
| AI upscaling | Upscale a small picture on the GPU with each engine, model and scale, and check the size that comes back |

Encoders looked for are libx264, libx265, libsvtav1, and the NVENC, Quick Sync and AMF families.
Audio is narrowed to what Optimisarr can actually ask for, including `libopus` and `libmp3lame`,
because claiming one the build lacks means a job handed over and refused with "Unknown encoder".

**NVIDIA VMAF** is the one capability that cannot be inferred at all. A build can carry
`libvmaf_cuda` while the machine has no usable CUDA device, and the server sends a GPU measurement
command on the strength of this answer alone, so it is scored for real.

**AI upscaling** runs through a Vulkan GPU driver, which the graphics driver installs. The upscaling
proof runs beside the worker's check-ins, because it takes up to a minute or so, and the worker is
not offered upscales until it has finished. Windows' software Vulkan devices never count. On a PC
with more than one GPU the worker times each and keeps the fastest. The engines are installed with
the worker; to use another copy, set the machine environment variable `OPTIMISARR_REALCUGAN` or
`OPTIMISARR_REALESRGAN` to the full path of its `.exe`, with its models beside it, and restart the
service. See [AI super-resolution](../../docs/setup/super-resolution.md#on-a-remote-worker).

## Setting up a machine to test on

See [Setting up a Windows test host](docs/test-host-setup.md): remote access, tooling, the scratch
folder, and optionally WSL with Docker for testing the server image against an NVIDIA GPU.

## Installing it on a machine

Use the [MSI installer](installer/README.md) for a normal installation. It includes FFmpeg, ffprobe,
the service, the tray companion and private Microsoft .NET/Windows Desktop runtimes. No separate
runtime installation is needed. First installation leaves the worker stopped until it is paired.
For a paired MSI update, use the [checked update route](installer/README.md#checked-updates-and-recovery).
It requires sustained service health and fresh server check-ins, and keeps the previous installer
for verified recovery. File installation alone is not a completed worker update.

1. Open **Optimisarr Sidecar** from Start and click its notification-area icon.
2. In **Preferences**, choose **Pair this PC**, enter the server address and its short-lived pairing
   code, then start the worker. Pairing and service start require administrator approval.
3. Enable **Open tray at sign-in** if wanted. The service starts with Windows independently of this
   per-user preference, and continues working when the tray is closed or nobody is signed in.

For headless pairing, run an administrator PowerShell window and read the code from standard input:

```powershell
Set-Location 'C:\Program Files\Optimisarr Sidecar'
.\runtime\dotnet.exe .\Optimisarr.Sidecar.Service.dll --pair https://optimisarr.example.com
# Type the short-lived pairing code, then press Enter.
Start-Service OptimisarrSidecar
```

The service is a managed assembly launched by the bundled Microsoft-signed `dotnet.exe`. The WPF
tray has its own apphost executable and uses the private desktop runtime. The current MSI and tray
apphost are unsigned previews; see the installer’s distribution status before sharing them. Do not
disable Smart App Control or other Windows protections to run a preview.

### Work directory and RAM scratch

Each job downloads its source and writes its candidate into its own folder under the work
directory, `C:\OptimisarrWork` by default. That sits on the system drive, which is rarely where
anyone wants tens of gigabytes of scratch. Move it from **Preferences -> Change work folder & jobs…**
in the tray (which prompts for administrator approval, writes the locked override file, restarts the
service, and checks what the restarted worker accepted), or in one of two headless ways, both read
when the service starts, with the file taking precedence:

1. **The work-location file**, `%ProgramData%\Optimisarr\Sidecar\work-location`, holding one
   line: the folder, for example `D:\OptimisarrWork`. Upgrades and uninstalls leave this folder in
   place, so the setting survives them.
2. **The machine-wide environment variable** `OPTIMISARR_SIDECAR_WORK`, the setting the Linux
   worker reads too.

From an administrator PowerShell window, drain the worker and wait for its jobs, then:

```powershell
$file = "$env:ProgramData\Optimisarr\Sidecar\work-location"
Set-Content -LiteralPath $file -Value 'D:\OptimisarrWork' -Encoding utf8
icacls $file /inheritance:r /grant:r '*S-1-5-18:F' '*S-1-5-32-544:F'
icacls $file /setowner '*S-1-5-32-544'
Restart-Service OptimisarrSidecar
```

Restarting hands back any running job, and the next ones use the new folder. The previous folder
is not moved or emptied. Delete the file, or the variable, to go back to the default. Existing
installations keep `C:\OptimisarrWork`, or their variable, until one is set.

The folder must be a full path to a folder on a local drive: not a drive root such as `D:\`, not a
network share, without quotes, no longer than 200 characters, and without a folder named after a
device (`CON`, `NUL`, `AUX`, `PRN`, `COM1`–`COM9`, `LPT1`–`LPT9`, with or without an extension).
The service runs as LocalSystem, so it trusts the file only when it is an ordinary file with one
name, owned by Administrators or SYSTEM, and no other account can do more than read it. The two
`icacls` lines make that so whichever account wrote the file; without them, a file in a folder made
by hand rather than by the installer can carry its author's own access and be refused. If it is
still refused, delete the file and create it again from the administrator window: a file that
other accounts could once change, or a link or second hard link in its place, is never trusted.
**A setting that cannot be used stops work rather than falling back to `C:\OptimisarrWork`.** The
worker stays connected but offers the server no working space and no job slots, so it is offered
nothing. The Event Log entry written at start names the folder in use and where the setting came
from, or says what is wrong with it; it is a warning whenever the worker cannot take jobs.

#### Who can use the work folder

The work folder is where a service running as SYSTEM creates and deletes files, so it is for SYSTEM
and Administrators only. By default Windows lets any signed-in account create folders at the root
of a drive and change anything beneath them; left like that, any of them could replace the work
folder, or a job's folder inside it, with a junction, and the service would then write and delete
wherever it pointed.

- **A new work folder** is created by the service with SYSTEM and Administrators full control,
  nothing inherited from the drive, and is checked every time the service starts.
- **An existing folder other accounts can change, holding only the worker's own files** (one an
  earlier version of the service created, owned by SYSTEM or Administrators and still carrying the
  drive's access) is rebuilt when the service starts (an empty folder you made in an administrator window counts
  too): the worker's leftovers in it
  (`.optimisarr-native`, `job-*` and `native-*`) are deleted without following any link, the folder
  is deleted, and it is created again locked. The Event Log records that it was. Resetting only the
  folder's own access would not be enough, because everything already inside keeps the drive's
  access, and a handle another account opened on the folder before keeps working; deleting it
  retires both. A locked folder whose worker leftovers other accounts can change is rebuilt the same
  way. A folder is rebuilt only at start, never under running jobs: one opened up while the service
  runs stops work until the service is restarted.
- **A folder that also holds files the worker did not make** is refused and left exactly as it is,
  and the Event Log entry names them. Move them somewhere else and restart the service, which then
  rebuilds the folder.
- **A folder anyone else owns** (one you created by hand without an elevated prompt, for instance)
  is refused, and the Event Log entry gives the fix. From an administrator window, either delete it
  and let the service create it, or lock it yourself:

  ```powershell
  icacls 'D:\OptimisarrWork' /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F'
  icacls 'D:\OptimisarrWork' /setowner '*S-1-5-32-544'
  Restart-Service OptimisarrSidecar
  ```

- **A folder reached through a link** is refused: the work folder or any folder above it that is a
  junction, symbolic link or a volume mounted into a folder. Use the drive's own letter.
- **A job's folder** (`job-<id>`) is created only where nothing exists. A plain folder an earlier run
  left behind is cleared first; a link, a file, or a folder another account made or can change stops
  that job and hands it back.

While the service runs it holds the work folder and every folder above it open, so none of them can
be renamed, deleted or replaced, and a RAM drive holding them cannot be unmounted cleanly. Stop the
service first. It also keeps a file, `.optimisarr-work-folder`, in the work folder and holds it
open: an empty folder can be turned into a junction in place by anyone allowed to write its
attributes, so the work folder is never left empty. Each folder on the path is found inside the
one before it rather than by name, and a job's folder is emptied the same way, so a folder turned
into a junction part-way through is never followed. It checks the folder again before every check-in and every job, and stops taking work
the moment the folder fails.

**Drives without access control.** FAT32 and exFAT, which many RAM-drive tools format by default,
have no owners or permissions, so the folder cannot be protected: any account on the machine could
change or replace a job's files there, including the VMAF log its quality is judged by. Such a work folder is refused. Format the
drive as NTFS if the tool allows it. To accept the risk instead, on a machine where every account
is trusted, set the machine-wide variable and restart the service:

```powershell
[Environment]::SetEnvironmentVariable('OPTIMISARR_SIDECAR_WORK_ALLOW_UNPROTECTED', '1', 'Machine')
Restart-Service OptimisarrSidecar
```

The Event Log then warns at every start that the folder is unprotected. Only `1` counts; remove the
variable to refuse such drives again. Links are refused even with it set.

**RAM scratch.** Windows has no built-in RAM filesystem like Linux's tmpfs, and this sidecar does
not create RAM disks the way the Mac sidecar does. To work in memory, mount a RAM drive with a tool
such as ImDisk, give it a drive letter nothing else uses, and point the work location at a folder on
it, such as `R:\OptimisarrWork`. Size it so a job's source and candidate fit with room to spare,
and leave enough memory for FFmpeg and the rest of the machine. The drive's size is the limit:
the server offers a job only when the worker reports enough free working space for it, as on a Linux
worker with a sized tmpfs.

- The start-up Event Log entry says whether Windows reports the volume as a RAM disk. Most RAM-drive
  tools present an ordinary fixed disk, and the worker then treats it as a disk. When Windows does
  report a RAM disk, the worker also counts working space against free memory, alongside running
  more than one job and quality-first audio and image work. That can refuse work a pre-allocated
  RAM drive would have held, but never the reverse.
- If the RAM drive is missing, for example after a restart before the tool remounts it, the worker
  reports no free working space and takes nothing. It never writes to another drive instead. Once
  the drive is back, the next check-in recreates the locked folder and ordinary jobs resume.
  **Restart the service after remounting** to get quality-first audio and image work back: the
  worker proves it can do that work in the work folder only when the service starts.
- Give the RAM drive its own letter. A RAM drive mounted into a folder on another disk is a link,
  and is refused; while unmounted, the empty folder left behind would be ordinary disk anyway.
- A RAM drive's contents are lost on restart. That loses only in-flight scratch: the original
  never leaves the server, and the job runs again once it is handed back or its lease lapses.

### Worker placement and strict verification

When a library requires a smaller output, the assignment carries a frozen candidate byte limit.
The worker stops a full encode that exceeds it and reports a terminal **Size saving** failure; it
does not hand the job to another worker to repeat the same encode. The source file is retained.
An optional minimum useful saving on the library tightens that frozen limit (10% means the output
must be at most 90% of the source); blank retains the any-reduction rule.
An optional maximum allowed saving adds a frozen final-size floor (65% requires at least 35% of
the source). Updated Windows sidecars reject a smaller finished candidate before final full-file VMAF verification or upload
with a terminal **Compression ceiling** result; blank leaves compression unrestricted.

Enable **Remote workers** under **Settings → Files & safety** on the server, then pair through
**Settings → Remote workers**. Fresh installations enable workers; existing choices are preserved. If these controls are absent,
remove any `OPTIMISARR_EXPERIMENTAL_REMOTE_WORKERS=false` override and redeploy through the
normal deployment process. Each library chooses placement under **Schedule & replace →
Where this library's work may run**. **Only on workers** keeps eligible video and audio re-encodes off the
container; **Prefer a worker** allows server fallback after ten minutes. Remote workers must remain
enabled for these placement choices to apply. Remuxes and image jobs remain server work. Standalone audio needs protocol 6 and its selected audio encoder.

**Verify entirely on the sidecar** defaults on for new installations and applies to new assignments.
It asks updated sidecars for source/candidate probes, complete candidate decode, timestamp checks,
optional audio loudness measurements and any configured VMAF measurements. The server binds this
evidence to the transferred source and candidate hashes and evaluates its safety rules. Missing or
invalid evidence fails the strict job rather than causing a server-side verification fallback.

This removes media verification from the server for those worker jobs. It does not remove server
scheduling, file transfers and hashing, database work, evidence evaluation or replacement/quarantine.
With the toggle off, the server retains normal verification and measurement fallback.


Full videos keeping their original frame rate require matching source/candidate decoded-picture
counts. Missing counts, lost pictures or added pictures block replacement. This needs protocol 9
when strict verification is enabled. Counting adds a full decode of each file on the worker; those
counts are reused when full-file or sampled VMAF needs frame pairing. With strict verification off, the server
measures the counts. Update the sidecar alongside the server; existing pairing is retained.
Previews and intentional frame-rate conversions keep their existing checks.

### Manual developer installation

A source-only installation is still available for debugging. It requires a machine-wide .NET 10
runtime and a matching FFmpeg/ffprobe bundle next to the service. From `sidecars/windows`:

```powershell
dotnet publish src\Optimisarr.Sidecar.Service\Optimisarr.Sidecar.Service.csproj -c Release -o C:\OptimisarrSidecar
dotnet C:\OptimisarrSidecar\Optimisarr.Sidecar.Service.dll --pair https://optimisarr.example.com
# Type the pairing code and press Enter, then register the service:
dotnet C:\OptimisarrSidecar\Optimisarr.Sidecar.Service.dll --install
Start-Service OptimisarrSidecar
```

Do not register this over an MSI-owned service. Conversely, the MSI refuses a manually registered
service until it is explicitly drained and its old registration removed. Pairing is retained in
`%ProgramData%\Optimisarr\Sidecar`; do not delete it during migration.

## Building and testing

```bash
cd sidecars/windows
dotnet test tests/Optimisarr.Sidecar.Core.Tests
```

The core targets `net10.0` and has no Windows-only dependencies, so this works on macOS and Linux
too. Build the complete WPF/service solution on Windows with:

```powershell
dotnet build Optimisarr.Sidecar.slnx -c Release -warnaserror
.\src\Optimisarr.Sidecar.Tray\bin\Release\net10.0-windows\Optimisarr.Sidecar.Tray.exe --verify-popover
```

The native check opens the actual monitor, changes pages and disclosure state, and checks its
working-area anchor. `--render-monitor <directory>` writes isolated fixture images without polling
a live worker, including preview, fallback and two-job states. Set
`OPTIMISARR_PREVIEW_FFMPEG` to an installed `ffmpeg.exe` before running the focused native preview
test to exercise synthetic video frames, audio spectrograms and audio verification without a VMAF tool.

To prove AI upscaling on a machine with a GPU, fetch the engines and run the hardware test. It proves
every model, then upscales a two-second film with each engine through the same code a job uses:

```powershell
.\scripts\fetch-ffmpeg.ps1 -Destination C:\upscale-tools
.\scripts\fetch-upscalers.ps1 -Destination C:\upscale-tools
$env:OPTIMISARR_UPSCALE_FFMPEG = 'C:\upscale-tools\ffmpeg.exe'
$env:OPTIMISARR_UPSCALE_ENCODER = 'hevc_nvenc'   # leave unset for libx265
$env:OPTIMISARR_REALCUGAN = 'C:\upscale-tools\realcugan\realcugan-ncnn-vulkan.exe'
$env:OPTIMISARR_REALESRGAN = 'C:\upscale-tools\realesrgan\realesrgan-ncnn-vulkan.exe'
dotnet test tests\Optimisarr.Sidecar.Core.Tests -c Release --filter SuperResolutionHardware --logger "console;verbosity=detailed"
```

[Installer validation](installer/README.md#validation) additionally exercises the
installed binaries and private runtime. Real GPU and end-to-end media checks use the
[media acceptance harness](../../docs/development/media-acceptance.md).

## Releases

Follow the repository [release checklist](../../docs/development/releasing.md). The
[Windows installer workflow](../../.github/workflows/windows-installer.yml) currently builds and
tests unsigned preview artifacts on relevant pull requests, manual dispatch and reviewed `vX.Y.Z`
tags. For a tag, the tested MSI and checksum are attached to the matching draft release alongside
the Mac packages. Publish only after all exact-tag checks pass and matching media-tool sources are
available. The Windows download remains explicitly an unsigned preview.

The MSI version defaults to `Directory.Build.props`; `installer/build.ps1 -Version <version>`
overrides it for an explicit build. Tag publication requires the tag and shared version to agree.
Public distribution requirements are listed in the [installer notes](installer/README.md#distribution-status).

Gated VMAF v1 jobs require protocol 7. The worker probes the candidate's actual format for banding
measurement; NVENC can encode while complete v1 scoring runs on the same worker's CPU. A CUDA
filter listing does not prove the missing upstream v1 feature extractors. Use the bundled pinned
v3.2.1 toolchain; upstream score logs can still label that archive `3.2.0`.

## Job logs

Protocol 17 sidecars automatically record their own steps, failures, and (at **Verbose** or when a
command fails) FFmpeg/ffprobe commands and output for each job they hold, and also stream on-device
operational logs (`POST /api/workers/log`) to the main server. Lines are spooled to disk
under `%ProgramData%\Optimisarr\Sidecar\job-logs` (capped at 10 MB per job), filtered for
credentials, sent in numbered batches while the job runs, and retried after a lost connection or
restart for up to 24 hours after the lease ends. Open any job's log from Queue, or open this
machine's operational log from **Settings → Remote workers** or **Settings → System → Logging**.
See the [troubleshooting guide](../../docs/troubleshooting/diagnostics.md#job-logs-and-server-logs).
