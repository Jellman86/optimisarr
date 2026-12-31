import importlib.util
from pathlib import Path
import re
import tempfile
import unittest
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[2]
spec = importlib.util.spec_from_file_location('payload', ROOT / 'sidecars/windows/installer/generate_payload.py')
payload = importlib.util.module_from_spec(spec)
spec.loader.exec_module(payload)
NS = {'w': payload.NS}
FETCH_UPSCALERS = (ROOT / 'sidecars/windows/scripts/fetch-upscalers.ps1').read_text(encoding='utf-8')
BUILD = (ROOT / 'sidecars/windows/installer/build.ps1').read_text(encoding='utf-8')


class InstallerPayloadTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        for name in ['runtime/dotnet.exe', 'runtime/shared/10/runtime.dll', 'Optimisarr.Sidecar.Service.dll', 'Optimisarr.Sidecar.Tray.exe', 'Optimisarr.Sidecar.Tray.dll', 'ffmpeg.exe', 'ffprobe.exe']:
            self.add(name)
        self.add('Update-Sidecar.ps1')
        self.add('InstallationHealth.psm1')
        for name in payload.UPSCALERS:
            self.add(name)

    def add(self, name):
        path = self.root / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text('fixture')

    def components(self):
        root = ET.fromstring(payload.generate(self.root))
        return {c.find('w:File', NS).attrib['Source']: c.attrib['Guid'] for c in root.findall('.//w:Component', NS)}

    def test_adding_files_preserves_existing_component_identities(self):
        before = self.components()
        self.add('runtime/new.dll')
        after = self.components()
        self.assertEqual(before, {k: after[k] for k in before})

    def test_service_host_is_authored_once_and_media_tools_are_required(self):
        self.assertFalse(any(k.endswith('dotnet.exe') for k in self.components()))
        (self.root / 'ffprobe.exe').unlink()
        with self.assertRaisesRegex(ValueError, 'Incomplete'):
            payload.generate(self.root)

    def test_symlinks_cannot_smuggle_external_files_into_the_package(self):
        link = self.root / 'external.dll'
        try:
            link.symlink_to(__file__)
        except OSError:
            self.skipTest('Host cannot create symlinks')
        with self.assertRaisesRegex(ValueError, 'symlinks'):
            payload.generate(self.root)

    def test_checked_update_route_cannot_be_omitted_from_the_package(self):
        (self.root / 'InstallationHealth.psm1').unlink()
        with self.assertRaisesRegex(ValueError, 'Incomplete'):
            payload.generate(self.root)

    def test_each_upscaling_engine_needs_its_program_runtime_models_and_licences(self):
        for name in ['realcugan/realcugan-ncnn-vulkan.exe', 'realcugan/vcomp140.dll',
                     'realcugan/models-se/up2x-conservative.param', 'realcugan/models-pro/up3x-no-denoise.bin',
                     'realcugan/models-nose/up2x-no-denoise.bin', 'licenses/realcugan/Real-CUGAN-models-LICENSE',
                     'realesrgan/realesrgan-ncnn-vulkan.exe', 'realesrgan/vcomp140.dll',
                     'realesrgan/models/realesr-animevideov3-x3.bin', 'realesrgan/models/realesrgan-x4plus.bin',
                     'licenses/realesrgan/Real-ESRGAN-LICENSE']:
            with self.subTest(name=name):
                (self.root / name).unlink()
                with self.assertRaisesRegex(ValueError, 'Incomplete.*' + re.escape(name.lower())):
                    payload.generate(self.root)
                self.add(name)
        self.assertIn('$(var.Payload)\\realesrgan\\models\\realesrgan-x4plus.param', self.components())

    def test_the_debug_openmp_runtime_is_never_packaged(self):
        # The Real-ESRGAN archive carries it, and Microsoft does not allow it to be redistributed.
        self.add('realesrgan/VCOMP140D.dll')
        with self.assertRaisesRegex(ValueError, 'vcomp140d.dll'):
            payload.generate(self.root)

    def test_every_model_the_server_can_ask_for_is_required(self):
        core = ROOT / 'src/Optimisarr.Core/SuperResolution'
        drawn = re.findall(r'"(realesr[a-z0-9]*-[a-z0-9-]+)"', (core / 'RealEsrganEngine.cs').read_text(encoding='utf-8'))
        folders = re.findall(r'"(models-[a-z]+)"', (core / 'RealCuganModelCatalog.cs').read_text(encoding='utf-8'))
        self.assertEqual({'realesrgan-ncnn-vulkan', 'realesrgan-x4plus', 'realesrgan-x4plus-anime', 'realesr-animevideov3'}, set(drawn))
        self.assertEqual({'models-se', 'models-pro', 'models-nose'}, set(folders))
        shipped = {name.split('/', 1)[1] for name in payload.UPSCALERS if '/models' in name}
        # Eighteen Real-CUGAN combinations and five Real-ESRGAN ones, each a .param and a .bin.
        self.assertEqual(18 * 2, sum(name.startswith('models-') for name in shipped))
        self.assertEqual(5 * 2, sum(name.startswith('models/') for name in shipped))

    def test_engine_downloads_are_pinned_and_checked_before_they_are_opened(self):
        addresses = re.findall(r"'(https://[^']+\.zip)'", FETCH_UPSCALERS)
        self.assertEqual([
            'https://github.com/nihui/realcugan-ncnn-vulkan/releases/download/20220728/realcugan-ncnn-vulkan-20220728-windows.zip',
            'https://github.com/xinntao/Real-ESRGAN/releases/download/v0.2.5.0/realesrgan-ncnn-vulkan-20220424-windows.zip',
        ], addresses)
        self.assertEqual([
            'C6E08D46C11704B1E3A1ADA9DDD591CB5005F52F132136C8633BA25DEF400E01',
            'ABC02804E17982A3BE33675E4D471E91EA374E65B70167ABC09E31ACB412802D',
        ], re.findall(r"'([0-9A-F]{64})'", FETCH_UPSCALERS))
        self.assertLess(FETCH_UPSCALERS.index('Get-FileHash'), FETCH_UPSCALERS.index('Expand-Archive'))
        self.assertNotRegex(FETCH_UPSCALERS, r'Invoke-Expression|cmd(\.exe)? /c')

    def test_the_installer_build_stages_the_engines_and_says_whose_they_are(self):
        self.assertLess(BUILD.index("scripts\\fetch-upscalers.ps1') -Destination $payload"), BUILD.index('generate_payload.py'))
        for name in ['realcugan-ncnn-vulkan', 'realesrgan-ncnn-vulkan', 'vcomp140.dll', 'licenses/realcugan', 'licenses/realesrgan']:
            self.assertIn(name, BUILD)

    def test_installer_refuses_to_overwrite_a_manually_registered_service(self):
        root = ET.parse(ROOT / 'sidecars/windows/installer/Package.wxs')
        conditions = [item.attrib['Condition'] for item in root.findall('.//w:Launch', NS)]
        self.assertIn('Installed OR WIX_UPGRADE_DETECTED OR NOT EXISTINGSIDECAR', conditions)

    def test_installer_preserves_pairing_and_never_deletes_working_media(self):
        root = ET.parse(ROOT / 'sidecars/windows/installer/Package.wxs')
        directory = root.find('.//w:Component[@Id="PairingDirectory"]', NS)
        self.assertEqual('yes', directory.attrib['Permanent'])
        self.assertIn('D:P', directory.find('.//w:PermissionEx', NS).attrib['Sddl'])
        self.assertEqual([], root.findall('.//w:RemoveFile', NS))
        service = root.find('.//w:ServiceControl[@Id="ControlWorker"]', NS)
        self.assertEqual('both', service.attrib['Stop'])
        self.assertNotIn('Start', service.attrib)

    def test_service_files_install_without_pairing_but_upgrade_start_requires_it(self):
        root = ET.parse(ROOT / 'sidecars/windows/installer/Package.wxs')
        host = root.find('.//w:Component[@Id="ServiceHost"]', NS)
        self.assertNotIn('Condition', host.attrib)
        starters = [component for component in root.findall('.//w:Component', NS)
                    if any('Start' in control.attrib for control in component.findall('w:ServiceControl', NS))]
        self.assertEqual(1, len(starters))
        self.assertEqual('WIX_UPGRADE_DETECTED AND PAIRINGPRESENT', starters[0].attrib['Condition'])
        self.assertEqual('install', starters[0].find('w:ServiceControl', NS).attrib['Start'])
        pairing = root.find('.//w:Property[@Id="PAIRINGPRESENT"]', NS)
        self.assertEqual('yes', pairing.attrib['Secure'])
        self.assertEqual('pairing.dat', pairing.find('.//w:FileSearch', NS).attrib['Name'])


if __name__ == '__main__':
    unittest.main()
