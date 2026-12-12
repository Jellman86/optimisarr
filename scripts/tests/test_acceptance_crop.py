import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import Mock, patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from acceptance.core import Report, sha256
from acceptance.runner import Harness


class CropAcceptanceTests(unittest.TestCase):
    def test_crop_regression_runs_the_generated_positive_and_negative_controls(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            harness = Harness(Mock(), Mock(), root, Report(root / "report"))
            with patch.object(harness, "preflight", return_value=None), patch.object(harness, "configure"), \
                    patch.object(harness, "select_worker"), patch.object(harness, "restore", return_value=None), \
                    patch("acceptance.crop_black_bars.run_case", return_value={}) as run_case:
                harness.run(regression="crop-black-bars")

        self.assertEqual([
            "preflight", "crop-letterboxed-8-bit", "crop-letterboxed-10-bit",
            "crop-letterboxed-12-bit", "crop-letterboxed-hdr-pq", "crop-disabled-10-bit",
            "crop-mixed-framing-10-bit", "restore-test-settings",
        ], [case["name"] for case in harness.report.results])
        self.assertTrue(all(case["status"] == "passed" for case in harness.report.results))
        self.assertEqual(6, run_case.call_count)

    def test_a_verified_candidate_with_wrong_dimensions_cannot_be_replaced(self):
        from acceptance.crop_black_bars import run_case

        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            source = root / "source.mkv"
            source.write_bytes(b"original")
            report = Report(root / "report")
            harness = Mock(root=root, report=report)
            harness.create_job.return_value = {"source": source, "jobId": 1,
                                              "sourceSha256": sha256(source)}
            harness.wait_job.return_value = {"status": "ReadyToReplace", "verificationPassed": True,
                                            "workerName": None, "videoEncoder": "libx265"}
            harness.output.return_value = source
            harness.tools.probe.return_value = {"streams": [{
                "codec_type": "video", "codec_name": "hevc", "pix_fmt": "yuv420p10le",
                "color_range": "tv", "width": 384, "height": 256,
            }]}
            with patch("acceptance.crop_black_bars.make_fixture", return_value=source), \
                    self.assertRaisesRegex(AssertionError, "expected 384x192"):
                run_case(harness, "crop-letterboxed-10-bit", 10, 16)

            harness.replace_restore.assert_not_called()
            harness.tools.measure.assert_not_called()
