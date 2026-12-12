"""Execute real application workflows exclusively against an owned test instance."""
from __future__ import annotations

import json
import math
import os
import re
from pathlib import Path
import shutil
import time

from .core import Blocked, inside, quality_failures, require, save, sha256
from .quality_first import validate_search, validate_image_command
from .image_metadata import add_synthetic_image_metadata, read_icc_profile
from .media import compare_report, validate_shadow_report, validate_soundtrack_report
from . import audio_tags

TERMINAL = {"ReadyToReplace", "Completed", "Failed", "Cancelled"}
MODES = {"libx264": "Cpu", "libx265": "Cpu", "libsvtav1": "Cpu",
         "h264_nvenc": "NvidiaNvenc", "hevc_nvenc": "NvidiaNvenc", "av1_nvenc": "NvidiaNvenc",
         "h264_qsv": "IntelQsv", "hevc_qsv": "IntelQsv", "av1_qsv": "IntelQsv",
         "h264_vaapi": "Vaapi", "hevc_vaapi": "Vaapi", "av1_vaapi": "Vaapi",
         "h264_videotoolbox": "Auto", "hevc_videotoolbox": "Auto"}
CODECS = {"libx264": "h264", "libx265": "hevc", "libsvtav1": "av1"}
DEFAULT_GATES = {"harmonic": 93, "p5": 80, "minimum": 50}


def encoder_mode(encoder):
    if encoder not in MODES:
        raise Blocked(f"No acceptance scenario for advertised encoder {encoder}")
    return MODES[encoder]


def soundtrack_source_audio(*, lossy=False, overs=False, surround=None, mono=False):
    require(sum((lossy, overs, surround is not None, mono)) <= 1, "Conflicting soundtrack fixture properties")
    if lossy:
        return ["-c:a", "aac", "-b:a", "96k", "-ac", "2"]
    if surround is not None:
        return ["-c:a", "flac", "-ac:a:1", "2"]
    if mono:
        return ["-c:a", "flac", "-ac:a:0", "1", "-ac:a:1", "2"]
    return ["-c:a", "pcm_s16le", "-ac", "2"]


def mkvpropedit_metadata(seconds, tracks):
    duration = f"{int(seconds) // 3600:02}:{int(seconds) // 60 % 60:02}:{int(seconds) % 60:02}.000000000"
    args = []
    for index in range(tracks):
        for tag in ("DURATION=", "DURATION-eng=" + duration, "_STATISTICS_WRITING_APP-eng=mkvpropedit"):
            args += [f"-metadata:s:a:{index}", tag]
    # FFmpeg normally regenerates plain DURATION at trailer time. Live Matroska keeps only
    # our suffixed metadata, emulating a subsequent mkvpropedit statistics rewrite.
    return args + ["-live", "1"]


def decoded_peak(tools, fixture):
    log = tools.run(tools.ffmpeg, ["-nostdin", "-hide_banner", "-i", tools.path(fixture),
        "-map", "0:a:0", "-af", "astats", "-f", "null", "-"], include_stderr=True)
    peaks = [float(value) for value in re.findall(r"Peak level dB:\s*([^\s]+)", log)]
    require(peaks and all(math.isfinite(value) for value in peaks), "No finite decoded peak measurement")
    return 10 ** (max(peaks) / 20)


def missing_workers(workers, required):
    usable = {worker["name"] for worker in workers
              if worker.get("online") and not worker.get("revokedAt") and worker.get("videoEncoders")}
    return [name for name in required if name not in usable]


class Harness:
    def __init__(self, api, tools, root, report, *, timeout=900, restart=None):
        self.api, self.tools, self.root, self.report = api, tools, Path(root), report
        self.timeout = timeout
        self.restart = restart
        self.prefix = "acceptance-" + self.root.name + "-"
        self.workers = []
        self.job_ids = set()
        self.observers = {}

    def preflight(self):
        # Fresh instances only: names, empty databases and actual work-root correspondence all
        # matter. Merely naming a library 'test' does not make a production server disposable.
        require(not self.api.request("/api/libraries"), "Acceptance needs a fresh instance without libraries")
        require(not self.api.request("/api/jobs"), "Acceptance needs an empty queue and history")
        require(not self.api.request("/api/replacements"), "Acceptance needs empty replacement history")
        status = self.api.request("/api/queue/status")
        require(status["workRoot"].rstrip("/") == self.tools.path(self.root / "work").rstrip("/"),
                "Server work root does not match the owned acceptance directory")
        self.settings = self.api.request("/api/settings")
        self.workers = self.api.request("/api/workers")
        require(not any(w["heldLeases"] for w in self.workers), "Workers still hold existing leases")
        names = [w["name"] for w in self.workers if not w["revokedAt"]]
        require(len(names) == len(set(names)), "Worker names must be unique to verify attribution")
        self.report.environment = {"health": self.api.request("/api/health"),
            "tools": self.tools.versions(), "hardware": self.api.request("/api/system/hardware"),
            "workers": self.workers, "policy": DEFAULT_GATES,
            "scope": "Fresh isolated instance; raw-frame independent SDR quality and lossless audio checks"}
        self.report.write()
        self.configure()
        self.api.post("/api/queue/resume")
        return self.report.environment

    def configure(self, **changes):
        settings = self.api.request("/api/settings")
        settings.update(maxConcurrentJobs=1, minFreeDiskBytes=0, cpuThreadLimit=2,
            libraryScanIntervalHours=24, encoderMode="Cpu", hardwareDecode=False,
            dryRunMode=False, replacementQuarantineRetentionDays=0)
        settings.update(changes)
        return self.api.request("/api/settings", "PUT", settings)

    def select_worker(self, worker):
        current_workers = {w["id"]: w for w in self.api.request("/api/workers")}
        if worker:
            current = current_workers.get(worker["id"])
            if not current or not current["online"] or current.get("revokedAt"):
                raise Blocked(f"Required worker {worker['name']} is absent, offline or revoked")
        # Only on the fresh, isolated instance checked above. Never drain the production fleet.
        for known in self.workers:
            current = current_workers.get(known["id"])
            if not current or current.get("revokedAt"):
                continue
            method = "DELETE" if worker and known["id"] == worker["id"] else "POST"
            self.api.request(f"/api/workers/{known['id']}/drain", method)
        if worker:
            require(self.settings["remoteWorkersAvailable"], "Remote worker feature is disabled on test server")
        self.configure(remoteWorkersEnabled=bool(self.workers))

    def create_job(self, name, fixture, *, encoder="libx265", worker=None, strategy="Fixed", gates=None,
                   overrides=None, expected_ineligible=None, enqueue=True):
        codec = CODECS.get(encoder, encoder.split("_")[0])
        case_root = inside(self.root / "data", self.root / "data" / name)
        case_root.mkdir(parents=True, exist_ok=False)
        source = case_root / ("source ' [字幕]" + Path(fixture).suffix)
        shutil.copyfile(fixture, source)
        os.utime(source, (time.time() - 600, time.time() - 600))
        thresholds = gates or DEFAULT_GATES
        body = {"name": self.prefix + name, "path": self.tools.path(case_root), "mediaType": "Film",
            "ruleProfile": "ConservativeHevc", "enabled": True, "minFileSizeBytes": 0,
            "targetVideoCodec": codec, "targetContainer": "mkv", "skipEfficientSources": False,
            "videoAudioCodec": "copy",
            "reencodeSameCodecAboveBytes": 1, "qualityCrf": 18,
            "encoderPreset": "fast" if encoder in ("libx264", "libx265") else None,
            "videoQualityStrategy": strategy, "workPlacement": "WorkerOnly" if worker else "LocalOnly",
            "vmafQualityGateEnabled": True, "minVmafHarmonicMean": thresholds["harmonic"],
            "minVmafMin": thresholds["p5"], "minVmafCatastrophicMin": thresholds["minimum"],
            "clipVmafEnabled": False, "vmafFrameSubsample": 1, "autoEnqueueEnabled": False,
            "autoReplace": False, "requireSizeReduction": True,
            "requireAudioRetained": True, "requireSubtitlesRetained": True}
        body.update(overrides or {})
        library = self.api.post("/api/libraries", body)
        library_id = library["id"]
        self.api.post(f"/api/libraries/{library_id}/scan")
        files = self.api.request(f"/api/media?libraryId={library_id}")
        require(len(files) == 1, f"Scan did not discover exactly one fixture: {files}")
        self.api.post(f"/api/media/{files[0]['id']}/probe")
        candidates = self.api.request(f"/api/candidates?libraryId={library_id}")
        if expected_ineligible:
            require(len(candidates) == 1 and not candidates[0]["eligible"]
                    and expected_ineligible in candidates[0]["reason"], f"Unsupported media was not safely excluded: {candidates}")
            require(sha256(source) == sha256(fixture), "Eligibility refusal changed the source")
            return {"libraryId": library_id, "mediaId": files[0]["id"],
                    "eligibility": candidates[0], "sourceUnchanged": True}
        require(len(candidates) == 1 and candidates[0]["eligible"], f"Fixture ineligible: {candidates}")
        if not enqueue:
            return {"libraryId": library_id, "mediaId": files[0]["id"], "source": source,
                    "sourceSha256": sha256(source), "settings": body,
                    "workerId": worker["id"] if worker else None}
        self.api.post(f"/api/libraries/{library_id}/enqueue")
        jobs = self.api.request(f"/api/jobs?libraryId={library_id}")
        require(len(jobs) == 1, f"Expected one enqueued job, got {jobs}")
        self.job_ids.add(jobs[0]["id"])
        return {"libraryId": library_id, "jobId": jobs[0]["id"], "mediaId": files[0]["id"],
                "source": source, "sourceSha256": sha256(source), "settings": body,
                "workerId": worker["id"] if worker and "id" in worker else None}

    def wait_job(self, case):
        deadline = time.monotonic() + self.timeout
        while time.monotonic() < deadline:
            job = next(j for j in self.api.request(f"/api/jobs?libraryId={case['libraryId']}") if j["id"] == case["jobId"])
            if case.get("workerId"):
                worker_name = next((w["name"] for w in self.workers if w["id"] == case["workerId"]), None)
                observer = self.observers.get(worker_name)
                if observer:
                    try:
                        observer.sample(case["jobId"])
                    except Exception:
                        self.api.post(f"/api/jobs/{case['jobId']}/cancel")
                        raise
            if job["status"] in TERMINAL:
                return job
            if case.get("workerId"):
                worker = next((w for w in self.api.request("/api/workers") if w["id"] == case["workerId"]), None)
                if not worker or not worker["online"] or worker.get("revokedAt"):
                    self.api.post(f"/api/jobs/{case['jobId']}/cancel")
                    raise Blocked(f"Worker for job {case['jobId']} is absent, offline or revoked; cancellation requested")
            time.sleep(.1 if case.get("workerId") else .5)
        self.api.post(f"/api/jobs/{case['jobId']}/cancel")
        raise Blocked(f"Job {case['jobId']} exceeded {self.timeout}s; cancellation requested")

    def output(self, case):
        directory = inside(self.root / "work", self.root / "work" / str(case["mediaId"]))
        files = [p for p in directory.rglob("*") if p.is_file() and p.suffix.lower() in (".mkv", ".mp4", ".m4v", ".mov", ".webm", ".m4a", ".mp3", ".opus", ".flac", ".webp", ".jpg", ".avif")]
        require(len(files) == 1, f"Expected exactly one delivered candidate, found {files}")
        return inside(self.root / "work", files[0])

    def subtitle_mux(self, name, source, encoder="libx265", worker=None):
        fixture = self.root / "fixtures" / (name + ".mp4")
        self.tools.subtitle_fixture(fixture, source)
        return self.video(name, fixture, encoder, worker, check_subtitles=True)

    def subtitle_overlap(self, name, source, encoder="libx265", worker=None, filtered=False):
        fixture = self.root / "fixtures" / (name + ".mkv")
        self.tools.overlapping_subtitle_fixture(fixture, source)
        return self.video(name, fixture, encoder, worker, container="mp4",
            rule_overrides={"keepSubtitleLanguages": "fra"} if filtered else None,
            subtitle_expectations=(["mov_text"], ["fra"], [1]) if filtered
                else (["subrip"] * 3, ["eng", "fra", "jpn"], [0, 1, 2]),
            expected_container="mp4" if filtered else "mkv")

    def alac_copy(self, name, source, encoder="libx265", worker=None, mode="matroska"):
        fixture = self.root / "fixtures" / (name + (".mp4" if mode == "native-mp4" else ".mkv"))
        self.tools.alac_fixture(fixture, source, mixed=mode == "filtered")
        if mode == "remux-noop":
            self.select_worker(worker)
            case = self.create_job(name, fixture, encoder=encoder, worker=worker,
                overrides={"ruleProfile": "RemuxCleanup", "targetVideoCodec": None, "targetContainer": "mp4"},
                expected_ineligible="ALAC")
            self.api.post(f"/api/libraries/{case['libraryId']}/enqueue")
            jobs = self.api.request(f"/api/jobs?libraryId={case['libraryId']}")
            require(not jobs, "Unchanged ALAC remux was queued despite its ineligible reason")
            return {**case, "excludedBeforeQueueing": True}
        return self.video(name, fixture, encoder, worker, container="mp4",
            rule_overrides={"keepAudioLanguages": "eng"} if mode == "filtered" else None,
            audio_expectations=(["flac"], ["eng"], [0]) if mode == "filtered" else (["alac"], ["eng"], [0]),
            expected_container="mkv" if mode == "matroska" else "mp4")

    def video(self, name, fixture, encoder="libx265", worker=None, strategy="Fixed", reject=False, hardware_decode=False, audio_gates=False, check_subtitles=False, container="mkv", rule_overrides=None, subtitle_expectations=None, expected_container=None, audio_expectations=None, check_picture_origin=False, numbered_repeated_fixture=False, check_regular_cadence=False, reference_decoder_timing=False):
        self.select_worker(worker)
        # CPU mode binds every machine to software encoding (#425); a hardware worker needs its own mode.
        self.configure(encoderMode=encoder_mode(encoder), hardwareDecode=hardware_decode)
        gates = {"harmonic": 100, "p5": 100, "minimum": 100} if reject else DEFAULT_GATES
        if (encoder.startswith("h264") or encoder == "libx264") and "ten-bit" in str(fixture):
            return self.create_job(name, fixture, encoder=encoder, worker=worker,
                                   expected_ineligible="limited to 8-bit sources")
        overrides = {"audioLoudnessGateEnabled": True, "maxLoudnessDriftLufs": 1,
                     "audioClippingGateEnabled": True, "maxTruePeakDbtp": 0} if audio_gates else None
        # A floor of 100 is attainable by v1; add measurable compression damage rather than
        # assuming the model can never return its upper bound for a clean tiny fixture.
        overrides = {**(overrides or {}), **({"qualityCrf": 45} if reject else {}),
                     **(rule_overrides or {}), "targetContainer": container}
        case = self.create_job(name, fixture, encoder=encoder, worker=worker, strategy=strategy, gates=gates,
                               overrides=overrides)
        directory = self.report.root / name
        directory.mkdir()
        save(directory / "case.json", {**case, "source": str(case["source"])})
        job = self.wait_job(case)
        save(directory / "job.json", job)
        observer = self.observers.get(worker["name"]) if worker else None
        if observer:
            save(directory / "worker-samples.json", observer.samples.get(case["jobId"], []))
            save(directory / "worker-monitor.json", observer.finish(case["jobId"], completed=job["status"] in ("ReadyToReplace", "Failed")))
        if hardware_decode and not reject:
            require(re.search(r"(?:^| )-hwaccel (qsv|vaapi|cuda|videotoolbox)(?: |$)", job["ffmpegArguments"] or ""),
                    "GPU decode was requested but the delivered encode used software decoding")
        require(sha256(case["source"]) == case["sourceSha256"], "Original changed before replacement")
        if not reject:
            require(job["status"] == "ReadyToReplace" and job["verificationPassed"] is True,
                    f"Output failed application verification: {job['status']}: {job['errorMessage']}")
        require(job["workerName"] == (worker["name"] if worker else None), "Wrong worker executed job")
        if job["videoEncoder"] != encoder:
            raise Blocked(f"Requested coverage for {encoder}, scheduler selected {job['videoEncoder']}; not covered")
        verification = json.loads(job["verificationReportJson"] or "{}")
        if getattr(self, "vmaf_shadow", False):
            save(directory / "shadow-check.json", validate_shadow_report(verification))
        if worker:
            location = "Worker" if self.strict_worker_verification else "Server"
            require(verification.get("context", {}).get("verificationLocation") == location,
                    f"Expected {location} verification for the worker encode")
        if reject:
            require(job["status"] == "Failed" and job["verificationPassed"] is False,
                    f"Expected a recorded VMAF rejection, got {job['status']}, verificationPassed={job['verificationPassed']}: {job['errorMessage']}")
            checks = verification.get("checks", [])
            require(any(c["outcome"] in (1, "Failed") and "vmaf" in (c["name"] + c["detail"]).lower() for c in checks),
                    f"Candidate failed for a different reason: {checks}")
            require(not any(r["jobId"] == case["jobId"] for r in self.api.request("/api/replacements")),
                    "Rejected candidate acquired replacement history")
            if hardware_decode:
                require(verification.get("context", {}).get("decodeRetry"),
                        "Software-decode retry was not verified; fallback coverage is missing")
            return {"jobId": case["jobId"], "expectedRejection": True, "originalUnchanged": True,
                    "decodeRetry": verification.get("context", {}).get("decodeRetry")}
        candidate = self.output(case)
        if expected_container:
            require(candidate.suffix.lower() == "." + expected_container, "Unexpected planned output container")
        require(candidate.stat().st_size < case["source"].stat().st_size, "No size saving")
        expected_codec = CODECS.get(encoder, encoder.split("_")[0])
        streams = self.tools.probe(candidate)["streams"]
        require(next(s["codec_name"] for s in streams if s["codec_type"] == "video") == expected_codec,
                "Delivered codec differs from requested codec")
        source_bytes, candidate_bytes = case["source"].stat().st_size, candidate.stat().st_size
        scores = self.tools.measure(case["source"], candidate, directory,
            kept_subtitle_indexes=subtitle_expectations[2] if subtitle_expectations else None,
            kept_audio_indexes=audio_expectations[2] if audio_expectations else None,
            numbered_repeated_fixture=numbered_repeated_fixture, reference_decoder_timing=reference_decoder_timing)
        require(not quality_failures(scores, gates), f"Independent quality gate failed: {scores}")
        compare_report(verification, scores)
        if audio_gates:
            before, after = self.tools.loudness(case["source"]), self.tools.loudness(candidate)
            require(abs(before["lufs"] - after["lufs"]) <= 1, "Worker output loudness drift exceeds 1 LUFS")
            require(after["truePeak"] <= 0, "Worker output introduced clipping")
        if audio_expectations:
            codecs, languages, _ = audio_expectations
            audio = [stream for stream in streams if stream["codec_type"] == "audio"]
            require([stream["codec_name"] for stream in audio] == codecs, "Copied audio codec changed")
            require([stream.get("tags", {}).get("language") for stream in audio] == languages,
                    "Copied audio language or order changed")
        if check_picture_origin:
            self.tools.check_av_start_offset(case["source"], candidate, directory, decoder_timing=reference_decoder_timing)
        if check_regular_cadence:
            self.tools.check_regular_stored_cadence(candidate)
        if check_subtitles or subtitle_expectations:
            codecs, languages, source_indexes = subtitle_expectations or (["ass", "ass"], ["eng", "fra"], [0, 1])
            subtitles = [stream for stream in streams if stream["codec_type"] == "subtitle"]
            require([stream["codec_name"] for stream in subtitles] == codecs,
                    "Subtitle output codecs differ from the preserving plan")
            require([stream.get("tags", {}).get("language") for stream in subtitles] == languages,
                    "Subtitle language or order changed")
            for index, source_index in enumerate(source_indexes):
                before = self.tools.subtitle_cues(case["source"], source_index, picture_origin=check_picture_origin,
                    generate_pts=check_picture_origin and not reference_decoder_timing)
                after = self.tools.subtitle_cues(candidate, index, picture_origin=check_picture_origin)
                require(bool(before) and before == after, f"Subtitle {index} text or timing changed")
                (directory / f"subtitle-{index}.srt").write_text(after, encoding="utf-8")
        self.replace_restore(case, candidate)
        return {"jobId": case["jobId"], "workerId": worker["id"] if worker else None,
                "encoder": encoder, "strategy": strategy, "scores": scores, "restoredOriginal": True,
                "sourceBytes": source_bytes, "candidateBytes": candidate_bytes,
                "savingPercent": 100 * (1 - candidate_bytes / source_bytes)}

    def numbered_picture_quality_control(self, fixture):
        directory = self.report.root / "numbered-picture-quality-control"
        directory.mkdir(parents=True, exist_ok=True)
        candidate = directory / "damaged.mp4"
        original_hash = sha256(fixture)
        probe = self.tools.probe(fixture)
        first = self.tools.first_av_timestamps(fixture, generate_pts=True)["video"]
        offset = max(0, float(probe["format"]["start_time"]) - first)
        # The ordinary cadence filter discards picture 4 at the repeated time. Damage
        # only its body: identity markers must survive and sequential quality must see it.
        self.tools.encode(["-fflags", "+genpts", "-itsoffset", str(offset), "-i", self.tools.path(fixture),
            "-map", "0:V:0", "-map", "0:a:0", "-map", "0:s:0",
            "-vf", "drawbox=y=48:h=132:color=black:t=fill:enable='eq(n,4)'",
            "-c:v", "libx264", "-crf", "0", "-preset", "fast", "-fps_mode", "passthrough",
            "-enc_time_base:v:0", "demux", "-c:a", "alac", "-c:s", "mov_text", self.tools.path(candidate)])
        scores = self.tools.measure(fixture, candidate, directory, numbered_repeated_fixture=True)
        frames = json.loads((directory / "vmaf.json").read_text())["frames"]
        damaged_score = frames[4]["metrics"]["vmaf"]
        require(damaged_score < 75, "Quality oracle omitted the damaged repeated-time picture")
        require(sha256(fixture) == original_hash, "Negative quality control changed its source")
        return {"damagedPictureIndex": 4, "damagedPictureVmaf": damaged_score,
                "numberedPictures": scores["frames"], "originalUnchanged": True}

    def replace_restore(self, case, candidate):
        candidate_hash = sha256(candidate)
        self.api.post(f"/api/jobs/{case['jobId']}/replace")
        # Retrying a successful request must not create a second filesystem operation.
        self.api.post(f"/api/jobs/{case['jobId']}/replace")
        replacements = [r for r in self.api.request("/api/replacements") if r["jobId"] == case["jobId"]]
        require(len(replacements) == 1, "Repeated replace created duplicate history")
        replacement = replacements[0]
        quarantine = self.tools.host_path(replacement["quarantinePath"], within=self.root)
        final = self.tools.host_path(replacement["finalPath"], within=self.root)
        require(sha256(quarantine) == case["sourceSha256"], "Quarantine original hash mismatch")
        require(sha256(final) == candidate_hash, "Installed candidate hash mismatch")
        self.api.post(f"/api/replacements/{replacement['id']}/rollback")
        require(sha256(case["source"]) == case["sourceSha256"], "Rollback did not restore original bytes")

    def cancel(self, fixture):
        self.select_worker(None)
        self.api.post("/api/queue/pause")
        try:
            case = self.create_job("cancel", fixture)
            self.api.post(f"/api/jobs/{case['jobId']}/cancel")
            job = self.wait_job(case)
            require(job["status"] == "Cancelled", "Queued cancellation did not reach Cancelled")
            require(sha256(case["source"]) == case["sourceSha256"], "Cancelled job changed source")
            return {"jobId": case["jobId"], "originalUnchanged": True}
        finally:
            self.api.post("/api/queue/resume")


    def soundtrack(self, codec="aac", worker=None, *, filtered=False, reject=False, copied=False, long=False, short=False, adaptive=False,
                   surround=None, lossy=False, titled_mp4=False, overs=False, statistics=False, mono=False,
                   timing=None, attached_font=False):
        """surround: None for stereo sources; True for a 5.1 main track downmixed to stereo; False for that
        track kept surround, which no soundtrack gate can assess, so the gate must block replacement."""
        self.select_worker(worker)
        encoder = worker["videoEncoders"][0] if worker else "libx264"
        self.configure(encoderMode=encoder_mode(encoder), hardwareDecode=False)
        name = (f"worker-{worker['id']}" if worker else "local") + "-soundtrack-" + codec
        name += "-filtered" if filtered else "-rejected" if reject else "-copied" if copied else "-passed"
        name += "-long" if long else "-short-mp4" if short else ""
        name += "-adaptive" if adaptive else ""
        name += "-" + timing if timing else ""
        name += "-font" if attached_font else ""
        name += "" if surround is None else "-surround-downmixed" if surround else "-surround-kept"
        name += "-lossy-aac" if lossy else "-titled-mp4" if titled_mp4 else "-decoded-overs" if overs else ""
        name += "-mkvpropedit-statistics" if statistics else ""
        name += "-mono-downmixed" if mono else ""
        # Adaptive selection needs more than one sample window per track.
        seconds = 120 if long else 12 if short else 40 if adaptive or lossy else 8
        if timing == "flac-statistics":
            seconds = 8.1
        audio_seconds = 385024 / 48000 if timing == "flac-statistics" else seconds - 0.5 if short else seconds
        commentary_seconds = seconds - 2.5 if long else audio_seconds
        fixture = self.root / "fixtures" / (name + ".mkv")
        main = (f"anoisesrc=color=pink:amplitude=0.1:duration={audio_seconds}:sample_rate=48000:seed=42" if surround is None else
                # Six distinct channels, so a dropped or misrouted channel changes the downmix.
                "aevalsrc=exprs=" + "|".join(f"0.08*sin({2 * math.pi * f}*t)" for f in (220, 330, 440, 150, 550, 660))
                + f":channel_layout=5.1:sample_rate=48000:duration={audio_seconds}")
        # Matroska PCM stores no channel layout, so a surround fixture uses FLAC, which carries 5.1 the way
        # real AC-3/E-AC-3/AAC tracks do; an unknown layout is refused rather than downmixed by guesswork.
        if overs:
            signal = "0.98*sgn(sin(2*PI*997*t))"
            main = f"aevalsrc=exprs={signal}|{signal}:channel_layout=stereo:sample_rate=48000:duration={audio_seconds}"
        channels = soundtrack_source_audio(lossy=lossy, overs=overs, surround=surround, mono=mono)
        timing_tags = []
        if timing == "flac-statistics":
            channels = ["-c:a", "flac", "-frame_size", "4096", "-ac", "2"]
            timing_tags = ["-write_crc32", "0"]
            for track in range(2):
                timing_tags += [f"-metadata:s:a:{track}", "DURATION-eng=00:00:07.936000000",
                               f"-metadata:s:a:{track}", "_STATISTICS_WRITING_APP-eng=mkvpropedit generated-regression"]
        elif timing == "opus-preroll":
            channels = ["-c:a", "libopus", "-ac", "2"]
        # Offset timestamps rather than inserting silence: the first decoded sample must be late.
        audio_offset = ["-itsoffset", "0.022"] if timing == "late-audio" else []
        attachment = []
        if attached_font:
            # Generated attachment payload: probing must never dump this entire 2 MiB font stream.
            font = self.root / "fixtures" / (name + ".ttf")
            font.write_bytes(b"\x00\x01\x00\x00" + bytes(2 * 1024 * 1024 - 4))
            attachment = ["-attach", self.tools.path(font), "-metadata:s:t:0", "mimetype=application/x-truetype-font",
                          "-metadata:s:t:0", "filename=regression.ttf"]
        # The edited fixture gets a name the container has never seen: on a shared folder (Colima's virtiofs)
        # a file the container created goes missing there for about a second once the host replaces it.
        encoded = fixture.with_suffix(".encoded.mkv") if timing == "flac-statistics" else fixture
        self.tools.encode(["-f", "lavfi", "-i", f"testsrc2=size=320x180:rate=10:duration={seconds}",
            *audio_offset, "-f", "lavfi", "-i", main,
            *audio_offset, "-f", "lavfi", "-i", f"sine=frequency=700:sample_rate=48000:duration={commentary_seconds}",
            "-map", "0:v:0", "-map", "1:a:0", "-map", "2:a:0", "-c:v", "libx264", *channels,
            "-metadata:s:a:0", "language=eng", "-metadata:s:a:0", "title=" if short else "title=Main",
            "-metadata:s:a:1", "language=fra", "-metadata:s:a:1", "title=" if short else "title=Commentary",
            *(mkvpropedit_metadata(seconds, 2) if statistics else []), *timing_tags, *attachment, self.tools.path(encoded)])
        if timing == "flac-statistics":
            # Simulate mkvpropedit's statistics without adding MKVToolNix to the runtime image.
            # Rename only the EBML TagName for FFmpeg's plain DURATION, without changing element sizes.
            data = encoded.read_bytes()
            # A suffixed tag is stored as DURATION + TagLanguage, while a plain tag's value follows
            # its name immediately. Keep the language-tagged statistics intact.
            marker = b"\x45\xa3\x88DURATION\x44\x87"
            require(data.count(marker) == 3, "Generated FLAC fixture has unexpected duration tags")
            fixture.write_bytes(data.replace(marker, b"\x45\xa3\x88IGNORED_\x44\x87"))
            encoded.unlink()
        if attached_font:
            probe = self.tools.probe(fixture)
            require(len(json.dumps(probe)) < 16384, "Metadata probe dumped the font attachment")
            fonts = [s for s in probe["streams"] if s["codec_type"] == "attachment"]
            require(len(fonts) == 1 and fonts[0]["extradata_size"] == 2 * 1024 * 1024,
                    "Generated font attachment is absent or has the wrong size")
        if timing == "opus-preroll":
            probe = self.tools.probe(fixture)
            audio = [stream for stream in probe["streams"] if stream["codec_type"] == "audio"]
            require(all(float(track["start_time"]) < 0 for track in audio), "Opus fixture lost its negative start")
        source_probe = self.tools.probe(fixture)
        source_tracks = [stream for stream in source_probe["streams"] if stream["codec_type"] == "audio"]
        if timing == "late-audio":
            video = next(stream for stream in source_probe["streams"] if stream["codec_type"] == "video")
            require(abs(float(video["start_time"])) < .001, "Late-audio fixture lost its zero picture origin")
            require(len(source_tracks) == 2 and all(.021 <= float(track["start_time"]) <= .023 for track in source_tracks),
                    "Late-audio fixture must start both audio tracks about 22 ms after the picture")
        if mono:
            require(source_tracks[0]["channels"] == 1, "Mono fixture is not mono")
        save(self.report.root / name / "source-probe.json", source_probe)
        if lossy:
            require(len(source_tracks) == 2 and all(t["codec_name"] == "aac" for t in source_tracks), "Source is not lossy AAC")
        if titled_mp4:
            require([t.get("tags", {}).get("title") for t in source_tracks] == ["Main", "Commentary"], "Source lacks track titles")
        if statistics:
            require("Lavf" in source_probe["format"].get("tags", {}).get("ENCODER", ""), "Source was not muxed by FFmpeg")
            for track in source_tracks:
                tags = {key.upper(): value for key, value in track.get("tags", {}).items()}
                require("DURATION" not in tags and tags.get("DURATION-ENG")
                        and tags.get("_STATISTICS_WRITING_APP-ENG") == "mkvpropedit", "Mkvpropedit-style statistics were not preserved")
        peak = decoded_peak(self.tools, fixture) if overs else None
        if overs:
            require(.97 < peak <= 1, "Overs fixture source must peak near .98 without exceeding full scale")
        # Limits 1 and 0 are deterministic acceptance controls, not calibrated listening presets.
        limit = 0 if reject else 1
        case = self.create_job(name, fixture, encoder=encoder, worker=worker, overrides={
            "targetVideoCodec": None, "targetContainer": "mp4" if short or titled_mp4 else "mkv", "videoAudioCodec": "copy" if copied else codec,
            "videoAudioBitrateKbps": 128, "vmafQualityGateEnabled": False, "requireSizeReduction": False,
            "soundtrackQualityGateEnabled": True, "maximumSoundtrackQualityDistance": limit,
            "keepAudioLanguages": "fra" if filtered else None, "adaptiveSoundtrackQuality": adaptive,
            "downmixToStereo": bool(surround) or mono})
        job = self.wait_job(case)
        save(self.report.root / name / "job.json", job)
        verification = json.loads(job["verificationReportJson"] or "{}")
        require(job["workerName"] == (worker["name"] if worker else None), "Soundtrack ran on the wrong host")
        require(sha256(case["source"]) == case["sourceSha256"], "Assessment changed the source")
        blocked = reject or surround is False
        require(job["status"] == ("Failed" if blocked else "ReadyToReplace"), f"Unexpected soundtrack job verdict: {job['errorMessage']}")
        if surround is False:
            reason = (verification.get("soundtrackQuality") or {}).get("unavailableReason") or ""
            require("surround" in reason, f"Kept surround was not refused as unassessable: {reason}")
            require(not any(r["jobId"] == case["jobId"] for r in self.api.request("/api/replacements")), "Unassessed surround replaced media")
            return {"originalUnchanged": True, "gateBlocked": True}
        if copied:
            require(not verification.get("soundtrackQuality"), "Copied audio launched perceptual assessment")
        else:
            location = "Worker" if worker and self.strict_worker_verification else "Server"
            validate_soundtrack_report(verification.get("soundtrackQuality"), [1] if filtered else [0, 1], location, limit, passes=not reject,
                                       downmixed=(0,) if surround or mono else ())
        if timing:
            for track in verification["soundtrackQuality"]["tracks"]:
                assessment = track["report"]["evidence"]["assessment"]
                first = assessment["windows"][0]
                require(first["distances"]["frames"] == round(first["window"]["durationSeconds"] * 48000),
                        "Timing regression did not decode an exact first window")
                if timing == "flac-statistics":
                    require(abs(assessment["reference"]["durationSeconds"] - 385024 / 48000) < 1e-8,
                            "FLAC duration did not use its exact sample count")
        if adaptive:
            search = verification.get("soundtrackSearch") or {}
            require(search.get("unavailable") is None, f"Soundtrack selection did not run: {search.get('unavailable')}")
            retained = [1] if filtered else [0, 1]
            require([t["track"]["sourceAudioIndex"] for t in search["tracks"]] == retained, "Searched tracks differ from the retained tracks")
            for output, track in enumerate(search["tracks"]):
                decision = track["result"]["decision"]
                require(track["track"]["outputIndex"] == output, "Soundtrack search lost the output order")
                require(track["result"]["probes"], "Soundtrack search measured nothing")
                # Limit 1 accepts every probe, so selection must compress; limit 0 accepts none and falls back.
                require(decision["fellBack"] == reject, f"Unexpected soundtrack search outcome: {decision['reason']}")
                require(decision["selectedValue"] < 128 if not reject else decision["selectedValue"] == 128,
                        "Soundtrack search chose an unexpected bitrate")
                require(f"-b:a:{output} {decision['selectedValue']}k" in job["ffmpegArguments"], "Full encode ignored the selected soundtrack bitrate")
            if long:
                for track in verification["soundtrackQuality"]["tracks"]:
                    assessment = track["report"]["evidence"]["assessment"]
                    require(len(assessment["windows"]) == 3, "Long soundtrack did not sample beginning, middle and end")
                    require(abs(sum(w["window"]["durationSeconds"] for w in assessment["windows"]) - 90) < 1e-6,
                            "Long soundtrack exceeds the assigned 90-second budget")
        if reject:
            require(not any(r["jobId"] == case["jobId"] for r in self.api.request("/api/replacements")), "Failed gate replaced media")
            return {"originalUnchanged": True, "gateBlocked": True}
        candidate = self.output(case)
        probe = self.tools.probe(candidate)
        if titled_mp4:
            require(candidate.suffix == ".mp4", "Titled track regression did not produce MP4")
        tracks = [stream for stream in probe["streams"] if stream["codec_type"] == "audio"]
        if mono:
            require(tracks[0]["channels"] == 2, "Mono soundtrack was not downmixed to stereo")
        if titled_mp4:
            require(all(not t.get("tags", {}).get("title") for t in tracks), "MP4 unexpectedly retained track titles")
        if overs:
            candidate_peak = decoded_peak(self.tools, candidate)
            require(1 < candidate_peak <= 4, "Lossy encode did not decode above full scale")
            save(self.report.root / name / "decoded-peak.json", {"sourcePeak": peak, "candidatePeak": candidate_peak})
        require([track.get("tags", {}).get("language") for track in tracks] == (["fra"] if filtered else ["eng", "fra"]),
                "Retained soundtrack language changed")
        self.tools.run(self.tools.ffmpeg, ["-v", "error", "-xerror", "-i", self.tools.path(candidate), "-f", "null", "-"])
        self.replace_restore(case, candidate)
        return {"originalUnchanged": True, "restoredOriginal": True, "tracks": len(tracks), "copied": copied,
                "sourceDecodedPeak": peak, "sourceLossyAac": lossy, "titledMp4": titled_mp4}

    def house_clip(self, entry, corpus_root, worker=None):
        from .house_corpus import assert_outcome, validate_expected
        self.select_worker(worker)
        fixture = inside(corpus_root, Path(corpus_root) / entry["path"])
        require(sha256(fixture) == entry["sha256"], "House clip checksum mismatch")
        expected = validate_expected(entry["expected"])
        name = (f"worker-{worker['id']}-" if worker else "local-") + entry["id"]
        # Real library clips are often 10-bit HEVC/AV1, which the H.264 compatibility profile refuses.
        encoder = worker["videoEncoders"][0] if worker else "libx265"
        if encoder not in MODES:
            raise Blocked("No house corpus scenario for the proved worker encoder")
        # CPU mode binds every machine to software encoding (#425); a hardware worker needs its own mode.
        self.configure(encoderMode=MODES[encoder] if worker else "Cpu", hardwareDecode=False)
        case = self.create_job(name, fixture, encoder=encoder, worker=worker, overrides={
            "targetVideoCodec": CODECS.get(encoder, encoder.split("_")[0]), "targetContainer": entry.get("targetContainer", "mkv"),
            "videoAudioCodec": "aac", "videoAudioBitrateKbps": 128,
            "soundtrackQualityGateEnabled": True, "maximumSoundtrackQualityDistance": .01,
            "downmixToStereo": True, "adaptiveSoundtrackQuality": True,
            "vmafQualityGateEnabled": False, "requireSizeReduction": False})
        job = self.wait_job(case)
        save(self.report.root / name / "job.json", job)
        verification = json.loads(job.get("verificationReportJson") or "{}")
        require(job.get("workerName") == (worker["name"] if worker else None), "House clip ran on the wrong host")
        require(sha256(case["source"]) == case["sourceSha256"], "House assessment changed the original")
        assert_outcome(expected, job["status"], job.get("errorMessage"), verification)
        require(not any(r["jobId"] == case["jobId"] for r in self.api.request("/api/replacements")),
                "House clip was replaced before explicit acceptance")
        if expected["outcome"] == "blocked":
            return {"expected": expected, "originalUnchanged": True, "gateBlocked": True}
        probe = self.tools.probe(fixture)
        audio = [s for s in probe["streams"] if s["codec_type"] == "audio"]
        location = "Worker" if worker and self.strict_worker_verification else "Server"
        validate_soundtrack_report(verification.get("soundtrackQuality"), list(range(len(audio))), location, .01,
            downmixed=tuple(i for i, stream in enumerate(audio) if stream.get("channels") != 2))
        candidate = self.output(case)
        self.tools.run(self.tools.ffmpeg, ["-v", "error", "-xerror", "-i", self.tools.path(candidate), "-f", "null", "-"])
        self.replace_restore(case, candidate)
        return {"expected": expected, "originalUnchanged": True, "restoredOriginal": True}

    def audio(self, codec="aac", worker=None, *, artwork=False, downmix=False, adaptive=False, reject=False):
        self.select_worker(worker)
        name = f"worker-{worker['id']}-audio-{codec}" if worker else f"audio-{codec}"
        if adaptive: name += "-quality-first-reject" if reject else "-quality-first"
        if artwork: name += "-artwork"
        if downmix: name += "-downmix"
        fixture = self.root / "fixtures" / f"{name}.flac"
        inputs = ["-f", "lavfi", "-i", "anoisesrc=color=pink:amplitude=0.1:duration=45:sample_rate=48000:seed=42"]
        cover = []
        if artwork:
            image = self.root / "fixtures" / "audio-cover.jpg"
            self.tools.encode(["-f", "lavfi", "-i", "testsrc2=size=128x128:rate=1", "-frames:v", "1", self.tools.path(image)])
            inputs += ["-i", self.tools.path(image)]
            cover = ["-map", "0:a", "-map", "1:v", "-c:v", "copy", "-disposition:v", "attached_pic"]
        self.tools.encode(inputs + cover + ["-ac", "6" if downmix else "2", "-c:a", "flac",
            "-metadata", "artist=Optimisarr acceptance", "-metadata", "title=Audio fixture", self.tools.path(fixture)])
        case = self.create_job(name, fixture, worker=worker, overrides={"mediaType": "Music", "audioTargetCodec": codec,
            "downmixToStereo": downmix,
            "audioBitrateKbps": 128, "vmafQualityGateEnabled": False, "audioLoudnessGateEnabled": True,
            "maxLoudnessDriftLufs": 1, "audioClippingGateEnabled": True, "maxTruePeakDbtp": 0,
            "adaptiveAudioQuality": adaptive, "audioQualityGateEnabled": adaptive,
            "audioQualityReportingEnabled": adaptive, "maximumAudioQualityDistance": 0 if reject else 1 if adaptive else None})
        job = self.wait_job(case)
        save(self.report.root / name / "job.json", job)
        if adaptive:
            require(sha256(case["source"]) == case["sourceSha256"], "Audio search changed the original")
            verification = json.loads(job["verificationReportJson"] or "{}")
            decision = validate_search(verification.get("perceptualSearch"), "Audio", case["sourceSha256"], 128)
            if reject:
                require(job["status"] == "Failed" and decision["fellBack"], "Zero-distance lossy audio was not rejected")
                require(verification["audioQuality"]["gatePassed"] is False, "Final audio gate did not independently reject")
                require(not any(r["jobId"] == case["jobId"] for r in self.api.request("/api/replacements")), "Rejected audio acquired replacement history")
                return {"originalUnchanged": True, "gateBlocked": True, "search": verification["perceptualSearch"]}
            require(not decision["fellBack"] and decision["selectedValue"] < 128, "Audio search did not select a measured smaller setting")
            require(f"-b:a {decision['selectedValue']}k " in job["ffmpegArguments"], "Full audio encode ignored the selection")
        require(job["status"] == "ReadyToReplace", f"Audio failed: {job['errorMessage']}")
        candidate = self.output(case)
        before, after = self.tools.loudness(case["source"]), self.tools.loudness(candidate)
        require(abs(before["lufs"] - after["lufs"]) <= 1, "Audio loudness drift exceeds 1 LUFS")
        require(after["truePeak"] <= 0, "Audio re-encode introduced clipping")
        probe = self.tools.probe(candidate)
        audio = [stream for stream in probe["streams"] if stream["codec_type"] == "audio"]
        require(len(audio) == 1 and audio[0]["codec_name"] == codec, "Wrong audio encoder output")
        require(audio[0]["channels"] == 2, "Unexpected channel layout")
        tags = {**probe["format"].get("tags", {}), **audio[0].get("tags", {})}
        tags = {key.lower(): value for key, value in tags.items()}
        require(tags.get("artist") == "Optimisarr acceptance" and tags.get("title") == "Audio fixture", "Lost audio metadata")
        if artwork:
            require(any(stream.get("disposition", {}).get("attached_pic") == 1 for stream in probe["streams"]), "Lost embedded cover art")
        if codec == "aac":
            layout, items = audio_tags.mp4_tags(candidate)
            require(layout == "itunes", f"The M4A's tags are not iTunes atoms: {layout}")
            require(any(key == "----:com.optimisarr:optimisarr" for key, _ in items), "The M4A has no marker item")
        # An M4A's tags are written into it after the encode, on the server (#593), so AAC stays here.
        on_worker = worker is not None and codec != "aac"
        require(job["workerName"] == (worker["name"] if on_worker else None), "Audio ran on the wrong host")
        verification = json.loads(job["verificationReportJson"] or "{}")
        if on_worker and getattr(self, "strict_worker_verification", False):
            require(verification.get("context", {}).get("verificationLocation") == "Worker", "Audio verification fell back to the server")
        self.tools.run(self.tools.ffmpeg, ["-v", "error", "-xerror", "-i", self.tools.path(candidate), "-f", "null", "-"])
        save(self.report.root / name / "independent-audio.json", {"source": before, "candidate": after, "probe": probe})
        self.replace_restore(case, candidate)
        return {"original": before, "encoded": after, "restoredOriginal": True}

    def video_itunes(self, extension=".mp4"):
        """An iTunes-tagged MP4 or MOV re-encoded into MP4 keeps its tags and cover art exactly, as its
        own atoms (#598)."""
        name = f"video-itunes-{extension.lstrip('.')}"
        fixtures = self.root / "fixtures"
        cover = fixtures / "video-cover.jpg"
        if not cover.exists():
            self.tools.encode(["-f", "lavfi", "-i", "testsrc2=size=128x128:rate=1", "-frames:v", "1", self.tools.path(cover)])
        fixture = fixtures / f"{name}{extension}"
        # Written by FFmpeg's MP4 muxer even for .mov, so there is an iTunes list to fill without FFmpeg.
        self.tools.encode(["-f", "lavfi", "-i", "testsrc2=size=640x360:rate=25:duration=8",
            "-f", "lavfi", "-i", "sine=frequency=440:duration=8:sample_rate=48000", "-map", "0:v", "-map", "1:a",
            "-c:v", "libx264", "-crf", "12", "-preset", "veryfast", "-c:a", "aac", "-b:a", "128k", "-f", "mp4", self.tools.path(fixture)])
        audio_tags.write_mp4_items(fixture, [
            audio_tags.mp4_text("©nam", "Video fixture é"), audio_tags.mp4_text("©day", "2024-05-01T00:00:00Z"),
            audio_tags.mp4_text("desc", "Short description"), audio_tags.mp4_text("ldes", "A longer description"),
            audio_tags.mp4_text("tvsh", "Fixture Show"), audio_tags.mp4_data_item("tvsn", 21, bytes([0, 0, 0, 2])),
            audio_tags.mp4_data_item("tves", 21, bytes([0, 0, 0, 5])), audio_tags.mp4_text("tven", "S02E05"),
            audio_tags.mp4_data_item("stik", 21, bytes([10])), audio_tags.mp4_data_item("hdvd", 21, bytes([0])),
            audio_tags.mp4_text("©too", "HandBrake 1.7.3"),
            audio_tags.mp4_freeform("com.apple.iTunes", "iTunEXTC", "mpaa|PG-13|300|"),
            audio_tags.mp4_data_item("covr", 13, cover.read_bytes())])
        source_layout, source_items = audio_tags.mp4_tags(fixture)
        require(source_layout == "itunes", "The fixture was not written as iTunes atoms")
        # A kept container keeps an MP4 as MP4 and turns a MOV into MP4, which can hold every target codec.
        case = self.create_job(name, fixture, overrides={"targetContainer": "source"})
        job = self.wait_job(case)
        save(self.report.root / name / "job.json", job)
        require(job["status"] == "ReadyToReplace", f"Tagged video re-encode failed: {job['errorMessage']}")
        require("use_metadata_tags" not in job["ffmpegArguments"], "The encode asked FFmpeg for QuickTime keys")
        checks = {check["name"]: check for check in json.loads(job["verificationReportJson"])["checks"]}
        for check in ("Movie tags", "Embedded artwork"):
            require(checks.get(check, {}).get("outcome") == "Passed", f"No passing {check} check: {checks.get(check)}")
        candidate = self.output(case)
        require(candidate.suffix.lower() == ".mp4", f"The candidate is {candidate.suffix}, not .mp4")
        # Independently of the server and of ffprobe, which reads FFmpeg's rewritten tags as readily.
        layout, items = audio_tags.mp4_tags(candidate)
        save(self.report.root / name / "tags.json", {"layout": layout, "keys": [key for key, _ in items]})
        require(layout == "itunes", f"The video's tags are {layout}, not iTunes atoms")
        regenerated = {"©too", "----:com.optimisarr:optimisarr"}
        kept = sorted((key, values) for key, values in items if key not in regenerated)
        expected = sorted((key, values) for key, values in source_items if key not in regenerated)
        require(kept == expected, f"The iTunes items changed: {sorted(set(kept) ^ set(expected))}")
        marker = next((values[0][1].decode() for key, values in items if key == "----:com.optimisarr:optimisarr"), None)
        require(marker, "The video has no Optimisarr marker item")
        probe = self.tools.probe(candidate)
        require(probe["format"].get("tags", {}).get("optimisarr") == marker, "ffprobe does not read the marker")
        pictures = [s for s in probe["streams"] if s.get("disposition", {}).get("attached_pic") == 1]
        require(len(pictures) == 1, f"Expected one cover picture, found {len(pictures)}")
        self.tools.run(self.tools.ffmpeg, ["-v", "error", "-xerror", "-i", self.tools.path(candidate), "-f", "null", "-"])
        self.replace_restore(case, candidate)
        return {"keptItems": len(kept), "restoredOriginal": True}

    # Tags a FLAC or an iTunes-tagged ALAC file carries, and what an M4A must hold for each (#593).
    ITUNES_FLAC_TAGS = [("TITLE", "iTunes fixture"), ("ARTIST", "Optimisarr acceptance"), ("ALBUMARTIST", "Fixture Album Artist"),
        ("ALBUM", "Fixtures é"), ("DATE", "2021"), ("TRACKNUMBER", "03"), ("TRACKTOTAL", "12"), ("DISCNUMBER", "1"),
        ("DISCTOTAL", "2"), ("GENRE", "Ambient"), ("COMPOSER", "Fixture Composer"), ("ALBUMARTISTSORT", "Album Artist, Fixture"),
        ("MUSICBRAINZ_ALBUMID", "b0b0b0b0-0000-4000-8000-000000000001"), ("MUSICBRAINZ_TRACKID", "b0b0b0b0-0000-4000-8000-000000000002"),
        ("REPLAYGAIN_TRACK_GAIN", "-6.50 dB"), ("BPM", "120"), ("LANGUAGE", "eng"), ("ACCEPTANCE:NOTE", "colon kept")]
    ITUNES_FLAC_ITEMS = {"©nam": "iTunes fixture", "©ART": "Optimisarr acceptance", "aART": "Fixture Album Artist",
        "©alb": "Fixtures é", "©day": "2021", "©gen": "Ambient", "©wrt": "Fixture Composer", "soaa": "Album Artist, Fixture",
        "----:com.apple.iTunes:MusicBrainz Album Id": "b0b0b0b0-0000-4000-8000-000000000001",
        "----:com.apple.iTunes:MusicBrainz Track Id": "b0b0b0b0-0000-4000-8000-000000000002",
        "----:com.apple.iTunes:REPLAYGAIN_TRACK_GAIN": "-6.50 dB", "----:com.apple.iTunes:BPM": "120",
        # Every M4A's audio track says "und", which ffprobe shows as the file's language too.
        "----:com.apple.iTunes:LANGUAGE": "eng", "----:com.apple.iTunes:ACCEPTANCE:NOTE": "colon kept"}
    # An MP3's language frame, and a track "number" the trkn atom cannot hold, which stays text.
    ITUNES_MP3_ITEMS = {"©nam": "iTunes fixture", "©ART": "Optimisarr acceptance",
        "----:com.apple.iTunes:LANGUAGE": "eng", "----:com.apple.iTunes:track": "A1"}

    def audio_itunes(self, source="flac"):
        """A tagged music file converted to AAC keeps its tags as iTunes atoms, with its cover art."""
        name = f"audio-aac-itunes-{source}"
        fixtures = self.root / "fixtures"
        cover = fixtures / "audio-cover.jpg"
        if not cover.exists():
            self.tools.encode(["-f", "lavfi", "-i", "testsrc2=size=128x128:rate=1", "-frames:v", "1", self.tools.path(cover)])
        noise = ["-f", "lavfi", "-i", "anoisesrc=color=pink:amplitude=0.1:duration=45:sample_rate=48000:seed=42"]
        if source == "flac":
            fixture = fixtures / f"{name}.flac"
            self.tools.encode(noise + ["-i", self.tools.path(cover), "-map", "0:a", "-map", "1:v", "-c:v", "copy",
                "-disposition:v", "attached_pic", "-ac", "2", "-c:a", "flac", self.tools.path(fixture)])
            audio_tags.write_flac(fixture, self.ITUNES_FLAC_TAGS)
        elif source == "mp3":
            # A lossy source must be re-encoded on purpose, and clear the music size floor at 320 kb/s.
            fixture = fixtures / f"{name}.mp3"
            self.tools.encode(["-f", "lavfi", "-i", "anoisesrc=color=pink:amplitude=0.1:duration=120:sample_rate=48000:seed=42",
                "-ac", "2", "-c:a", "libmp3lame", "-b:a", "320k", self.tools.path(fixture)])
            audio_tags.write_id3(fixture, [audio_tags.id3_text("TIT2", "iTunes fixture"),
                audio_tags.id3_text("TPE1", "Optimisarr acceptance"), audio_tags.id3_text("TLAN", "eng"),
                audio_tags.id3_text("TRCK", "A1")])
        elif source == "alac":
            fixture = fixtures / f"{name}.m4a"
            self.tools.encode(noise + ["-ac", "2", "-c:a", "alac", self.tools.path(fixture)])
            # iTunes' own items, written without FFmpeg: a numbered genre and a tempo FFmpeg cannot
            # write, its gapless figures and Sound Check, MusicBrainz identifiers and the cover.
            audio_tags.write_mp4_items(fixture, [
                audio_tags.mp4_text("©nam", "iTunes fixture"), audio_tags.mp4_text("©ART", "Optimisarr acceptance"),
                audio_tags.mp4_text("©alb", "Fixtures é"), audio_tags.mp4_data_item("trkn", 0, bytes([0, 0, 0, 3, 0, 12, 0, 0])),
                audio_tags.mp4_data_item("disk", 0, bytes([0, 0, 0, 1, 0, 2])), audio_tags.mp4_data_item("gnre", 0, bytes([0, 27])),
                audio_tags.mp4_data_item("tmpo", 21, bytes([0, 120])), audio_tags.mp4_data_item("cpil", 21, bytes([1])),
                audio_tags.mp4_text("©too", "iTunes 12.13.2.3"),
                audio_tags.mp4_freeform("com.apple.iTunes", "iTunSMPB", " 00000000 00000840 000001C0 0000000000210000"),
                audio_tags.mp4_freeform("com.apple.iTunes", "iTunNORM", " 00000100 00000100 00000100 00000100"),
                audio_tags.mp4_freeform("com.apple.iTunes", "MusicBrainz Album Id", "b0b0b0b0-0000-4000-8000-000000000001"),
                audio_tags.mp4_data_item("covr", 13, cover.read_bytes())])
        else:
            # Another tool's QuickTime keys, as FFmpeg's use_metadata_tags writes them.
            fixture = fixtures / f"{name}.m4a"
            self.tools.encode(noise + ["-ac", "2", "-c:a", "alac", "-metadata", "title=iTunes fixture",
                "-metadata", "MUSICBRAINZ_ALBUMID=b0b0b0b0-0000-4000-8000-000000000001", "-movflags", "use_metadata_tags",
                self.tools.path(fixture)])
            require(audio_tags.mp4_tags(fixture)[0] == "quicktime-keys", "The fixture was not written as QuickTime keys")
        case = self.create_job(name, fixture, overrides={"mediaType": "Music", "audioTargetCodec": "aac",
            "audioBitrateKbps": 128, "vmafQualityGateEnabled": False, "audioLoudnessGateEnabled": True,
            "maxLoudnessDriftLufs": 1, "audioClippingGateEnabled": True, "maxTruePeakDbtp": 0,
            "reencodeLossyAudio": source == "mp3"})
        job = self.wait_job(case)
        save(self.report.root / name / "job.json", job)
        require(job["status"] == "ReadyToReplace", f"AAC conversion failed: {job['errorMessage']}")
        require("use_metadata_tags" not in job["ffmpegArguments"], "The encode asked FFmpeg for QuickTime keys")
        checks = {check["name"]: check for check in json.loads(job["verificationReportJson"])["checks"]}
        metadata = checks.get("Audio metadata and artwork", {})
        require(metadata.get("outcome") == "Passed" and "iTunes" in metadata.get("detail", ""), f"No passing iTunes tag check: {metadata}")
        candidate = self.output(case)
        # Independently of the server and of ffprobe, which reads QuickTime keys as readily as atoms.
        layout, items = audio_tags.mp4_tags(candidate)
        source_layout, source_items = audio_tags.mp4_tags(case["source"]) if source not in ("flac", "mp3") else (None, [])
        save(self.report.root / name / "tags.json", {"layout": layout, "sourceLayout": source_layout,
            "items": [(key, [(kind, payload.hex() if kind not in (1,) else payload.decode()) for kind, payload in values]) for key, values in items]})
        require(layout == "itunes", f"The M4A's tags are {layout}, not iTunes atoms")
        texts = {key: values[0][1].decode() for key, values in items if values and values[0][0] == 1}
        marker = texts.get("----:com.optimisarr:optimisarr")
        require(marker, "The M4A has no Optimisarr marker item")
        probe = self.tools.probe(candidate)
        require(probe["format"].get("tags", {}).get("optimisarr") == marker, "ffprobe does not read the marker")
        if source == "flac":
            for key, value in self.ITUNES_FLAC_ITEMS.items():
                require(texts.get(key) == value, f"{key} is {texts.get(key)!r}, not {value!r}")
            numbers = {key: values[0][1] for key, values in items if key in ("trkn", "disk")}
            require(numbers.get("trkn", b"")[2:6] == bytes([0, 3, 0, 12]), f"Track number/total wrong: {numbers.get('trkn')}")
            require(numbers.get("disk", b"")[2:6] == bytes([0, 1, 0, 2]), f"Disc number/total wrong: {numbers.get('disk')}")
        elif source == "mp3":
            for key, value in self.ITUNES_MP3_ITEMS.items():
                require(texts.get(key) == value, f"{key} is {texts.get(key)!r}, not {value!r}")
            require(not any(key == "trkn" for key, _ in items), "FFmpeg's reading of track A1 was kept as a number")
        elif source == "alac":
            regenerated = {"©too", "----:com.apple.iTunes:iTunSMPB", "----:com.optimisarr:optimisarr"}
            kept = sorted((key, values) for key, values in items if key not in regenerated)
            expected = sorted((key, values) for key, values in source_items if key not in regenerated)
            require(kept == expected, f"The iTunes items changed: {sorted(set(kept) ^ set(expected))}")
        else:
            require(texts.get("©nam") == "iTunes fixture", "The title was not written as ©nam")
            require(texts.get("----:com.apple.iTunes:MusicBrainz Album Id") == "b0b0b0b0-0000-4000-8000-000000000001",
                    "The MusicBrainz identifier was not carried over")
        if source in ("flac", "alac"):
            covers = [values for key, values in items if key == "covr"]
            require(len(covers) == 1 and covers[0][0][1] == cover.read_bytes(), "The cover art did not reach covr unchanged")
            require(any(s.get("disposition", {}).get("attached_pic") == 1 for s in probe["streams"]), "ffprobe sees no cover art")
        self.tools.run(self.tools.ffmpeg, ["-v", "error", "-xerror", "-i", self.tools.path(candidate), "-f", "null", "-"])
        self.replace_restore(case, candidate)
        return {"layout": layout, "items": len(items), "marker": marker, "restoredOriginal": True}

    def audio_trim(self, codec="opus"):
        # 3 s silence, 120 s music, a 2.5 s pause, 60 s music, 4 s silence. The pause must survive:
        # it is longer than the shortest silence trimmed, but it does not touch an edge.
        name = f"audio-trim-{codec}"
        fixture = self.root / "fixtures" / f"{name}.flac"
        silence = lambda seconds: ["-f", "lavfi", "-i", f"anullsrc=r=48000:cl=stereo:d={seconds}"]
        # Long and loud enough to stay over the 4 MB floor every music file must clear, and kept under
        # 10 kHz so AAC and MP3, which drop the top octave, do not move its loudness on their own.
        noise = lambda seconds, seed: ["-f", "lavfi", "-i",
            f"anoisesrc=color=white:amplitude=0.4:duration={seconds}:sample_rate=48000:seed={seed},lowpass=f=10000"]
        self.tools.encode(silence(3) + noise(120, 42) + silence(2.5) + noise(60, 7) + silence(4) + [
            "-filter_complex", "[1]aformat=channel_layouts=stereo[a];[3]aformat=channel_layouts=stereo[b];[0][a][2][b][4]concat=n=5:v=0:a=1",
            "-c:a", "flac", "-metadata", "title=Trim fixture", self.tools.path(fixture)])
        case = self.create_job(name, fixture, overrides={"mediaType": "Music", "audioTargetCodec": codec,
            "audioBitrateKbps": 128, "vmafQualityGateEnabled": False, "audioLoudnessGateEnabled": True,
            "maxLoudnessDriftLufs": 1, "audioClippingGateEnabled": True, "maxTruePeakDbtp": 0,
            "trimAudioSilence": True, "audioSilenceThresholdDb": -60, "audioSilenceMinimumSeconds": 2})
        job = self.wait_job(case)
        save(self.report.root / name / "job.json", job)
        require(job["status"] == "ReadyToReplace", f"Trimmed audio failed: {job['errorMessage']}")
        require("atrim=start_sample=" in (job["appliedAudioFilter"] or ""), "The encode did not trim")
        checks = {check["name"]: check for check in json.loads(job["verificationReportJson"])["checks"]}
        require(checks.get("Silence trimmed", {}).get("outcome") == "Passed", "No passing Silence trimmed check")
        require(checks["Duration"]["outcome"] == "Passed" and "after trimming" in checks["Duration"]["detail"],
                "Duration was not judged against the trimmed length")
        candidate = self.output(case)
        duration = float(self.tools.probe(candidate)["format"]["duration"])
        # 2.75 s comes off the start and 3.75 s off the end: a quarter second of each silence stays.
        require(abs(duration - 183.0) <= 0.15, f"Trimmed length {duration:.3f}s is not the planned 183 s")
        log = self.tools.run(self.tools.ffmpeg, ["-nostdin", "-hide_banner", "-nostats", "-i", self.tools.path(candidate),
            "-af", "silencedetect=noise=-60dB:d=0.1", "-f", "null", "-"], include_stderr=True)
        starts = [float(value) for value in re.findall(r"silence_start: (-?[\d.]+)", log)]
        ends = [float(value) for value in re.findall(r"silence_end: ([\d.]+)", log)]
        require(any(abs(start - 120.25) <= 0.2 for start in starts) and any(abs(end - 122.75) <= 0.2 for end in ends),
                "The pause inside the track was cut")
        before, after = self.tools.loudness(case["source"]), self.tools.loudness(candidate)
        require(abs(before["lufs"] - after["lufs"]) <= 1, "Trimming moved the loudness by more than 1 LUFS")
        save(self.report.root / name / "independent-trim.json", {"duration": duration, "silence": log, "source": before, "candidate": after})
        self.replace_restore(case, candidate)
        return {"duration": duration, "restoredOriginal": True}

    # Each format the library does not convert, with the codec and library target that leave it alone.
    # M4A is never trimmed without converting: FFmpeg would rewrite its tags as QuickTime keys.
    TRIM_ONLY = {
        "flac": (".flac", ["-c:a", "flac"], "opus", True),   # cover art keeps FLAC out of an Opus library
        "mp3": (".mp3", ["-c:a", "libmp3lame", "-b:a", "128k", "-id3v2_version", "3"], "opus", True),
        "opus": (".opus", ["-c:a", "libopus", "-b:a", "96k"], "opus", False),
    }

    # Tags written over FFmpeg's, byte for byte. A trimmed MP3 gets its source's own tags back, so
    # every MP3 set but "timed" must be trimmed with each frame intact (#595); "timed" points at
    # moments in the audio, and FLAC's "lost" holds fields FFmpeg rewrites: both must be refused
    # before any job is queued.
    TRIM_ONLY_TAGS = {
        ("mp3", "kept"): lambda path: audio_tags.write_id3(path, [
            audio_tags.id3_text("TIT2", "Trim-only fixture"), audio_tags.id3_text("TPE1", "Optimisarr acceptance"),
            audio_tags.id3_text("TALB", "Fixtures é"), audio_tags.id3_text("TRCK", "3/12"), audio_tags.id3_text("TYER", "2001"),
            audio_tags.id3_text("TDAT", "0503"), audio_tags.id3_text("TORY", "1999"), audio_tags.id3_text("TCON", "Rock"),
            audio_tags.id3_frame("TXXX", b"\x00MusicBrainz Album Id\x00b0b0b0b0-0000-4000-8000-000000000001"),
            audio_tags.id3_frame("PRIV", b"acceptance\x00\x01\x02"),
            audio_tags.id3_frame("APIC", b"\x00image/jpeg\x00\x03Front\x00" + Path(path).with_name("audio-cover.jpg").read_bytes()),
            audio_tags.id3_text("TLEN", "189500")], version=3),
        # Frames FFmpeg would drop or rewrite, iTunes' gapless comment, a numeric genre and an ID3v1 tag.
        ("mp3", "everyday"): lambda path: (audio_tags.write_id3(path, [
            audio_tags.id3_text("TIT2", "Trim-only fixture"), audio_tags.popm("acceptance@example.org", 196, 5),
            audio_tags.ufid("http://musicbrainz.org", "b0b0b0b0-0000-4000-8000-000000000002"),
            audio_tags.uslt("eng", "Words that are not timed"),
            audio_tags.id3_frame("COMM", b"\x00eng\x00A comment"),
            audio_tags.id3_frame("COMM", b"\x00engiTunSMPB\x00 00000000 00000210 000007B4 0000000000000000"),
            audio_tags.id3_frame("TCON", b"\x00(17)"), audio_tags.id3_frame("PCNT", b"\x00\x00\x00\x07"),
            audio_tags.id3_frame("WOAR", b"http://artist.example"), audio_tags.id3_text("TLEN", "189500")], version=3),
            audio_tags.append_id3v1(path, b"Trim-only fixture", b"Optimisarr acceptance", 3, 17)),
        ("mp3", "timed"): lambda path: audio_tags.write_id3(path, [
            audio_tags.id3_text("TIT2", "Trim-only fixture"), audio_tags.id3_frame("SYLT", b"\x00eng\x02\x01\x00")], version=3),
        ("flac", "lost"): lambda path: audio_tags.write_flac(path, [
            ("TITLE", "Trim-only fixture"), ("ARTIST", "First artist"), ("ARTIST", "Second artist")]),
        # Some taggers leave a second ID3v2 tag straight after the first; each goes back as it was.
        ("mp3", "stacked"): lambda path: (
            audio_tags.write_id3(path, [audio_tags.id3_text("TPE1", "Optimisarr acceptance"), audio_tags.popm("acceptance@example.org", 196, 5)], version=3),
            audio_tags.prepend_id3(path, [audio_tags.id3_text("TIT2", "Trim-only fixture")], version=3)),
        # CP1251 bytes written as ISO-8859-1 text, which FFmpeg would rewrite as other Unicode words.
        # The bytes go back as they are.
        ("mp3", "cp1251"): lambda path: audio_tags.write_id3(path, [
            audio_tags.id3_frame("TIT2", b"\x00" + "Кино".encode("cp1251")), audio_tags.id3_text("TPE1", "Optimisarr acceptance")], version=3),
    }

    def trim_only_fixture(self, fmt, name):
        # The audio_trim signal, in a format the library leaves alone: 3 s silence, 120 s music, a
        # 2.5 s pause, 60 s music, 4 s silence.
        extension, codec_args, _, artwork = self.TRIM_ONLY[fmt]
        fixture = self.root / "fixtures" / f"{name}{extension}"
        silence = lambda seconds: ["-f", "lavfi", "-i", f"anullsrc=r=48000:cl=stereo:d={seconds}"]
        noise = lambda seconds, seed: ["-f", "lavfi", "-i",
            f"anoisesrc=color=white:amplitude=0.4:duration={seconds}:sample_rate=48000:seed={seed},lowpass=f=10000"]
        inputs = silence(3) + noise(120, 42) + silence(2.5) + noise(60, 7) + silence(4)
        maps = ["-map", "[out]"]
        image = self.root / "fixtures" / "audio-cover.jpg"
        if not image.exists():
            self.tools.encode(["-f", "lavfi", "-i", "testsrc2=size=128x128:rate=1", "-frames:v", "1", self.tools.path(image)])
        if artwork:
            inputs += ["-i", self.tools.path(image)]
            maps += ["-map", "5:v", "-c:v", "copy", "-disposition:v", "attached_pic"]
        self.tools.encode(inputs + [
            "-filter_complex", "[1]aformat=channel_layouts=stereo[a];[3]aformat=channel_layouts=stereo[b];[0][a][2][b][4]concat=n=5:v=0:a=1[out]",
            *maps, *codec_args, "-metadata", "artist=Optimisarr acceptance", "-metadata", "title=Trim-only fixture",
            self.tools.path(fixture)])
        return fixture

    @staticmethod
    def trim_only_overrides(target):
        return {"mediaType": "Music", "audioTargetCodec": target,
            "audioBitrateKbps": 128, "vmafQualityGateEnabled": False, "audioLoudnessGateEnabled": True,
            "maxLoudnessDriftLufs": 1, "audioClippingGateEnabled": True, "maxTruePeakDbtp": 0,
            "trimAudioSilence": True, "audioSilenceThresholdDb": -60, "audioSilenceMinimumSeconds": 2,
            "trimSilenceWithoutConverting": True}

    @staticmethod
    def tag_entries(fmt, path):
        return audio_tags.id3_entries(path) if fmt == "mp3" else audio_tags.comment_entries(path)

    def audio_trim_only(self, fmt="mp3", tags=None):
        # The file must keep its format, its own audio and every one of its tags.
        extension, _, target, artwork = self.TRIM_ONLY[fmt]
        name = f"audio-trim-only-{fmt}" + (f"-{tags}-tags" if tags else "")
        fixture = self.trim_only_fixture(fmt, name)
        if tags:
            self.TRIM_ONLY_TAGS[(fmt, tags)](fixture)
        case = self.create_job(name, fixture, overrides=self.trim_only_overrides(target))
        job = self.wait_job(case)
        save(self.report.root / name / "job.json", job)
        require(job["status"] == "ReadyToReplace", f"Trim-only audio failed: {job['errorMessage']}")
        checks = {check["name"]: check for check in json.loads(job["verificationReportJson"])["checks"]}
        for check in ("Silence trimmed", "Kept audio unchanged", "Tags kept unchanged", "Audio codec", "Audio metadata and artwork", "Duration"):
            require(checks.get(check, {}).get("outcome") == "Passed", f"No passing {check} check: {checks.get(check)}")
        candidate = self.output(case)
        require(candidate.suffix == extension, f"The trimmed file changed format: {candidate.name}")
        source_probe, probe = self.tools.probe(case["source"]), self.tools.probe(candidate)
        audio = lambda p: next(s for s in p["streams"] if s["codec_type"] == "audio")
        for key in ("codec_name", "sample_rate", "channels", "bits_per_raw_sample"):
            require(audio(probe).get(key) == audio(source_probe).get(key), f"The trimmed file changed its {key}")
        # Tags written over the fixture's own may leave out its cover art, so the source decides.
        pictures = lambda p: sum(1 for s in p["streams"] if s.get("disposition", {}).get("attached_pic") == 1)
        require(not artwork or pictures(source_probe) > 0 or tags, "The fixture lost its cover art before the trim")
        require(pictures(probe) == pictures(source_probe), "Lost embedded cover art")
        # Independently of the server and of ffprobe, which shows a lost frame the same as a kept one:
        # every tag of the source is in the trimmed file with the same values.
        source_tags, output_tags = self.tag_entries(fmt, case["source"]), self.tag_entries(fmt, candidate)
        lost = audio_tags.lost_or_changed(source_tags, output_tags)
        save(self.report.root / name / "tags.json", {"source": source_tags, "candidate": output_tags, "lostOrChanged": lost})
        require(not lost, f"The trim lost or changed tags: {lost}")
        if fmt == "mp3":
            require(Path(candidate).read_bytes()[3] == Path(case["source"]).read_bytes()[3], "The trim changed the ID3 version")
            # Byte for byte: every source frame but the length ones, in order, then the marker.
            source_frames = [stored for frame_id, stored in audio_tags.read_id3_frames(case["source"])
                             if not audio_tags.left_out_of_trim(frame_id, stored)]
            output_frames = [stored for frame_id, stored in audio_tags.read_id3_frames(candidate)
                             if not audio_tags.left_out_of_trim(frame_id, stored)]
            require(output_frames == source_frames, "The trim did not keep every ID3v2 frame byte for byte")
            require(audio_tags.id3v1(candidate) == audio_tags.id3v1(case["source"]), "The trim did not keep the ID3v1 tag byte for byte")
            require([key for key, _ in audio_tags.id3_entries(candidate)].count("TXXX:optimisarr") == 1,
                    "The trimmed MP3 has no single Optimisarr marker")
        duration = float(probe["format"]["duration"])
        # 2.75 s off the start and 3.75 s off the end; a copy starts up to 50 ms early on a frame.
        planned = 183.0 + (0.05 if fmt != "flac" else 0)
        require(abs(duration - planned) <= 0.15, f"Trimmed length {duration:.3f}s is not the planned {planned:.2f}s")
        log = self.tools.run(self.tools.ffmpeg, ["-nostdin", "-hide_banner", "-nostats", "-i", self.tools.path(candidate),
            "-af", "silencedetect=noise=-60dB:d=0.1", "-f", "null", "-"], include_stderr=True)
        starts = [float(value) for value in re.findall(r"silence_start: (-?[\d.]+)", log)]
        ends = [float(value) for value in re.findall(r"silence_end: ([\d.]+)", log)]
        lead = planned - 183.0
        require(any(abs(start - (120.25 + lead)) <= 0.2 for start in starts) and any(abs(end - (122.75 + lead)) <= 0.2 for end in ends),
                "The pause inside the track was cut")
        # Independently of the server: a copy holds the source's own packets in one unbroken run, and a
        # lossless trim decodes to exactly the source's samples over the kept window.
        if fmt == "flac":
            digest = lambda path, extra: self.tools.run(self.tools.ffmpeg, ["-nostdin", "-v", "error", "-i", self.tools.path(path),
                "-map", "0:a:0", *extra, "-c:a", "pcm_f64le", "-f", "hash", "-hash", "sha256", "-"]).strip()
            window = re.search(r"atrim=start_sample=\d+:end_sample=\d+", job["appliedAudioFilter"] or "")
            require(window, f"The lossless trim did not cut exact samples: {job['appliedAudioFilter']}")
            require(digest(candidate, []) == digest(case["source"], ["-af", window.group(0)]),
                    "The lossless trim changed the kept samples")
        else:
            packets = lambda path: [line.split(",")[5].strip() for line in self.tools.run(self.tools.ffmpeg, ["-nostdin", "-v", "error",
                "-i", self.tools.path(path), "-map", "0:a:0", "-c", "copy", "-f", "framehash", "-hash", "sha256", "-"]).splitlines()
                if line.strip() and not line.startswith("#")]
            source_packets, output_packets = packets(case["source"]), packets(candidate)
            require(any(source_packets[i:i + len(output_packets)] == output_packets for i in range(len(source_packets) - len(output_packets) + 1)),
                    "The copied audio is not an unbroken run of the source's packets")
        before, after = self.tools.loudness(case["source"]), self.tools.loudness(candidate)
        require(abs(before["lufs"] - after["lufs"]) <= 0.5, "Trimming moved the loudness by more than 0.5 LUFS")
        save(self.report.root / name / "independent-trim-only.json", {"duration": duration, "silence": log, "source": before, "candidate": after})
        self.replace_restore(case, candidate)
        return {"duration": duration, "restoredOriginal": True, "tags": len(source_tags)}

    def chain_opus(self, fixture):
        # A second Opus stream after the first, as joined tracks are: each stream carries its own tags.
        extension, codec_args, _, _ = self.TRIM_ONLY["opus"]
        second = fixture.with_name(fixture.stem + "-second" + extension)
        self.tools.encode(["-f", "lavfi", "-i", "anoisesrc=color=white:amplitude=0.4:duration=20:sample_rate=48000:seed=9",
            "-ac", "2", *codec_args, "-serial_offset", "4242", "-fflags", "+bitexact", "-metadata", "title=Second stream", self.tools.path(second)])
        audio_tags._replace(fixture, fixture.read_bytes() + second.read_bytes())
        second.unlink()

    def audio_trim_only_refused(self, fmt, expected, tags="lost"):
        # Tags a trim cannot keep: the file is left alone before any job, with the tags named, and unchanged.
        _, _, target, _ = self.TRIM_ONLY[fmt]
        name = f"audio-trim-only-{fmt}-{tags}-tags"
        fixture = self.trim_only_fixture(fmt, name)
        if tags == "chained":
            self.chain_opus(fixture)
        else:
            self.TRIM_ONLY_TAGS[(fmt, tags)](fixture)
        case = self.create_job(name, fixture, overrides=self.trim_only_overrides(target), expected_ineligible=expected)
        jobs = self.api.request(f"/api/jobs?libraryId={case['libraryId']}")
        require(not jobs, f"A job was queued for a refused file: {jobs}")
        return {"reason": case["eligibility"]["reason"], "sourceUnchanged": case["sourceUnchanged"]}

    def audio_final_quality_retry(self):
        self.select_worker(None)
        name = "audio-quality-first-final-retry"
        fixture = self.root / "fixtures" / (name + ".wav")
        # Search cuts end at whole seconds; final verification includes this
        # fractional tail. A zero-distance policy deliberately exposes the
        # sample/final disagreement without corrupting or editing a candidate.
        self.tools.encode(["-f", "lavfi", "-i",
            r"anoisesrc=color=pink:amplitude=0.3:duration=95.5:sample_rate=48000:seed=42,aeval=if(gte(t\,95)\,val(0)\,0)",
            "-ac", "2", "-c:a", "pcm_f32le", self.tools.path(fixture)])
        case = self.create_job(name, fixture, overrides={"mediaType": "Music", "audioTargetCodec": "aac",
            "audioBitrateKbps": 128, "vmafQualityGateEnabled": False, "requireSizeReduction": False,
            "audioLoudnessGateEnabled": False, "audioClippingGateEnabled": False,
            "adaptiveAudioQuality": True, "audioQualityGateEnabled": True, "maximumAudioQualityDistance": 0})
        job = self.wait_job(case)
        save(self.report.root / name / "job.json", job)
        require(sha256(case["source"]) == case["sourceSha256"], "Quality retry changed the original")
        require(job["status"] == "Failed" and job["qualityRetryCount"] == 1, "Final disagreement did not exhaust exactly one quality retry")
        report = json.loads(job["verificationReportJson"])
        search = report["perceptualSearch"]
        history = json.loads(job["attemptHistoryJson"])
        require(len(history) == 1 and history[0]["reason"] == "HigherPerceptualQualityRetry", "Rejected attempt evidence was not retained")
        earlier = json.loads(history[0]["verificationReportJson"])
        first = validate_search(earlier["perceptualSearch"], "Audio", case["sourceSha256"], 128)
        decision = validate_search(search, "Audio", case["sourceSha256"], 128)
        require(not decision["fellBack"] and search["minimumValue"] > first["selectedValue"]
                and decision["selectedValue"] >= search["minimumValue"] and search.get("retryValue") is None,
                "Retry did not measure again above the rejected attempt's selection")
        require(report["audioQuality"]["gatePassed"] is False
                and report["audioQuality"]["evidence"]["assessment"]["worstChannelDistance"] > 0,
                "The final retry bypassed its required zero-distance gate")
        require(f"-b:a {decision['selectedValue']}k " in job["ffmpegArguments"], "Retried encode ignored its newly measured setting")
        require(earlier["audioQuality"]["gatePassed"] is False, "History lost the first final rejection")
        require(not any(r["jobId"] == case["jobId"] for r in self.api.request("/api/replacements")), "Rejected retry acquired replacement history")
        return {"originalUnchanged": True, "retryCount": 1, "search": search}

    def quality_first_ownership(self):
        import sqlite3
        require(not self.tools.container and os.name != "nt", "Ownership regression requires a native POSIX test instance")
        self.select_worker(None)
        name = "audio-quality-first-ownership"
        fixture = self.root / "fixtures" / (name + ".flac")
        self.tools.encode(["-f", "lavfi", "-i", "anoisesrc=color=pink:duration=45:sample_rate=48000:seed=42",
            "-ac", "2", "-c:a", "flac", self.tools.path(fixture)])
        self.api.post("/api/queue/pause")
        try:
            case = self.create_job(name, fixture, overrides={"mediaType": "Music", "audioTargetCodec": "aac",
                "audioBitrateKbps": 128, "vmafQualityGateEnabled": False, "adaptiveAudioQuality": True,
                "audioQualityGateEnabled": True, "maximumAudioQualityDistance": 1})
            retained = self.root / "retained-evidence"
            retained.mkdir()
            note = retained / "operator-note.txt"
            note.write_text("Preserve evidence owned outside the job workspace.\n")
            note_hash = sha256(note)
            parent = self.root / "work" / str(case["mediaId"])
            parent.symlink_to(retained, target_is_directory=True)
        finally:
            self.api.post("/api/queue/resume")
        job = self.wait_job(case)
        save(self.report.root / name / "job.json", job)
        require(job["status"] == "Failed" and "Cleanup is deferred" in job["errorMessage"], "Redirected scratch was not held safely")
        require(not job["ffmpegArguments"] and job["qualityRetryCount"] == 0, "Ownership refusal reached encoding or spent a retry")
        require(parent.is_symlink() and sha256(note) == note_hash, "Ownership refusal changed unrelated evidence")
        require(sha256(case["source"]) == case["sourceSha256"], "Ownership refusal changed the original")
        with sqlite3.connect((self.root / "config" / "optimisarr.db").as_uri() + "?mode=ro", uri=True) as db:
            failures = db.execute('SELECT FailureCount FROM MediaFiles WHERE Id = ?', (case["mediaId"],)).fetchone()[0]
        require(failures == 0, "Ownership refusal spent the source's failure/exclusion budget")
        return {"originalUnchanged": True, "unrelatedEvidenceRetained": True, "failureCount": failures}

    def quality_first_workers(self, tier):
        usable = [worker for worker in self.workers if worker["online"] and not worker["revokedAt"]]
        if tier == "fleet" and not usable:
            self.report.case("quality-first-workers", lambda: (_ for _ in ()).throw(Blocked("No quality-first workers paired")))
        for worker in usable:
            prefix = f"worker-{worker['id']}-"
            for codec, encoder in (("aac", "aac"), ("opus", "libopus"), ("mp3", "libmp3lame")):
                if encoder not in worker["audioEncoders"]:
                    self.report.case(prefix + "audio-quality-first-" + codec,
                                     lambda e=encoder: (_ for _ in ()).throw(Blocked(f"Audio encoder {e} was not proved")))
                    continue
                self.report.case(prefix + "audio-quality-first-" + codec, lambda c=codec, w=worker: self.audio(c, w, adaptive=True))
            self.report.case(prefix + "audio-quality-first-reject", lambda w=worker: self.audio("aac", w, adaptive=True, reject=True))
            for target in ("jpeg", "webp"):
                self.report.case(prefix + "image-quality-first-" + target,
                                 lambda t=target, w=worker: self.image_perceptual(t, adaptive=True, worker=w))
            self.report.case(prefix + "image-quality-first-metadata", lambda w=worker: self.image_perceptual(adaptive=True, metadata=True, worker=w))
            self.report.case(prefix + "image-quality-first-reject", lambda w=worker: self.image_perceptual(adaptive=True, reject=True, worker=w))

    def preview(self, fixture):
        self.select_worker(None)
        # Keep the short-preview regression even when the main corpus is lengthened for soak.
        fixture = self.root / "fixtures" / "short-preview.mkv"
        self.tools.fixture(fixture, seconds=8)
        self.api.post("/api/queue/pause")
        try:
            case = self.create_job("preview-source", fixture)
            self.api.post(f"/api/jobs/{case['jobId']}/cancel")
        finally:
            self.api.post("/api/queue/resume")
        job_id = self.api.post(f"/api/media/{case['mediaId']}/preview")["jobId"]
        deadline = time.monotonic() + self.timeout
        while time.monotonic() < deadline:
            preview = self.api.request(f"/api/preview/{job_id}")
            if preview["status"] in TERMINAL:
                break
            time.sleep(.5)
        else:
            raise Blocked("Preview timed out")
        save(self.report.root / "preview" / "comparison.json", preview)
        require(preview["verificationPassed"] is True, f"Preview failed: {preview['errorMessage']}")
        directory = self.root / "work" / "preview" / str(job_id)
        outputs = list(directory.rglob("*.mkv"))
        require(len(outputs) == 1, "Preview output missing or ambiguous")
        scores = self.tools.measure(case["source"], outputs[0], self.report.root / "preview")
        require(not quality_failures(scores, DEFAULT_GATES), "Preview independently failed quality")
        require(sha256(case["source"]) == case["sourceSha256"], "Preview changed source")
        self.api.request(f"/api/preview/{job_id}", "DELETE")
        require(not outputs[0].exists(), "Preview cleanup left output behind")
        return {"scores": scores, "originalUnchanged": True, "cleaned": True}

    def image(self):
        self.select_worker(None)
        fixture = self.root / "fixtures" / "picture.bmp"
        self.tools.encode(["-f", "lavfi", "-i", "testsrc2=size=512x512:rate=1:duration=1",
                           "-vf", "format=gray", "-pix_fmt", "bgr24", "-frames:v", "1", self.tools.path(fixture)])
        case = self.create_job("image-jpeg", fixture, overrides={"mediaType": "Photo", "targetImageFormat": "jpeg",
            "imageQuality": 95, "reencodeLossyImages": True, "vmafQualityGateEnabled": False, "imageQualityGateEnabled": True,
            "minimumImageSsim": .95, "imageMetadataGateEnabled": True, "requireSizeReduction": False})
        job = self.wait_job(case)
        save(self.report.root / "image-jpeg" / "job.json", job)
        require(job["status"] == "ReadyToReplace", f"Image failed: {job['errorMessage']}")
        candidate = self.output(case)
        probe = self.tools.probe(candidate)["streams"][0]
        require((probe["width"], probe["height"], probe["codec_name"]) == (512, 512, "mjpeg"), "Changed image structure")
        log = self.tools.run(self.tools.ffmpeg, ["-hide_banner", "-i", self.tools.path(case["source"]),
            "-i", self.tools.path(candidate), "-lavfi", "[0:v]format=gbrp[a];[1:v]format=gbrp[b];[a][b]ssim",
            "-f", "null", "-"], include_stderr=True)
        match = re.search(r"All:([\d.]+)", log)
        require(match is not None and float(match[1]) >= .95, "Image independently failed SSIM")
        self.replace_restore(case, candidate)
        return {"ssim": float(match[1]), "restoredOriginal": True,
                "scope": "Opaque BMP to JPEG; metadata-free generated source"}

    def image_perceptual(self, target="jpeg", *, reject=False, reporting=True, gate=True, unsupported=False, adaptive=False, metadata=False,
                         worker=None):
        self.select_worker(worker)
        name = (f"worker-{worker['id']}-" if worker else "") + f"image-perceptual-{target}-{'unsupported' if unsupported else 'reject' if reject else 'gate' if gate else 'report' if reporting else 'off'}"
        if adaptive: name += "-quality-first"
        if metadata: name += "-metadata"
        fixture = self.root / "fixtures" / (name + (".bmp" if unsupported else ".png"))
        self.tools.encode(["-f", "lavfi", "-i", "testsrc2=size=512x512:rate=1:duration=1",
            "-vf", "noise=alls=40:allf=t", "-pix_fmt", "bgr24" if unsupported else "rgb24", "-frames:v", "1", self.tools.path(fixture)])
        if metadata:
            add_synthetic_image_metadata(fixture, Path(__file__).resolve().parents[2] / "tools/image-quality-native/fixtures/icc.webp")
        case = self.create_job(name, fixture, worker=worker, overrides={"mediaType": "Photo", "targetImageFormat": target,
            "imageQuality": 10 if reject else 95, "reencodeLossyImages": True, "vmafQualityGateEnabled": False,
            "imageQualityGateEnabled": True, "minimumImageSsim": 0, "imageMetadataGateEnabled": True,
            "requireSizeReduction": False, "imagePerceptualReportingEnabled": reporting,
            "imagePerceptualGateEnabled": gate, "minimumImagePerceptualScore": 100 if reject else 0 if gate else None,
            "adaptiveImageQuality": adaptive})
        job = self.wait_job(case)
        save(self.report.root / name / "job.json", job)
        require(sha256(case["source"]) == case["sourceSha256"], "Image assessment changed the source")
        failed = reject or unsupported
        require(job["status"] == ("Failed" if failed else "ReadyToReplace"), f"Unexpected image verdict: {job['errorMessage']}")
        require(job.get("verificationReportJson"), "Image verification did not produce a report")
        report = json.loads(job["verificationReportJson"])
        if worker and not unsupported:
            require(job["workerName"] == worker["name"], "Image ran on the wrong host")
            if self.strict_worker_verification and not failed:
                require(report.get("context", {}).get("verificationLocation") == "Worker", "Image verification fell back to the server")
        if adaptive:
            decision = validate_search(report.get("perceptualSearch"), "Image", case["sourceSha256"], 10 if reject else 95)
            require(decision["fellBack"] == (reject or unsupported), "Image search reported the wrong fallback outcome")
            if unsupported:
                require(not job.get("ffmpegArguments"), "Unsupported source reached the encoder before required assessment")
                require(report["perceptualSearch"].get("preparationBlocked") is True, "Source preparation refusal was not recorded")
            if not (reject or unsupported):
                require(decision["selectedValue"] < 95, "Image search did not choose more compression")
                validate_image_command(target, decision["selectedValue"], job["ffmpegArguments"])
        image = report.get("imagePerceptualQuality")
        if adaptive and unsupported:
            require(image is None, "Source qualification was incorrectly presented as a candidate measurement")
        elif reporting or gate:
            location = "Worker" if worker and self.strict_worker_verification else "Server"
            require(image is not None and image["measurementLocation"] == location, f"Missing {location.lower()} image evidence")
            if unsupported:
                require(image["measurement"] is None and image["error"], "Unsupported image received a score")
            else:
                measurement = image["measurement"]
                require(measurement and measurement["width"] == 512 and measurement["height"] == 512, "Incomplete image coverage")
                require(image["revision"] == "a7a9c787341cf703dede03c2009fa460cae5e5df", "Wrong metric revision")
                require(image["sourceSha256"].lower() == case["sourceSha256"].lower(), "Evidence source hash differs")
                require(image["candidateSha256"].lower() == sha256(self.output(case)).lower(), "Evidence candidate hash differs")
            require(image["gateEnabled"] == gate and (not gate or image["gatePassed"] == (not failed)), "Incorrect image gate attribution")
        else:
            require(image is None, "Disabled image reporting still ran")
        icc_hash = None
        if metadata:
            candidate = self.output(case)
            profile = read_icc_profile(case["source"])
            require(profile is not None and profile == read_icc_profile(candidate), "Final image lost or changed the complete ICC profile")
            import hashlib
            icc_hash = hashlib.sha256(profile).hexdigest()
            exiftool = "exiftool" if self.tools.container else os.environ.get("OPTIMISARR_EXIFTOOL", "exiftool")
            artist = self.tools.run(exiftool, ["-s3", "-EXIF:Artist", self.tools.path(candidate)])
            require(artist.strip() == "Optimisarr acceptance", "Final image lost the original EXIF artist")
            require(any(c["name"] == "Image metadata (EXIF/ICC)" and c["outcome"] == "Passed" for c in report["checks"]), "Metadata gate did not independently pass")
        if failed:
            require(not any(r["jobId"] == case["jobId"] for r in self.api.request("/api/replacements")), "Rejected image acquired replacement history")
        else:
            self.replace_restore(case, self.output(case))
        return {"originalUnchanged": True, "gateBlocked": failed, "restoredOriginal": not failed,
                "report": image, "scope": "Synthetic stills; CPU image encoding and " + ("worker" if worker else "server-local") + " assessment", "iccSha256": icc_hash,
                "exifArtistPreserved": metadata}

    def calibration(self):
        self.select_worker(None)
        fixture = self.root / "fixtures" / "calibration.mkv"
        self.tools.fixture(fixture, seconds=60)
        self.api.post("/api/queue/pause")
        try:
            case = self.create_job("calibration-source", fixture)
            self.api.post(f"/api/jobs/{case['jobId']}/cancel")
        finally:
            self.api.post("/api/queue/resume")
        session = self.api.post(f"/api/libraries/{case['libraryId']}/calibration", {"mediaFileId": case["mediaId"], "diagnosticsEnabled": True})
        deadline = time.monotonic() + self.timeout
        while session["status"] not in ("Comparing", "Failed") and time.monotonic() < deadline:
            time.sleep(.5)
            session = self.api.request(f"/api/calibration/{session['id']}")
        save(self.report.root / "calibration" / "session.json", session)
        require(session["status"] == "Comparing", f"Calibration did not become playable: {session['error']}")
        require(len(session["variants"]) >= 2 and all(v["samples"] for v in session["variants"]), "Calibration has missing samples")
        require(sha256(case["source"]) == case["sourceSha256"], "Calibration changed original")
        require(not any(r["mediaFileId"] == case["mediaId"] for r in self.api.request("/api/replacements")), "Calibration allowed replacement")
        return {"sessionId": session["id"], "variants": len(session["variants"]), "originalUnchanged": True}

    def disk_guard(self, fixture):
        self.select_worker(None)
        self.configure(minFreeDiskBytes=9_000_000_000_000_000)
        try:
            case = self.create_job("low-space", fixture)
            time.sleep(2)
            status = self.api.request("/api/queue/status")
            job = self.api.request(f"/api/jobs?libraryId={case['libraryId']}")[0]
            require(not status["canStart"] and job["status"] == "Queued", "Low-space guard dispatched a job")
            self.api.post(f"/api/jobs/{case['jobId']}/cancel")
            require(sha256(case["source"]) == case["sourceSha256"], "Low-space refusal changed source")
            return {"blockedReason": status["blockedReason"], "originalUnchanged": True}
        finally:
            self.configure()

    def restart_queue(self, fixture):
        self.select_worker(None)
        self.api.post("/api/queue/pause")
        case = self.create_job("restart-queued", fixture)
        if not self.restart:
            raise Blocked("This runner cannot restart its test server")
        try:
            self.restart()
            require(self.api.request("/api/queue/status")["manuallyPaused"], "Restart forgot manual pause")
            jobs = self.api.request(f"/api/jobs?libraryId={case['libraryId']}")
            require(len(jobs) == 1 and jobs[0]["id"] == case["jobId"] and jobs[0]["status"] == "Queued",
                    "Restart lost or duplicated queued work")
        finally:
            self.api.post("/api/queue/resume")
        job = self.wait_job(case)
        require(job["status"] == "ReadyToReplace", f"Recovered job failed: {job['errorMessage']}")
        candidate = self.output(case)
        scores = self.tools.measure(case["source"], candidate, self.report.root / "restart")
        require(not quality_failures(scores, DEFAULT_GATES), "Recovered job failed independent quality")
        self.replace_restore(case, candidate)
        return {"jobId": case["jobId"], "queueSurvivedAbruptRestart": True, "scores": scores, "restoredOriginal": True}

    def restart_during_soundtrack_selection(self):
        """A server stopped while it chooses soundtrack bitrates requeues the job, leaves the original
        and no selection scratch behind, and the next attempt selects again before its full encode."""
        if not self.restart:
            raise Blocked("This runner cannot restart its test server")
        self.select_worker(None)
        self.configure(encoderMode=encoder_mode("libx264"), hardwareDecode=False)
        name = "restart-during-soundtrack-selection"
        fixture = self.root / "fixtures" / (name + ".mkv")
        # Long enough that the selection is still sampling when the poll below sees it start.
        seconds = 120
        self.tools.encode(["-f", "lavfi", "-i", f"testsrc2=size=320x180:rate=10:duration={seconds}",
            "-f", "lavfi", "-i", f"anoisesrc=color=pink:amplitude=0.1:duration={seconds}:sample_rate=48000:seed=42",
            "-f", "lavfi", "-i", f"sine=frequency=700:sample_rate=48000:duration={seconds}",
            "-map", "0:v:0", "-map", "1:a:0", "-map", "2:a:0", "-c:v", "libx264", *soundtrack_source_audio(),
            "-metadata:s:a:0", "language=eng", "-metadata:s:a:1", "language=fra", self.tools.path(fixture)])
        case = self.create_job(name, fixture, encoder="libx264", overrides={
            "targetVideoCodec": None, "targetContainer": "mkv", "videoAudioCodec": "aac", "videoAudioBitrateKbps": 128,
            "vmafQualityGateEnabled": False, "requireSizeReduction": False, "soundtrackQualityGateEnabled": True,
            "maximumSoundtrackQualityDistance": 1, "adaptiveSoundtrackQuality": True})
        work = self.root / "work" / str(case["mediaId"])
        deadline = time.monotonic() + min(self.timeout, 300)
        while True:
            job = self.api.request(f"/api/jobs?libraryId={case['libraryId']}")[0]
            # Interrupt only once the selection has written samples into its own workspace, so the
            # restart provably leaves scratch for recovery to reclaim.
            interrupted = [w for w in work.glob(f".adaptive-quality-{case['jobId']}-*")
                           if any(p.name != ".optimisarr-owner" for p in w.iterdir())] if work.is_dir() else []
            if job["status"] == "Probing" and interrupted:
                break
            # The job is Transcoding while it prepares, before selection starts; once its full
            # encode reports progress or it reaches verification, the selection was missed.
            if job["status"] not in ("Queued", "Transcoding", "Probing") or job["progress"] > 0 and job["status"] != "Probing":
                raise Blocked(f"Soundtrack selection was not observed before the job became {job['status']}")
            require(time.monotonic() < deadline, "Soundtrack selection never started")
            time.sleep(.05)
        attempt = job["executionAttempt"]
        self.restart()
        recovered = self.api.request(f"/api/jobs?libraryId={case['libraryId']}")
        require(len(recovered) == 1 and recovered[0]["id"] == case["jobId"] and recovered[0]["status"] != "Failed",
                f"Restart lost, duplicated or failed the interrupted job: {recovered}")
        job = self.wait_job(case)
        require(job["executionAttempt"] > attempt, "The job finished without a new attempt after the restart")
        require(not any(w.exists() for w in interrupted), f"Interrupted workspace was not reclaimed: {interrupted}")
        save(self.report.root / name / "job.json", job)
        require(job["status"] == "ReadyToReplace", f"Recovered soundtrack job failed: {job['errorMessage']}")
        require(sha256(case["source"]) == case["sourceSha256"], "Interrupted selection changed the original")
        leftovers = [str(p) for p in (self.root / "work").rglob(".adaptive-quality-*")]
        require(not leftovers, f"Interrupted selection left scratch behind: {leftovers}")
        verification = json.loads(job["verificationReportJson"] or "{}")
        search = verification.get("soundtrackSearch") or {}
        require(search.get("unavailable") is None, f"Recovered attempt did not select again: {search.get('unavailable')}")
        for output, track in enumerate(search["tracks"]):
            selected = track["result"]["decision"]["selectedValue"]
            require(f"-b:a:{output} {selected}k" in job["ffmpegArguments"], "Recovered encode ignored the selected soundtrack bitrate")
        validate_soundtrack_report(verification.get("soundtrackQuality"), [0, 1], "Server", 1, passes=True, downmixed=())
        candidate = self.output(case)
        self.replace_restore(case, candidate)
        return {"jobId": case["jobId"], "selectionInterrupted": True, "selectedAgain": True,
                "originalUnchanged": True, "scratchCleared": True, "restoredOriginal": True}

    def cancel_running(self, worker=None, encoder="libx265"):
        self.select_worker(worker)
        name = f"cancel-running-worker-{worker['id']}-{encoder}" if worker else "cancel-running"
        self.configure(encoderMode=encoder_mode(encoder), hardwareDecode=False)
        fixture = self.root / "fixtures" / (name + ".mkv")
        self.tools.fixture(fixture, seconds=120)
        case = self.create_job(name, fixture, worker=worker, encoder=encoder, overrides={"encoderPreset": "slow" if encoder in ("libx264", "libx265") else None})
        deadline = time.monotonic() + min(self.timeout, 120)
        while time.monotonic() < deadline:
            job = self.api.request(f"/api/jobs?libraryId={case['libraryId']}")[0]
            observer = self.observers.get(worker["name"]) if worker else None
            observed = observer.sample(case["jobId"]) if observer else None
            encoding_observed = bool(observed and observed.get("job") and observed["job"]["stage"] == "Encoding")
            if job["status"] == "Transcoding" or encoding_observed or (worker and not observer and job["status"] == "Leased"):
                break
            if job["status"] in TERMINAL:
                raise Blocked("Encode finished before active cancellation could be exercised")
            time.sleep(.02)
        else:
            self.api.post(f"/api/jobs/{case['jobId']}/cancel")
            raise Blocked("No running encode observed for cancellation; cancellation requested")
        self.api.post(f"/api/jobs/{case['jobId']}/cancel")
        require(self.wait_job(case)["status"] == "Cancelled", "Running cancellation failed")
        deadline = time.monotonic() + 15
        while self.api.request("/api/queue/status")["runningJobs"] and time.monotonic() < deadline:
            time.sleep(.1)
        require(self.api.request("/api/queue/status")["runningJobs"] == 0, "Cancelled encode still occupies a slot")
        if worker:
            require(job["workerName"] == worker["name"], "Cancellation targeted a different worker")
            observer = self.observers.get(worker["name"])
            if observer:
                save(self.report.root / (name + ".json"), observer.finish(case["jobId"], completed=False))
            deadline = time.monotonic() + 20
            while next(w for w in self.api.request("/api/workers") if w["id"] == worker["id"])["heldLeases"]:
                require(time.monotonic() < deadline, "Cancelled worker retained its lease")
                time.sleep(.2)
        require(sha256(case["source"]) == case["sourceSha256"], "Cancelled encode altered its original")
        return {"jobId": case["jobId"], "cancelledWhileTranscoding": not worker or encoding_observed,
                "remoteStage": job.get("remoteStage"), "slotReleased": True, "originalUnchanged": True}

    def concurrent(self):
        self.select_worker(None)
        self.configure(maxConcurrentJobs=2)
        # Short clips can finish before the dispatch loop starts the second job on a fast host.
        # Both jobs must remain active long enough to exercise isolation, not merely enqueueing.
        first = self.root / "fixtures" / "concurrent-first.mkv"
        other = self.root / "fixtures" / "concurrent-distinct.mkv"
        self.tools.fixture(first, seconds=120)
        self.tools.fixture(other, seconds=121)
        self.api.post("/api/queue/pause")
        try:
            cases = [self.create_job(f"concurrent-{i}", f, overrides={"encoderPreset": "slow"})
                     for i, f in enumerate((first, other))]
        finally:
            self.api.post("/api/queue/resume")
        jobs = []
        for case in cases:
            job = self.wait_job(case)
            jobs.append(job)
            require(job["status"] == "ReadyToReplace", f"Concurrent job failed: {job['errorMessage']}")
            candidate = self.output(case)
            scores = self.tools.measure(case["source"], candidate, self.report.root / f"concurrent-{case['jobId']}")
            require(not quality_failures(scores, DEFAULT_GATES), "Concurrent output failed quality")
            self.replace_restore(case, candidate)
        require(max(j["startedAt"] for j in jobs) < min(j["finishedAt"] for j in jobs),
                "Jobs did not actually overlap; concurrency was not exercised")
        return {"jobs": [c["jobId"] for c in cases], "isolatedOutputs": True, "overlapConfirmed": True}

    def hardware_decode_rejection(self, encoder, fixture):
        name = f"local-{encoder}-decode-retry-rejection"
        compressed = self.root / "fixtures" / f"{encoder}-decode-source.mkv"
        # Leave enough size headroom to reach VMAF rejection and its software-decode retry.
        # A CRF 10 source let Intel outputs hit the size guard first, testing the wrong gate.
        self.tools.encode(["-i", self.tools.path(fixture), "-c:v", "libx264", "-crf", "1",
                           "-profile:v", "high", "-preset", "fast", "-c:a", "copy", self.tools.path(compressed)])
        return self.video(name, compressed, encoder, reject=True, hardware_decode=True)

    def worker_gpu_decode(self, worker, encoder, fixture):
        decoder = {"qsv": "qsv", "vaapi": "vaapi", "nvenc": "cuda", "videotoolbox": "videotoolbox"}.get(encoder.rsplit("_", 1)[-1])
        if not decoder or decoder not in worker.get("hardwareDecoders", []):
            raise Blocked(f"{worker['name']} did not prove {decoder or 'a GPU'} decoding")
        name = f"worker-{worker['id']}-{encoder}-gpu-decode"
        source = self.root / "fixtures" / (name + ".mkv")
        self.tools.encode(["-i", self.tools.path(fixture), "-c:v", "libx264", "-crf", "1",
                           "-pix_fmt", "yuv420p", "-c:a", "copy", self.tools.path(source)])
        return self.video(name, source, encoder, worker, hardware_decode=True)

    def reconnect_workers(self):
        if not self.restart:
            raise Blocked("This runner cannot restart its owned server")
        active = [w for w in self.api.request("/api/workers") if w["online"] and not w["revokedAt"]]
        if not active:
            raise Blocked("No online workers to exercise reconnect")
        self.restart()
        deadline = time.monotonic() + 120
        while True:
            current = self.api.request("/api/workers")
            missing = [w["name"] for w in active if not any(x["id"] == w["id"] and x["online"]
                       and x["lastSeenAt"] > w["lastSeenAt"] for x in current)]
            if not missing:
                return {"reconnectedWorkers": [w["name"] for w in active], "identitiesPreserved": True}
            require(time.monotonic() < deadline, "Workers failed to reconnect: " + ", ".join(missing))
            time.sleep(.5)

    def unavailable_worker(self, worker, fixture):
        self.select_worker(None)  # All real workers drained; worker-only jobs must stay queued.
        case = self.create_job(f"unavailable-worker-{worker['id']}", fixture, worker=worker)
        try:
            time.sleep(2)
            job = self.api.request(f"/api/jobs?libraryId={case['libraryId']}")[0]
            require(job["status"] == "Queued" and job["waitingForWorker"], "Worker-only job fell back to local encoding")
            require(sha256(case["source"]) == case["sourceSha256"], "Unavailable-worker wait changed source")
            return {"remainedQueued": True, "originalUnchanged": True}
        finally:
            self.api.post(f"/api/jobs/{case['jobId']}/cancel")

    def restore(self):
        errors = []
        def attempt(action):
            try:
                return action()
            except Exception as error:
                errors.append(str(error))
                return None

        # Attempt every independent cleanup even if a previous request failed.
        jobs = attempt(lambda: self.api.request("/api/jobs")) or []
        for job in jobs:
            if job["id"] in self.job_ids and job["status"] not in TERMINAL:
                attempt(lambda: self.api.post(f"/api/jobs/{job['id']}/cancel"))
        current = {w["id"]: w for w in (attempt(lambda: self.api.request("/api/workers")) or [])}
        for worker in self.workers:
            live = current.get(worker["id"])
            if live and not live.get("revokedAt"):
                attempt(lambda: self.api.request(f"/api/workers/{worker['id']}/drain",
                        "POST" if worker["drainRequestedAt"] else "DELETE"))
        attempt(lambda: self.api.request("/api/settings", "PUT", self.settings))
        require(not errors, "Cleanup failed: " + "; ".join(errors))

    def run(self, *, tier="smoke", corpus=None, expected_workers=(), local_encoders=(), variants=None,
            soak_cycles=0, fixture_seconds=8, strict_worker_verification=False, regression=None):
        if self.report.case("preflight", self.preflight)["status"] != "passed":
            return self.report.exit_code
        self.strict_worker_verification = strict_worker_verification
        # Smoke deliberately exercises the server-verification protocol path; fleet defaults to
        # strict worker evidence. Set either mode explicitly on the fresh test instance.
        self.configure(workerVerificationRequired=strict_worker_verification)
        self.report.environment["strictWorkerVerification"] = strict_worker_verification
        try:
            if tier == "fleet":
                for name in missing_workers(self.workers, expected_workers):
                    self.report.case("required-worker-at-start-" + name,
                        lambda n=name: (_ for _ in ()).throw(Blocked(f"Required worker {n} is unavailable")))
            if regression == "super-resolution":
                from .super_resolution import run
                return run(self, local_encoders, variants, fixture_seconds,
                           *getattr(self, "super_resolution_paths", (None, None)))
            if regression == "crop-black-bars":
                from .crop_black_bars import run
                return run(self, fixture_seconds)
            if regression == "video-tags":
                for extension in (".mp4", ".mov"):
                    self.report.case(f"local-video-itunes-{extension[1:]}", lambda e=extension: self.video_itunes(e))
                return self.report.exit_code
            if regression == "house-corpus":
                require(corpus, "house-corpus regression requires --corpus")
                manifest = json.loads(Path(corpus).read_text())
                require(manifest.get("kind") == "house" and manifest.get("clips"), "Expected a nonempty house corpus")
                save(self.report.root / "corpus.json", manifest)
                targets = [None]
                if tier == "fleet":
                    for name in missing_workers(self.workers, expected_workers):
                        self.report.case("required-worker-" + name,
                            lambda n=name: (_ for _ in ()).throw(Blocked(f"Required worker {n} is unavailable")))
                    targets += [w for w in self.workers if w["online"] and not w["revokedAt"]]
                    if len(targets) == 1:
                        self.report.case("house-workers", lambda: (_ for _ in ()).throw(Blocked("No house corpus workers paired")))
                for worker in targets:
                    for entry in manifest["clips"]:
                        label = (f"worker-{worker['id']}-" if worker else "local-") + entry["id"]
                        self.report.case(label, lambda e=entry, w=worker: self.house_clip(e, Path(corpus).parent, w))
                return self.report.exit_code
            if regression in ("interactive-samples", "interactive-lifecycle"):
                from .interactive import run_interactive_matrix
                run_interactive_matrix(self, tier=tier, expected_workers=expected_workers, lifecycle_only=regression == "interactive-lifecycle")
                return self.report.exit_code
            if regression == "quality-first-source":
                self.report.case("image-quality-first-source", lambda: self.image_perceptual(unsupported=True, adaptive=True))
                return self.report.exit_code
            if regression == "quality-first-metadata":
                self.report.case("image-quality-first-metadata", lambda: self.image_perceptual(adaptive=True, metadata=True))
                return self.report.exit_code
            if regression == "quality-first-webp":
                self.report.case("image-quality-first-webp", lambda: self.image_perceptual("webp", adaptive=True))
                self.report.case("image-quality-first-webp-reject", lambda: self.image_perceptual("webp", adaptive=True, reject=True))
                self.report.case("image-quality-first-webp-metadata", lambda: self.image_perceptual("webp", adaptive=True, metadata=True))
                self.report.case("audio-quality-first-artwork", lambda: self.audio("mp3", adaptive=True, artwork=True))
                return self.report.exit_code
            if regression == "quality-first-retry":
                self.report.case("audio-quality-first-final-retry", self.audio_final_quality_retry)
                return self.report.exit_code
            if regression == "quality-first-ownership":
                self.report.case("audio-quality-first-ownership", self.quality_first_ownership)
                return self.report.exit_code
            if regression == "quality-first-workers":
                self.quality_first_workers(tier)
                return self.report.exit_code
            if regression == "quality-first":
                self.report.case("image-quality-first", lambda: self.image_perceptual(adaptive=True))
                self.report.case("image-quality-first-metadata", lambda: self.image_perceptual(adaptive=True, metadata=True))
                self.report.case("image-quality-first-reject", lambda: self.image_perceptual(adaptive=True, reject=True))
                self.report.case("image-quality-first-source", lambda: self.image_perceptual(unsupported=True, adaptive=True))
                self.report.case("audio-quality-first-aac", lambda: self.audio("aac", adaptive=True))
                self.report.case("audio-quality-first-opus", lambda: self.audio("opus", adaptive=True))
                self.report.case("audio-quality-first-mp3", lambda: self.audio("mp3", adaptive=True))
                self.report.case("audio-quality-first-reject", lambda: self.audio("opus", adaptive=True, reject=True))
                self.report.case("audio-quality-first-final-retry", self.audio_final_quality_retry)
                self.quality_first_workers(tier)
                return self.report.exit_code
            if regression == "image-quality":
                self.report.case("image-perceptual-jpeg", lambda: self.image_perceptual("jpeg"))
                self.report.case("image-perceptual-webp", lambda: self.image_perceptual("webp"))
                self.report.case("image-perceptual-reject", lambda: self.image_perceptual(reject=True))
                self.report.case("image-perceptual-report", lambda: self.image_perceptual(gate=False))
                self.report.case("image-perceptual-off", lambda: self.image_perceptual(reporting=False, gate=False))
                self.report.case("image-perceptual-unsupported", lambda: self.image_perceptual(unsupported=True))
                return self.report.exit_code
            fixture_dir = self.root / "fixtures"
            variants = variants or (["sdr"] if tier == "smoke" else ["sdr", "vfr", "offset", "ten-bit"])
            if regression == "fractional-timing" and "fractional" not in variants:
                variants = [*variants, "fractional"]
            if regression == "uneven-timing" and "uneven" not in variants:
                variants = [*variants, "uneven"]
            if regression == "initial-pictures":
                variants = list(dict.fromkeys([*variants, "dts-only", "dts-only-no-subtitles", "dts-repeated", "dts-bframes", "dts-h264"]))
            if "sdr" not in variants:
                variants = ["sdr", *variants]
            fixtures = {}
            for variant in variants:
                path = fixture_dir / f"{variant}.mkv"
                result = self.report.case("fixture-" + variant, lambda p=path, v=variant: self.tools.fixture(p, v, seconds=fixture_seconds))
                if result["status"] == "passed":
                    fixtures[variant] = path
            if corpus:
                manifest = json.loads(Path(corpus).read_text())
                for item in manifest["clips"]:
                    path = Path(corpus).parent / item["path"]
                    require(sha256(path) == item["sha256"], "Corpus checksum mismatch")
                    fixtures[item["id"]] = path
                save(self.report.root / "corpus.json", manifest)
            primary = fixtures.get("sdr")
            if not primary:
                raise Blocked("Could not generate primary video fixture")
            hardware = self.report.environment["hardware"]["hardware"]["encoders"]
            available = {e["name"] for e in hardware if e["available"]}
            encoders = local_encoders or (["libx265"] if tier == "smoke" else [e for e in MODES if e in available])
            self.report.environment["matrix"] = {"localEncoders": encoders, "fixtures": list(fixtures),
                                                "expectedWorkers": list(expected_workers), "tier": tier,
                                                "soakCycles": soak_cycles, "fixtureSeconds": fixture_seconds}

            if regression == "soundtrack-quality":
                for worker in [None, *[w for w in self.workers if w["online"] and not w["revokedAt"]]]:
                    label = f"worker-{worker['id']}" if worker else "local"
                    for codec in ("aac", "opus", "mp3"):
                        self.report.case(label + "-soundtrack-" + codec, lambda c=codec, w=worker: self.soundtrack(c, w))
                    self.report.case(label + "-soundtrack-filtered", lambda w=worker: self.soundtrack("aac", w, filtered=True))
                    self.report.case(label + "-soundtrack-rejected", lambda w=worker: self.soundtrack("aac", w, reject=True))
                    self.report.case(label + "-soundtrack-copied", lambda w=worker: self.soundtrack("aac", w, copied=True))
                    self.report.case(label + "-soundtrack-short", lambda w=worker: self.soundtrack("aac", w, short=True))
                    self.report.case(label + "-soundtrack-long", lambda w=worker: self.soundtrack("aac", w, long=True))
                    for codec in ("aac", "opus", "mp3"):
                        self.report.case(label + "-soundtrack-adaptive-" + codec, lambda c=codec, w=worker: self.soundtrack(c, w, adaptive=True))
                    self.report.case(label + "-soundtrack-adaptive-filtered", lambda w=worker: self.soundtrack("aac", w, filtered=True, adaptive=True))
                    self.report.case(label + "-soundtrack-adaptive-rejected", lambda w=worker: self.soundtrack("aac", w, reject=True, adaptive=True))
                    self.report.case(label + "-soundtrack-flac-statistics", lambda w=worker: self.soundtrack("aac", w, timing="flac-statistics"))
                    self.report.case(label + "-soundtrack-flac-statistics-font", lambda w=worker: self.soundtrack("aac", w, timing="flac-statistics", attached_font=True))
                    self.report.case(label + "-soundtrack-opus-preroll", lambda w=worker: self.soundtrack("opus", w, timing="opus-preroll"))
                    self.report.case(label + "-soundtrack-late-audio", lambda w=worker: self.soundtrack("aac", w, timing="late-audio"))
                    self.report.case(label + "-soundtrack-surround-downmixed", lambda w=worker: self.soundtrack("aac", w, surround=True))
                    self.report.case(label + "-soundtrack-surround-kept", lambda w=worker: self.soundtrack("aac", w, surround=False))
                    self.report.case(label + "-soundtrack-adaptive-surround-downmixed",
                                     lambda w=worker: self.soundtrack("aac", w, surround=True, adaptive=True))
                    self.report.case(label + "-soundtrack-lossy-aac", lambda w=worker: self.soundtrack(worker=w, lossy=True))
                    self.report.case(label + "-soundtrack-lossy-aac-adaptive", lambda w=worker: self.soundtrack(worker=w, lossy=True, adaptive=True))
                    self.report.case(label + "-soundtrack-titled-mp4", lambda w=worker: self.soundtrack(worker=w, titled_mp4=True))
                    self.report.case(label + "-soundtrack-decoded-overs", lambda w=worker: self.soundtrack(worker=w, overs=True))
                    self.report.case(label + "-soundtrack-mkvpropedit-statistics", lambda w=worker: self.soundtrack(worker=w, statistics=True))
                    self.report.case(label + "-soundtrack-mono-downmixed", lambda w=worker: self.soundtrack(worker=w, mono=True))
                    self.report.case(label + "-soundtrack-mono-adaptive", lambda w=worker: self.soundtrack(worker=w, mono=True, adaptive=True))
                if tier == "fleet" and not any(w["online"] and not w["revokedAt"] for w in self.workers):
                    self.report.case("soundtrack-workers", lambda: (_ for _ in ()).throw(Blocked("No soundtrack workers paired")))
                return self.report.exit_code
            if regression == "audio":
                for codec in ("aac", "opus", "mp3"):
                    self.report.case(f"local-audio-{codec}", lambda c=codec: self.audio(c))
                self.report.case("local-audio-artwork", lambda: self.audio("mp3", artwork=True))
                self.report.case("local-audio-aac-artwork", lambda: self.audio("aac", artwork=True))
                for source in ("flac", "mp3", "alac", "quicktime-keys"):
                    self.report.case(f"local-audio-aac-itunes-{source}", lambda s=source: self.audio_itunes(s))
                for codec in ("opus", "aac", "mp3"):
                    self.report.case(f"local-audio-trim-{codec}", lambda c=codec: self.audio_trim(c))
                for fmt in self.TRIM_ONLY:
                    self.report.case(f"local-audio-trim-only-{fmt}", lambda f=fmt: self.audio_trim_only(f))
                for tags in ("kept", "everyday", "stacked", "cp1251"):
                    self.report.case(f"local-audio-trim-only-mp3-{tags}-tags", lambda t=tags: self.audio_trim_only("mp3", tags=t))
                self.report.case("local-audio-trim-only-mp3-timed-tags",
                                 lambda: self.audio_trim_only_refused("mp3", "(SYLT)", tags="timed"))
                self.report.case("local-audio-trim-only-flac-lost-tags",
                                 lambda: self.audio_trim_only_refused("flac", "(ARTIST ×2)"))
                self.report.case("local-audio-trim-only-opus-chained-tags",
                                 lambda: self.audio_trim_only_refused("opus", "(more than one Ogg stream)", tags="chained"))
                usable = [worker for worker in self.workers if worker["online"] and not worker["revokedAt"]]
                if tier == "fleet" and not usable:
                    self.report.case("audio-workers", lambda: (_ for _ in ()).throw(Blocked("No audio workers paired")))
                for worker in usable:
                    for codec, encoder in (("aac", "aac"), ("opus", "libopus"), ("mp3", "libmp3lame")):
                        name = f"worker-{worker['id']}-audio-{codec}"
                        if encoder not in worker["audioEncoders"]:
                            self.report.case(name, lambda e=encoder: (_ for _ in ()).throw(Blocked(f"Audio encoder {e} was not proved")))
                            continue
                        self.report.case(name, lambda c=codec, w=worker: self.audio(c, w))
                    self.report.case(f"worker-{worker['id']}-audio-downmix", lambda w=worker: self.audio("aac", w, downmix=True))
                    self.report.case(f"worker-{worker['id']}-audio-artwork", lambda w=worker: self.audio("mp3", w, artwork=True))
                return self.report.exit_code
            if regression in ("subtitle-mux", "fractional-timing", "uneven-timing", "initial-pictures", "subtitle-overlap", "alac-copy"):
                if regression == "initial-pictures":
                    require("dts-repeated" in fixtures, "Numbered repeated-timestamp fixture could not be generated")
                    self.report.case("numbered-picture-quality-control",
                                     lambda: self.numbered_picture_quality_control(fixtures["dts-repeated"]))
                def regression_case(name, encoder, worker=None):
                    if regression == "subtitle-mux":
                        return self.subtitle_mux(name, primary, encoder, worker)
                    if regression == "subtitle-overlap":
                        return self.subtitle_overlap(name, primary, encoder, worker)
                    if regression == "alac-copy":
                        return self.alac_copy(name, primary, encoder, worker)
                    if regression == "initial-pictures":
                        require("dts-only" in fixtures, "DTS-only fixture could not be generated")
                        with_subtitles = self.video(name, fixtures["dts-only"], encoder, worker, container="mp4",
                            subtitle_expectations=(["mov_text"], ["eng"], [0]), check_picture_origin=True)
                        require("dts-only-no-subtitles" in fixtures, "Subtitle-free DTS-only fixture could not be generated")
                        without_subtitles = self.video(name + "-no-subtitles", fixtures["dts-only-no-subtitles"], encoder, worker,
                            container="mp4", check_picture_origin=True)
                        require("dts-repeated" in fixtures, "Numbered repeated-timestamp fixture could not be generated")
                        repeated = self.video(name + "-repeated", fixtures["dts-repeated"], encoder, worker, container="mp4",
                            subtitle_expectations=(["mov_text"], ["eng"], [0]), check_picture_origin=True,
                            numbered_repeated_fixture=True)
                        require("dts-bframes" in fixtures, "Decode-only B-frame fixture could not be generated")
                        reordered = self.video(name + "-bframes", fixtures["dts-bframes"], encoder, worker, container="mp4",
                            subtitle_expectations=(["mov_text"], ["eng"], [0]), check_picture_origin=True,
                            check_regular_cadence=True, reference_decoder_timing=True)
                        require("dts-h264" in fixtures, "Decode-only H.264 fixture could not be generated")
                        in_order = self.video(name + "-h264", fixtures["dts-h264"], encoder, worker, container="mp4",
                            subtitle_expectations=(["mov_text"], ["eng"], [0]), check_picture_origin=True,
                            check_regular_cadence=True, reference_decoder_timing=True)
                        return {"withSubtitles": with_subtitles, "withoutSubtitles": without_subtitles,
                                "repeatedTimestamps": repeated, "reorderedDecodeOnly": reordered,
                                "inOrderDecodeOnly": in_order}
                    if regression == "uneven-timing":
                        require("uneven" in fixtures, "Uneven timestamp fixture could not be generated")
                        return self.video(name, fixtures["uneven"], encoder, worker, container="mp4")
                    require("fractional" in fixtures, "Fractional timestamp fixture could not be generated")
                    return self.video(name, fixtures["fractional"], encoder, worker, container="mp4")
                suffix = {"subtitle-mux": "mov-text-to-mkv", "fractional-timing": "fractional-to-mp4",
                          "uneven-timing": "uneven-to-mp4", "initial-pictures": "dts-only-to-mp4",
                          "subtitle-overlap": "overlapping-cues-to-mkv", "alac-copy": "alac-to-mkv"}[regression]
                for encoder in encoders:
                    name = f"local-{encoder}-{suffix}"
                    self.report.case(name, lambda n=name, e=encoder: regression_case(n, e))
                    if regression == "subtitle-overlap":
                        filtered_name = f"local-{encoder}-filtered-cues-to-mp4"
                        self.report.case(filtered_name, lambda n=filtered_name, e=encoder: self.subtitle_overlap(n, primary, e, filtered=True))
                    if regression == "alac-copy":
                        for mode in ("native-mp4", "filtered", "remux-noop"):
                            extra_name = f"local-{encoder}-{mode}-alac-copy"
                            self.report.case(extra_name, lambda n=extra_name, e=encoder, m=mode: self.alac_copy(n, primary, e, mode=m))
                if tier == "fleet":
                    for name in missing_workers(self.workers, expected_workers):
                        self.report.case("required-worker-" + name, lambda n=name: (_ for _ in ()).throw(Blocked(f"Required worker {n} is unavailable")))
                    usable = [worker for worker in self.workers if worker["online"] and not worker["revokedAt"]]
                    if not usable:
                        self.report.case("fleet-workers", lambda: (_ for _ in ()).throw(Blocked("No workers paired")))
                    for worker in usable:
                        for encoder in worker["videoEncoders"]:
                            name = f"worker-{worker['id']}-{encoder}-{suffix}"
                            self.report.case(name, lambda n=name, e=encoder, w=worker: regression_case(n, e, w))
                            if regression == "subtitle-overlap":
                                filtered_name = f"worker-{worker['id']}-{encoder}-filtered-cues-to-mp4"
                                self.report.case(filtered_name, lambda n=filtered_name, e=encoder, w=worker: self.subtitle_overlap(n, primary, e, w, filtered=True))
                            if regression == "alac-copy":
                                for mode in ("native-mp4", "filtered", "remux-noop"):
                                    extra_name = f"worker-{worker['id']}-{encoder}-{mode}-alac-copy"
                                    self.report.case(extra_name, lambda n=extra_name, e=encoder, w=worker, m=mode: self.alac_copy(n, primary, e, w, mode=m))
                return self.report.exit_code
            for encoder in encoders:
                if encoder not in available:
                    self.report.case("local-" + encoder, lambda e=encoder: (_ for _ in ()).throw(Blocked(f"Required local encoder {e} is unavailable")))
                    continue
                for variant, fixture in fixtures.items():
                    name = f"local-{encoder}-{variant}"
                    self.report.case(name, lambda n=name, f=fixture, e=encoder: self.video(n, f, e))
                if encoder.endswith(("_qsv", "_nvenc", "_vaapi", "_videotoolbox")):
                    self.report.case(f"local-{encoder}-decode-retry-rejection",
                                     lambda e=encoder: self.hardware_decode_rejection(e, primary))
            self.report.case("local-mov-text-to-mkv", lambda: self.subtitle_mux("local-mov-text-to-mkv", primary))
            for extension in (".mp4", ".mov"):
                self.report.case(f"local-video-itunes-{extension[1:]}", lambda e=extension: self.video_itunes(e))
            self.report.case("local-vmaf-rejection", lambda: self.video("local-vmaf-rejection", primary, reject=True))
            self.report.case("queued-cancellation", lambda: self.cancel(primary))
            self.report.case("running-cancellation", self.cancel_running)
            self.report.case("low-disk-space", lambda: self.disk_guard(primary))
            self.report.case("audio-quality-and-rollback", self.audio)
            self.report.case("image-quality-and-rollback", self.image)
            self.report.case("preview-quality-and-cleanup", lambda: self.preview(primary))
            self.report.case("concurrent-isolation", self.concurrent)
            from .faults import worker_faults
            self.report.case("worker-protocol-faults", lambda: worker_faults(self, primary))
            # Real sidecars must tolerate temporary control-plane unavailability before this
            # scenario is added to fleet runs; the container/native server case stands alone.
            if tier == "smoke":
                self.report.case("abrupt-restart-preserves-queue", lambda: self.restart_queue(primary))
                self.report.case("abrupt-restart-during-soundtrack-selection", self.restart_during_soundtrack_selection)
            if tier != "smoke":
                self.report.case("local-adaptive", lambda: self.video("local-adaptive", primary, strategy="AdaptiveVmaf"))
                self.report.case("calibration-playable-samples", self.calibration)
                if not any(not w["revokedAt"] for w in self.workers):
                    self.report.case("fleet-workers", lambda: (_ for _ in ()).throw(
                        Blocked("No workers paired; a local-only run cannot certify the fleet")))
                self.report.case("workers-reconnect-after-server-restart", self.reconnect_workers)
                for worker in self.workers:
                    if worker["revokedAt"]:
                        continue
                    self.report.case(f"worker-{worker['id']}-unavailable-placement", lambda w=worker: self.unavailable_worker(w, primary))
                    if not worker["videoEncoders"]:
                        self.report.case(f"worker-{worker['id']}-capabilities", lambda w=worker: (_ for _ in ()).throw(Blocked(f"{w['name']} proved no video encoders")))
                    for encoder in worker["videoEncoders"]:
                        if encoder not in MODES:
                            self.report.case(f"worker-{worker['id']}-{encoder}", lambda e=encoder: (_ for _ in ()).throw(Blocked(f"No acceptance scenario for advertised encoder {e}")))
                            continue
                        self.report.case(f"worker-{worker['id']}-{encoder}-running-cancel", lambda w=worker, e=encoder: self.cancel_running(w, e))
                        if encoder.endswith(("_qsv", "_vaapi", "_nvenc", "_videotoolbox")):
                            self.report.case(f"worker-{worker['id']}-{encoder}-gpu-decode", lambda w=worker, e=encoder: self.worker_gpu_decode(w, e, primary))
                        for variant, fixture in fixtures.items():
                            name = f"worker-{worker['id']}-{encoder}-{variant}"
                            self.report.case(name, lambda n=name, f=fixture, e=encoder, w=worker: self.video(n, f, e, w))
                        name = f"worker-{worker['id']}-{encoder}-mov-text-to-mkv"
                        self.report.case(name, lambda n=name, e=encoder, w=worker: self.subtitle_mux(n, primary, e, w))
                        name = f"worker-{worker['id']}-{encoder}-adaptive"
                        self.report.case(name, lambda n=name, e=encoder, w=worker: self.video(n, primary, e, w, strategy="AdaptiveVmaf"))
                        name = f"worker-{worker['id']}-{encoder}-vmaf-rejection"
                        self.report.case(name, lambda n=name, e=encoder, w=worker: self.video(n, primary, e, w, reject=True))
                        name = f"worker-{worker['id']}-{encoder}-audio-gates"
                        self.report.case(name, lambda n=name, e=encoder, w=worker: self.video(n, primary, e, w, audio_gates=True))
                for name in missing_workers(self.api.request("/api/workers"), expected_workers):
                    self.report.case(f"required-worker-{name}", lambda n=name: (_ for _ in ()).throw(Blocked(f"{n} is absent, offline, revoked or has no proved encoder")))
            for cycle in range(soak_cycles):
                for encoder in encoders:
                    name = f"soak-{cycle}-local-{encoder}"
                    self.report.case(name, lambda n=name, e=encoder: self.video(n, primary, e))
                if tier == "fleet":
                    for worker in self.workers:
                        if worker["revokedAt"]:
                            continue
                        for encoder in worker["videoEncoders"]:
                            if encoder not in MODES:
                                continue
                            name = f"soak-{cycle}-worker-{worker['id']}-{encoder}"
                            self.report.case(name, lambda n=name, w=worker, e=encoder: self.video(n, primary, e, w))
                save(self.report.root / f"soak-{cycle}.json", {
                    "queue": self.api.request("/api/queue/status"), "workers": self.api.request("/api/workers"),
                    "freeBytes": shutil.disk_usage(self.root).free})
            for damage in ("black", "drop", "truncate"):
                def negative(kind=damage):
                    output = fixture_dir / f"damaged-{kind}.mkv"
                    self.tools.damaged(primary, output, kind)
                    try:
                        scores = self.tools.measure(primary, output, self.report.root / f"oracle-{kind}")
                    except AssertionError as exc:
                        # Structural failures must be specific, never arbitrary process errors.
                        require(kind in ("drop", "truncate") and "Frame loss" in str(exc), str(exc))
                        return {"expectedFailure": str(exc)}
                    failures = quality_failures(scores, DEFAULT_GATES)
                    require(kind == "black" and failures, "Independent verifier accepted deliberate damage")
                    return {"expectedFailure": failures, "scores": scores}
                self.report.case("oracle-rejects-" + damage, negative)
        finally:
            self.report.case("restore-test-settings", self.restore)
            if tier == "fleet" and expected_workers:
                for name in missing_workers(self.api.request("/api/workers"), expected_workers):
                    self.report.case("required-worker-at-finish-" + name,
                        lambda n=name: (_ for _ in ()).throw(Blocked(f"Required worker {n} is unavailable")))
        return self.report.exit_code
