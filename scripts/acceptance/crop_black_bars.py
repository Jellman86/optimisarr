"""Qualify black-bar removal against generated, geometrically known sources."""
from __future__ import annotations

import json
import re

from .core import quality_failures, require, save, sha256
from .media import compare_report
from .runner import DEFAULT_GATES


WIDTH = 384
HEIGHT = 256
ACTIVE_HEIGHT = 192
TOP = 24
ACTIVE_RECTANGLE = f"{WIDTH}:{ACTIVE_HEIGHT}:0:{TOP}"
PIXEL_FORMATS = {8: "yuv420p", 10: "yuv420p10le", 12: "yuv420p12le"}
PQ_TAGS = {"color_space": "bt2020nc", "color_primaries": "bt2020", "color_transfer": "smpte2084"}
PQ_FLAGS = ["-colorspace", "bt2020nc", "-color_primaries", "bt2020", "-color_trc", "smpte2084"]


def make_fixture(tools, path, depth, seconds, *, mixed_framing, hdr):
    # The high-frame-rate path uses the established VMAF model that can verify a 12-bit output.
    rate = 48 if depth == 12 else 12
    if mixed_framing:
        source_height = HEIGHT
        bottom = TOP + ACTIVE_HEIGHT
        first_scene = f"color=black:t=fill:enable='lt(t,{seconds / 2})'"
        framing = (f"drawbox=y=0:h={TOP}:{first_scene},"
                   f"drawbox=y={bottom}:h={HEIGHT - bottom}:{first_scene}")
    else:
        source_height = ACTIVE_HEIGHT
        framing = f"pad={WIDTH}:{HEIGHT}:0:{TOP}:black"
    x265 = "lossless=1:pools=2:frame-threads=1"
    if hdr:
        x265 += ":range=limited:colorprim=bt2020:transfer=smpte2084:colormatrix=bt2020nc"
    tools.encode(["-f", "lavfi", "-i", f"testsrc2=size={WIDTH}x{source_height}:rate={rate}:duration={seconds}",
                  "-f", "lavfi", "-i", f"sine=frequency=880:sample_rate=48000:duration={seconds}",
                  "-map", "0:v:0", "-map", "1:a:0", "-vf", f"format={PIXEL_FORMATS[depth]},{framing}",
                  "-c:v", "libx265", "-pix_fmt", PIXEL_FORMATS[depth], "-preset", "ultrafast",
                  "-x265-params", x265,
                  "-color_range", "tv", *(PQ_FLAGS if hdr else []), "-c:a", "flac", tools.path(path)])
    return path


def measure_hdr_picture(tools, reference, candidate, verification):
    before = tools.frame_times(reference, generate_pts=True)
    after = tools.frame_times(candidate)
    require(bool(before) and len(before) == len(after), "HDR crop lost or duplicated pictures")
    require(max(abs(x - y) for x, y in zip(before, after)) <= .003, "HDR crop changed picture cadence")
    require(verification["vmaf"]["measured"] is True, "Application omitted measured HDR quality evidence")
    # Compare the two 10-bit PQ signals against the known crop without using SDR VMAF on HDR.
    graph = ("[0:v]setpts=PTS-STARTPTS[candidate];[1:v]setpts=PTS-STARTPTS[reference];"
             "[candidate][reference]ssim=shortest=1:repeatlast=0")
    log = tools.run(tools.ffmpeg, ["-nostdin", "-hide_banner", "-xerror",
        "-i", tools.path(candidate), "-i", tools.path(reference), "-lavfi", graph,
        "-an", "-f", "null", "-"], include_stderr=True)
    match = re.search(r"\bAll:([0-9.]+)", log)
    require(match and float(match[1]) >= .98, "HDR candidate differs from the known active picture")
    return {"ssim": float(match[1]), "frames": len(before), "appVmaf": verification["vmaf"]["scores"]}


def run_case(harness, name, depth, seconds, *, enabled=True, mixed_framing=False, hdr=False):
    tools = harness.tools
    source = make_fixture(tools, harness.root / "fixtures" / f"{name}.mkv", depth, seconds,
                          mixed_framing=mixed_framing, hdr=hdr)
    source_stream = next(stream for stream in tools.probe(source)["streams"] if stream["codec_type"] == "video")
    require(source_stream["codec_name"] == "hevc" and source_stream["pix_fmt"] == PIXEL_FORMATS[depth]
            and source_stream["color_range"] == "tv"
            and (source_stream["width"], source_stream["height"]) == (WIDTH, HEIGHT),
            "Fixture did not retain its expected depth, limited range, or frame dimensions")
    if hdr:
        require(all(source_stream.get(key) == value for key, value in PQ_TAGS.items()),
                "HDR fixture has incorrect primaries, transfer or matrix")
    overrides = {"cropBlackBars": enabled}
    if hdr:
        overrides["hdrHandling"] = "Preserve"
    case = harness.create_job(name, source, overrides=overrides)
    directory = harness.report.root / name
    job = harness.wait_job(case)
    save(directory / "job.json", job)
    require(sha256(case["source"]) == case["sourceSha256"], "Cropping changed the original before replacement")
    require(job["status"] == "ReadyToReplace" and job["verificationPassed"] is True,
            f"Candidate did not pass application verification: {job['status']}: {job.get('errorMessage')}")
    require(job["workerName"] is None and job["videoEncoder"] == "libx265",
            "The crop regression requires a local HEVC encode")
    candidate = harness.output(case)
    stream = next(stream for stream in tools.probe(candidate)["streams"] if stream["codec_type"] == "video")
    cropped = enabled and not mixed_framing
    expected_height = ACTIVE_HEIGHT if cropped else HEIGHT
    dimensions = stream["width"], stream["height"]
    require(dimensions == (WIDTH, expected_height),
            f"Crop delivered {dimensions[0]}x{dimensions[1]}, expected {WIDTH}x{expected_height}")
    crops = re.findall(r"\bcrop=(\d+:\d+:\d+:\d+)\b", job.get("ffmpegArguments") or "")
    require(crops == ([ACTIVE_RECTANGLE] if cropped else []), "Encode cropped a different rectangle")
    require(stream["codec_name"] == "hevc", "The crop regression delivered a different codec")
    require(stream["pix_fmt"] == PIXEL_FORMATS[depth] and stream["color_range"] == "tv",
            "The crop changed the bit depth, chroma sampling or colour range")
    if hdr:
        require(all(stream.get(key) == value for key, value in PQ_TAGS.items()),
                "HDR crop changed the primaries, transfer or matrix")

    reference = source
    if cropped:
        # Force the independently known active rectangle. Copy audio and keep all decoded pictures.
        # An incorrect crop can pass the application's quality gate against its equally cropped reference.
        reference = directory / "active-picture.mkv"
        tools.encode(["-i", tools.path(source), "-map", "0:v:0", "-map", "0:a:0",
                      "-vf", f"crop={ACTIVE_RECTANGLE}", "-c:v", "ffv1",
                      *(PQ_FLAGS if hdr else []),
                      "-c:a", "copy", tools.path(reference)])
    verification = json.loads(job["verificationReportJson"])
    if hdr:
        scores = measure_hdr_picture(tools, reference, candidate, verification)
    else:
        scores = tools.measure(reference, candidate, directory)
        require(not quality_failures(scores, DEFAULT_GATES), "Independent picture or quality gate failed")
        compare_report(verification, scores)
    harness.replace_restore(case, candidate)
    return {"jobId": case["jobId"], "cropped": cropped, "width": WIDTH, "height": expected_height,
            "sourceBitDepth": depth, "scores": scores, "restoredOriginal": True}


def run(harness, seconds):
    harness.select_worker(None)
    harness.configure(encoderMode="Cpu", hardwareDecode=False)
    for depth in (8, 10, 12):
        name = f"crop-letterboxed-{depth}-bit"
        harness.report.case(name, lambda n=name, d=depth: run_case(harness, n, d, seconds))
    harness.report.case("crop-letterboxed-hdr-pq",
                        lambda: run_case(harness, "crop-letterboxed-hdr-pq", 10, seconds, hdr=True))
    harness.report.case("crop-disabled-10-bit",
                        lambda: run_case(harness, "crop-disabled-10-bit", 10, seconds, enabled=False))
    harness.report.case("crop-mixed-framing-10-bit",
                        lambda: run_case(harness, "crop-mixed-framing-10-bit", 10, seconds, mixed_framing=True))
    return harness.report.exit_code
