# Optimisarr documentation

Optimisarr is a safety-first media-library optimiser. It scans and queues work,
verifies each output, and keeps originals in quarantine until you approve purge.

![Optimisarr telemetry bento dashboard showing total space saved, fleet meters, in-flight work, daily savings, recent results, and pending decisions](images/optimisarr-dashboard-dark.png)

## New users

- [Getting started](setup/getting-started.md) - deploy the container and run the first dry-run workflow.
- [Unraid setup](setup/unraid.md) - install the server and optional Linux sidecar from the Unraid Community Applications templates.
- [User workflow](usage/workflow.md) - a friendly walkthrough of the app, from first library to quarantine review.
- [Screenshot gallery](usage/screenshots.md) - the main app and Mac, Windows and Linux sidecars, including light and phone views.

## Day-to-day operation

- [Choose a personal quality setting](usage/personal-quality-check.md) - run a blind video, audio, or image comparison for one library.
- [Safe replacement and rollback](operations/safe-replacement.md) - what has to pass before an original is moved, and how rollback works.
- [Configuration and scheduling](setup/configuration.md) - queue limits, verification gates, per-library automation, exclusions, and backup.
- [Remote workers and sidecars](setup/remote-workers.md) - install and pair Mac, Windows and Linux workers, choose placement, and require worker verification.
- [Linux container sidecar](setup/linux-sidecar.md) - Compose, browser pairing, live monitoring, Intel acceleration and RAM scratch.
- [Hardware acceleration](setup/hardware-acceleration.md)
- [AI super-resolution](setup/super-resolution.md) - install the engine, the Vulkan requirements, what a super-resolution job does, and its limits.
- [Run the NVIDIA quality comparison](setup/nvenc-quality-comparison.md) - create an anonymous NVENC benchmark report without changing the supplied clips.
- [Running behind a reverse proxy](setup/reverse-proxy.md)
- [Media-server integrations](integrations/media-servers.md) - Plex, Jellyfin, Emby, Sonarr, Radarr, and notifications.
- [Optimisarr Desktop (community app)](integrations/optimisarr-desktop.md) - the same scan, verify and quarantine rules in a Windows, macOS or Linux window, without Docker.

## Reference

- [API reference](api.md) - HTTP endpoints used by the UI and local automation.
- [OpenAPI contract](openapi.json) - generated OpenAPI 3.1 document for API tooling.
- [Glossary](glossary.md) - Optimisarr terms in plain English.
- [Documentation standard](documentation-standard.md) - how project docs should be written and reviewed.
- [Product and architecture](product-and-architecture.md)
- [Roadmap](roadmap.md)

## Troubleshooting and project information

- [Troubleshooting](troubleshooting/diagnostics.md) - health/readiness, stalled jobs, failed verification, GPU detection, and stale UI.
- [Known issues](../KNOWN_ISSUES.md) - reproducible problems still present in the current release.
- [Security policy](../SECURITY.md)
- [Code signing policy](../CODE_SIGNING_POLICY.md) - signed Windows release scope, approvals, privacy and verification.
- [Support](../SUPPORT.md)
- [Contributing](development/contributing.md)
- [Full application review prompt](development/application-review-prompt.md) - a repeatable, evidence-led cross-platform review.
- [VMAF v1 and NVIDIA plan](development/vmaf-v1-and-nvidia-plan.md) - implemented SDR model policy, hardware evidence and remaining complete-CUDA feasibility work; installations change only when updated.
- [Perceptual quality and dedupe plan](development/perceptual-audio-image-quality-plan.md) - implemented development audio/soundtrack reports and gates, pipeline costs, and remaining image/quality and dedupe work.
- [Soundtrack quality validation](development/soundtrack-quality-validation.md) - automated checks, real-machine evidence and assessment limits.
- [Application review](reviews/2026-09-30-full-application-review.md) and [tested mitigations](reviews/2026-10-01-review-mitigations.md).
- [Writing a release](development/releasing.md) - the human-first GitHub Release standard and checklist.

## UI Map

| Screen | Use it for |
|---|---|
| Dashboard | Check **Total space saved** (Originals vs Now and per-library breakdown), **Fleet** CPU/GPU meters and issues, **In flight** work with live speed/ETA, **Saved per day**, **Recent results**, and **Needs you** actions. |
| Libraries | Add paths, choose presets, configure media-aware verification and automation, run a personal quality check, scan, enqueue, review candidates, and manage exclusions. |
| Inventory | Inspect discovered files and understand why each one is eligible or skipped. |
| [Exact copies](usage/exact-copies.md) | Review identical complete files in one library without changing media. |
| Queue | Search, filter by library, and sort jobs, watch or manually pause work, read verification reports and job logs, compare save-elsewhere outputs, retry or exclude failures, and replace verified outputs. |
| Quarantine | Compare replacements with originals, open the job log or job details, roll back, approve, or clear finished history. |
| Settings | Tune queue and hardware limits, server-synced colour schemes, language selection (11 languages), replacement policy, integrations, notifications, worker pairing and operational logs, logging retention, tools, backup/import, and the **About** page (version, live pipeline, diagnostics copy, and credits). |

## A note on screenshots

Screenshots use fabricated dummy media created for documentation. No copyrighted material is
used. They are captured from the current local UI with original artwork and simulated API responses.
See [Screenshot capture](images/README.md) for the repeatable capture command and coverage.
