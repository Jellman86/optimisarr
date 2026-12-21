import copy
from pathlib import Path
import sys
import unittest
sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from acceptance.diagnostics import validate_job_logs


class JobLogAcceptanceTests(unittest.TestCase):
    def sample(self):
        job_pages = [{
            'jobId': 1,
            'relativePath': 'Holiday Film (2026).mkv',
            'page': {
                'state': 'Available',
                'entries': [
                    {'source': 'Server', 'text': 'Queued: Eligible for optimisation'},
                    {'source': 'acceptance-linux-libx265', 'text': 'Encoding with libx265'},
                ],
            },
        }]
        hidden_pages = [{
            'jobId': 1,
            'relativePath': 'Holiday Film (2026).mkv',
            'page': {
                'state': 'Available',
                'entries': [
                    {'source': 'Server', 'text': 'Queued [file].mkv'},
                    {'source': 'acceptance-linux-libx265', 'text': 'Encoding [file].mkv'},
                ],
            },
        }]
        server_page = {'state': 'Available', 'entries': [{'source': 'Server', 'text': 'Ready'}]}
        return job_pages, hidden_pages, server_page

    def test_valid_job_and_sidecar_logs_are_accepted(self):
        job_pages, hidden_pages, server_page = self.sample()
        summary = validate_job_logs(job_pages, hidden_pages, server_page, require_sidecar=True, token='secret-token-value')
        self.assertEqual(1, summary['sidecarEntries'])
        self.assertEqual(1, summary['serverEntries'])

    def test_missing_sidecar_lines_leaked_name_or_leaked_token_fails(self):
        job_pages, hidden_pages, server_page = self.sample()

        no_sidecar = copy.deepcopy(job_pages)
        no_sidecar[0]['page']['entries'] = [no_sidecar[0]['page']['entries'][0]]
        with self.assertRaises(AssertionError):
            validate_job_logs(no_sidecar, hidden_pages, server_page, require_sidecar=True)

        leaked_name = copy.deepcopy(hidden_pages)
        leaked_name[0]['page']['entries'][0]['text'] = 'Queued Holiday Film (2026).mkv'
        with self.assertRaises(AssertionError):
            validate_job_logs(job_pages, leaked_name, server_page, require_sidecar=True)

        leaked_token = copy.deepcopy(job_pages)
        leaked_token[0]['page']['entries'][0]['text'] = 'Using secret-token-value'
        with self.assertRaises(AssertionError):
            validate_job_logs(leaked_token, hidden_pages, server_page, require_sidecar=True, token='secret-token-value')


if __name__ == '__main__':
    unittest.main()
