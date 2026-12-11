import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import Mock, patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from acceptance.core import sha256
from acceptance.interactive import check_job
from acceptance.media import Tools
from acceptance.runner import Harness


class InteractiveAcceptanceTests(unittest.TestCase):
    def setUp(self):
        self.root = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        self.work = self.root / "work"
        self.work.mkdir()
        self.reference = self.work / "reference.mkv"
        self.reference.write_bytes(b"reference")
        self.candidate = self.work / "candidate.mkv"
        self.candidate.write_bytes(b"candidate")
        self.worker = {"id": 42}

    def check(self, tools, *, reference, candidate):
        api = Mock()
        api.request.return_value = []
        harness = Harness(api, tools, self.root, Mock())
        row = {"Id": 7, "Status": "Completed", "Type": "Preview", "VideoEncoder": "libx265",
               "SourceSha256": sha256(self.reference), "WorkOutputPath": candidate,
               "VerificationReportJson": json.dumps({"checks": [], "context": {"verificationLocation": "Worker"}})}
        lease = {"WorkerId": 42, "VerificationContractJson": "{}", "VerificationEvidenceJson": "{}",
                 "VerificationWorkJson": json.dumps({"workerSample": {"path": reference,
                                                                      "bytes": self.reference.stat().st_size}})}
        with patch("acceptance.interactive.rows", return_value=[lease]):
            return check_job(harness, row, "libx265", self.worker)

    def test_worker_samples_resolve_to_owned_host_files_for_container_and_native_servers(self):
        for container in ("isolated-server", None):
            with self.subTest(container=container):
                tools = Tools("ffmpeg", "ffprobe", container=container, root=self.root)
                tools.measure = Mock(return_value={"frames": 15})
                result = self.check(tools, reference=tools.path(self.reference), candidate=tools.path(self.candidate))
                tools.measure.assert_called_once_with(self.reference, self.candidate, self.root / "interactive-oracle-7")
                self.assertEqual({"frames": 15}, result["oracle"])

    def test_container_sample_paths_cannot_escape_the_owned_workspace(self):
        outside_work = self.root / "outside.mkv"
        outside_work.write_bytes(b"unrelated")
        (self.work / "link.mkv").symlink_to(outside_work)
        tools = Tools("ffmpeg", "ffprobe", container="isolated-server", root=self.root)
        tools.measure = Mock()
        for invalid in ("/other/work/outside.mkv", "/acceptance/work/../outside.mkv",
                        "/acceptance/work/link.mkv", "/acceptance/work"):
            for key in ("reference", "candidate"):
                with self.subTest(path=invalid, role=key):
                    paths = {"reference": "/acceptance/work/reference.mkv", "candidate": "/acceptance/work/candidate.mkv"}
                    paths[key] = invalid
                    with self.assertRaisesRegex(AssertionError, "escapes test root"):
                        self.check(tools, **paths)
        tools.measure.assert_not_called()
