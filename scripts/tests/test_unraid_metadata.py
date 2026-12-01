from pathlib import Path
import shutil
import sys
import tempfile
import unittest
import xml.etree.ElementTree as ET

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from check_unraid_metadata import validate

ROOT = Path(__file__).resolve().parents[2]


class UnraidMetadataTests(unittest.TestCase):
    def test_repository_template_matches_the_container_contract(self):
        self.assertEqual([], validate(ROOT))

    def test_detects_development_image_in_the_release_listing(self):
        self.check_mutation('Repository', 'ghcr.io/jellman86/optimisarr:dev', 'release image')

    def test_detects_profile_and_application_icon_drift(self):
        self.check_mutation('Icon', 'https://example.org/old.png', 'icon')

    def test_detects_port_mapping_that_breaks_the_webui(self):
        self.check_mutation("Config[@Type='Port']", None, 'port', attribute=('Target', '8788'))

    def test_detects_template_drifting_from_the_worker_default(self):
        self.check_mutation("Config[@Target='OPTIMISARR_EXPERIMENTAL_REMOTE_WORKERS']", 'false', 'disable control')

    def test_detects_work_directory_outside_the_storage_mapping(self):
        self.check_mutation("Config[@Target='OPTIMISARR_WORK_DIR']", '/work', 'storage root')

    def test_detects_a_sidecar_template_using_the_server_image(self):
        self.check_mutation('Repository', 'ghcr.io/jellman86/optimisarr:latest', 'sidecar release image',
                            template='unraid/optimisarr-sidecar.xml')

    def test_detects_a_sidecar_template_pointing_at_another_template_url(self):
        self.check_mutation('TemplateURL', 'https://example.org/sidecar.xml', 'Sidecar TemplateURL',
                            template='unraid/optimisarr-sidecar.xml')

    def test_detects_a_sidecar_port_that_breaks_the_pairing_page(self):
        self.check_mutation("Config[@Type='Port']", None, 'sidecar port', attribute=('Target', '8787'),
                            template='unraid/optimisarr-sidecar.xml')

    def test_detects_a_sidecar_template_without_persistent_pairing_state(self):
        self.check_mutation("Config[@Target='/config']", None, 'sidecar config and work', attribute=('Target', '/state'),
                            template='unraid/optimisarr-sidecar.xml')

    def test_detects_a_shipped_sidecar_pairing_code(self):
        self.check_mutation("Config[@Target='OPTIMISARR_PAIRING_CODE']", '12345678', 'pairing code',
                            template='unraid/optimisarr-sidecar.xml')

    def test_detects_a_sidecar_variable_the_worker_does_not_read(self):
        self.check_mutation("Config[@Target='OPTIMISARR_CONCURRENCY']", None, 'variable the worker reads',
                            attribute=('Target', 'OPTIMISARR_SIDECAR_CONCURRENCY'),
                            template='unraid/optimisarr-sidecar.xml')

    def test_detects_a_sidecar_work_folder_inside_its_config_folder(self):
        self.check_mutation("Config[@Target='/work']", None, 'inside its config folder',
                            attribute=('Default', '/mnt/user/appdata/optimisarr-sidecar/work'),
                            template='unraid/optimisarr-sidecar.xml')

    def test_detects_a_sidecar_image_that_moved_its_work_folder(self):
        self.check_mutation(None, None, '/work', dockerfile=('OPTIMISARR_SIDECAR_WORK=/work', 'OPTIMISARR_SIDECAR_WORK=/scratch'))

    def test_detects_a_sidecar_image_without_the_pairing_page(self):
        self.check_mutation(None, None, 'pairing page', dockerfile=('OPTIMISARR_WEB_ENABLED=true', 'OPTIMISARR_WEB_ENABLED=false'))

    def check_mutation(self, tag, value, expected, attribute=None, template='unraid/optimisarr.xml', dockerfile=None):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            for name in ['unraid', 'web/public', 'docs/images', 'docs/setup']:
                (root / name).mkdir(parents=True, exist_ok=True)
            for name in ['unraid/optimisarr.xml', 'unraid/optimisarr-sidecar.xml', 'ca_profile.xml',
                         'web/public/favicon-192.png',
                         'docs/images/optimisarr-dashboard-dark.png', 'docs/images/optimisarr-queue-dark.png',
                         'docs/images/optimisarr-sidecar-linux-pairing-dark.png',
                         'docs/setup/unraid.md', 'docs/setup/linux-sidecar.md', 'LICENSE', 'Dockerfile']:
                shutil.copyfile(ROOT / name, root / name)
            shutil.copytree(ROOT / 'sidecars/linux/src', root / 'sidecars/linux/src',
                            ignore=shutil.ignore_patterns('bin', 'obj'))
            if dockerfile:
                text = (root / 'Dockerfile').read_text()
                self.assertIn(dockerfile[0], text)
                (root / 'Dockerfile').write_text(text.replace(dockerfile[0], dockerfile[1]))
            else:
                tree = ET.parse(root / template)
                node = tree.find(tag)
                self.assertIsNotNone(node, tag)
                if attribute:
                    node.set(*attribute)
                else:
                    node.text = value
                tree.write(root / template)
            self.assertTrue(any(expected in error for error in validate(root)), validate(root))
