"""Synthetic fixtures exercise native decoding and metric coverage without private media."""
import binascii
import json
import math
import shutil
from pathlib import Path
import struct
import subprocess
import sys
import tempfile
import unittest
import zlib

TOOL = sys.argv.pop(1)


def chunk(kind, data):
    return struct.pack('>I', len(data)) + kind + data + struct.pack('>I', binascii.crc32(kind + data) & 0xffffffff)


def png(path, damaged=False, alpha=False, extra=b'', width=96, height=64, depth=8, grey=False):
    rows = bytearray()
    for y in range(height):
        rows.append(0)
        for x in range(width):
            values = [x * 255 // width, y * 255 // height, (x * 13 + y * 7) % 256]
            if damaged:
                values = [0, 0, 0]
            if alpha:
                values.append(x * 255 // width)
            if grey:
                values = values[:1]
            for value in values:
                rows.extend(bytes([value]) if depth == 8 else struct.pack('>H', value * 257))
    path.write_bytes(b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', width, height, depth, 6 if alpha else 0 if grey else 2, 0, 0, 0))
                     + extra + chunk(b'IDAT', zlib.compress(rows)) + chunk(b'IEND', b''))


def para(*values):
    return b'para\0\0\0\0\0\3\0\0' + b''.join(struct.pack('>i', round(v * 65536)) for v in values)


def curv_entries(entries):
    return b'curv\0\0\0\0' + struct.pack('>I', len(entries)) + b''.join(struct.pack('>H', value) for value in entries)


def table(curve, entries=1024):
    return curv_entries([round(65535 * curve(i / (entries - 1))) for i in range(entries)])


def srgb_eotf(signal):
    return signal / 12.92 if signal <= 0.04045 else ((signal + 0.055) / 1.055) ** 2.4


def pq(signal):
    m1, m2, c1, c2, c3 = 2610 / 16384, 2523 / 32, 3424 / 4096, 2413 / 128, 2392 / 128
    power = signal ** (1 / m2)
    return (max(power - c1, 0) / (c2 - c3 * power)) ** (1 / m1)


def hlg(signal):
    a, b, c = 0.17883277, 0.28466892, 0.55991073
    return signal ** 2 / 3 if signal <= 0.5 else (math.exp((signal - c) / a) + b) / 12


D50 = (0xf6d6 / 65536, 1.0, 0xd32d / 65536)
SRGB_COLORANTS = ((0.43607, 0.22249, 0.01392), (0.38515, 0.71687, 0.09708), (0.14307, 0.06061, 0.71410))
SRGB_CURVE = para(2.39999, 0.94786, 0.05214, 0.07739, 0.04045)
# The Display P3 profile Apple shipped in 2015, in years of iPhone photos, rounds the same curve.
ROUNDED_SRGB_CURVE = para(2.39999, 0.948, 0.052, 0.077, 0.039)


def profile(space, colour_tags, connection=b'XYZ '):
    def text(value):
        return b'mluc\0\0\0\0\0\0\0\1\0\0\0\x0cenUS' + struct.pack('>II', len(value) * 2, 28) + value.encode('utf-16-be')
    tags = [(b'desc', text('Synthetic')), (b'cprt', text('Public domain')), (b'wtpt', xyz(*D50)), *colour_tags]
    offset, directory, body = 132 + 12 * len(tags), b'', b''
    for name, data in tags:
        directory += struct.pack('>4sII', name, offset + len(body), len(data))
        body += data + b'\0' * (-len(data) % 4)
    header = (struct.pack('>I4sI4s4s4s6H4s', offset + len(body), b'\0' * 4, 0x04000000, b'mntr', space, connection,
                          2015, 1, 1, 0, 0, 0, b'acsp') + b'\0' * 28
              + b''.join(struct.pack('>i', round(v * 65536)) for v in D50))
    return header.ljust(128, b'\0') + struct.pack('>I', len(tags)) + directory + body


def xyz(*values):
    return b'XYZ \0\0\0\0' + b''.join(struct.pack('>i', round(v * 65536)) for v in values)


def display_p3(curve, extra=(), blue=None, primaries=1.0, colorants=((0.51512, 0.2412, -0.00105), (0.29198, 0.69225, 0.04189), (0.1571, 0.06657, 0.78407))):
    adaptation = (1.04788, 0.02292, -0.0502, 0.02959, 0.99048, -0.01706, -0.00923, 0.01508, 0.75168)
    return profile(b'RGB ', [(b'chad', b'sf32' + xyz(*adaptation)[4:]),
                             *((name, xyz(*(v * primaries for v in values)))
                               for name, values in zip((b'rXYZ', b'gXYZ', b'bXYZ'), colorants)),
                             (b'rTRC', curve), (b'gTRC', curve), (b'bTRC', blue or curve), *extra])


def cicp(primaries, transfer, matrix=0, full_range=1):
    """Names the colours by number: primaries 1 is sRGB and 12 Display P3, transfer 13 is sRGB and 16 PQ."""
    return b'cicp', b'cicp\0\0\0\0' + bytes((primaries, transfer, matrix, full_range))


def grey(curve, connection=b'XYZ ', extra=()):
    return profile(b'GRAY', [(b'kTRC', curve), *extra], connection)


def lookup_table(curve):
    """A complete 8-bit A2B0 table with a 2-point grid, so nothing but the tag can refuse it."""
    entries = bytes(round(255 * curve(i / 255)) for i in range(256))
    grid = b''.join(bytes(round(255 * v) for v in (r, g, b)) for r in (0, 1) for g in (0, 1) for b in (0, 1))
    return (b'mft1\0\0\0\0\3\3\2\0' + b''.join(struct.pack('>i', 65536 * (i % 4 == 0)) for i in range(9))
            + entries * 3 + grid + bytes(range(256)) * 3)


def iccp(profile):
    return chunk(b'iCCP', b'profile\0\0' + zlib.compress(profile))


class NativeImageQualityTests(unittest.TestCase):
    def setUp(self):
        self.root = tempfile.TemporaryDirectory(prefix='image metric ü ')
        self.addCleanup(self.root.cleanup)
        self.reference = Path(self.root.name) / "reference '[ ü.png"
        self.candidate = Path(self.root.name) / 'candidate.png'
        png(self.reference)
        png(self.candidate)

    def measure(self, success=True):
        result = subprocess.run([TOOL, str(self.reference), str(self.candidate)], capture_output=True, text=True, timeout=30)
        # A refusal ends with its reason and exit code 1. Any other code means the tool crashed.
        self.assertEqual(result.returncode, 0 if success else 1, result.stderr)
        self.assertNotIn('terminating', result.stderr)
        if success:
            value = json.loads(result.stdout)
            self.assertEqual(value['metric'], 'ssimulacra2')
            self.assertEqual(value['revision'], 'a7a9c787341cf703dede03c2009fa460cae5e5df')
            self.assertEqual(value['preparation'], 'sdr-srgb-native-still-v1')
            return value
        self.assertFalse(result.stdout.strip(), result.stdout)
        return result.stderr

    def test_identity_and_deliberate_damage(self):
        self.assertAlmostEqual(self.measure()['score'], 100, places=6)
        png(self.candidate, damaged=True)
        self.assertLess(self.measure()['score'], 50)

    def test_transparency_is_measured_on_two_backgrounds_and_alpha_compared_separately(self):
        png(self.reference, alpha=True)
        png(self.candidate, alpha=True)
        value = self.measure()
        self.assertEqual(len(value['backgroundScores']), 2)
        self.assertEqual(value['maximumAlphaError'], 0)
        png(self.candidate)
        self.assertGreater(self.measure()['maximumAlphaError'], 0.9)

    def test_depth_animation_dimensions_and_bad_metadata_are_unavailable(self):
        for options in [dict(depth=16), dict(width=97), dict(width=7),
                        dict(extra=chunk(b'acTL', struct.pack('>II', 1, 0))),
                        dict(extra=chunk(b'eXIf', b'invalid metadata')),
                        dict(extra=chunk(b'eXIf', b'II\x2a\x00\x08\x00\x00\x00\x01\x00\x12\x01\x03\x00\x01\x00\x00\x00\x09\x00\x00\x00\x00\x00\x00\x00')),
                        dict(extra=chunk(b'eXIf', b'II\x2a\x00\x08\x00\x00\x00\x01\x00\x12\x01\x03\x00\x01\x00\x00\x00\x00\x00\x00\x00\x00\x00\x00\x00'))]:
            with self.subTest(options=options):
                png(self.candidate, **options)
                self.measure(success=False)

    def test_malformed_input_cannot_produce_a_score(self):
        self.candidate.write_bytes(b'not an image')
        self.measure(success=False)

    def test_jpeg_webp_and_embedded_srgb_profiles(self):
        fixtures = Path(__file__).with_name('fixtures')
        for name in ['colour.jpg', 'colour.webp', 'icc.jpg', 'icc.webp', 'alpha.webp']:
            with self.subTest(name=name):
                shutil.copyfile(fixtures / name, self.reference)
                shutil.copyfile(fixtures / name, self.candidate)
                self.assertAlmostEqual(self.measure()['score'], 100, places=6)
        for name in ['bad-icc.jpg', 'bad-icc.webp', 'animated.webp']:
            with self.subTest(name=name):
                shutil.copyfile(fixtures / name, self.candidate)
                self.measure(success=False)

    def test_exif_orientations_normalise_upright_for_jpeg_webp_and_png(self):
        fixtures = Path(__file__).with_name('fixtures')
        # rotated.jpg/webp are coded 96x64 with EXIF orientation 6 (Rotate 90 CW) -> 64x96 upright.
        # Comparing against unrotated 96x64 reference still fails with mismatched dimensions.
        for name in ['rotated.jpg', 'rotated.webp']:
            with self.subTest(mismatch=name):
                png(self.reference)
                shutil.copyfile(fixtures / name, self.candidate)
                self.measure(success=False)
            with self.subTest(self_match=name):
                shutil.copyfile(fixtures / name, self.reference)
                shutil.copyfile(fixtures / name, self.candidate)
                value = self.measure()
                self.assertEqual((value['width'], value['height']), (64, 96))
                self.assertAlmostEqual(value['score'], 100, places=6)

        # Verify all 8 EXIF orientations map coded pixels to exact upright display coordinates.
        w, h = 48, 32
        base = [[(x * 255 // w, y * 255 // h, (x * 17 + y * 11) % 256) for x in range(w)] for y in range(h)]

        def write_grid(path, grid, extra=b''):
            gh, gw = len(grid), len(grid[0])
            rows = bytearray()
            for row in grid:
                rows.append(0)
                for r, g, b in row:
                    rows.extend((r, g, b))
            path.write_bytes(b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', gw, gh, 8, 2, 0, 0, 0))
                             + extra + chunk(b'IDAT', zlib.compress(rows)) + chunk(b'IEND', b''))

        def orient_grid(grid, orientation):
            gh, gw = len(grid), len(grid[0])
            nw, nh = (gh, gw) if orientation >= 5 else (gw, gh)
            out = [[(0, 0, 0)] * nw for _ in range(nh)]
            for y in range(gh):
                for x in range(gw):
                    if orientation == 1: nx, ny = x, y
                    elif orientation == 2: nx, ny = gw - 1 - x, y
                    elif orientation == 3: nx, ny = gw - 1 - x, gh - 1 - y
                    elif orientation == 4: nx, ny = x, gh - 1 - y
                    elif orientation == 5: nx, ny = y, x
                    elif orientation == 6: nx, ny = gh - 1 - y, x
                    elif orientation == 7: nx, ny = gh - 1 - y, gw - 1 - x
                    elif orientation == 8: nx, ny = y, gw - 1 - x
                    out[ny][nx] = grid[y][x]
            return out

        for orientation in range(1, 9):
            with self.subTest(orientation=orientation):
                exif = b'II\x2a\x00\x08\x00\x00\x00\x01\x00\x12\x01\x03\x00\x01\x00\x00\x00' + struct.pack('<H', orientation) + b'\x00\x00\x00\x00\x00\x00'
                write_grid(self.reference, base, extra=chunk(b'eXIf', exif))
                upright = orient_grid(base, orientation)
                write_grid(self.candidate, upright)
                value = self.measure()
                self.assertEqual((value['width'], value['height']), (len(upright[0]), len(upright)))
                self.assertAlmostEqual(value['score'], 100, places=6)

    @unittest.skipUnless(sys.platform == 'win32', 'Windows extended-length paths')
    def test_long_unicode_paths_are_measured_without_changing_machine_policy(self):
        root = Path(self.root.name)
        directory = root
        while len(str(directory.relative_to(root))) < 300:
            directory /= 'image assessment 日本語 ' + 'x' * 24
        extended = Path('\\\\?\\' + str(directory))
        extended.mkdir(parents=True)
        self.addCleanup(shutil.rmtree, Path('\\\\?\\' + str(root)))
        fixture = Path(__file__).with_name('fixtures') / 'colour.webp'
        names = ['reference 日本語.webp', 'candidate.webp']
        for name in names:
            shutil.copyfile(fixture, extended / name)

        for form in ('absolute', 'relative', 'extended', 'unc', 'extended-unc'):
            with self.subTest(form=form):
                share = '\\\\localhost\\' + directory.drive[0] + '$'
                if form in ('unc', 'extended-unc') and not Path(share).is_dir():
                    self.skipTest('Loopback administrative share is unavailable')

                def argument(name):
                    if form == 'extended':
                        return str(extended / name)
                    if form in ('unc', 'extended-unc'):
                        path = share + str(directory)[len(directory.drive):] + '\\' + name
                        return '\\\\?\\UNC\\' + path[2:] if form == 'extended-unc' else path
                    path = directory / name
                    return str(path.relative_to(root) if form == 'relative' else path)

                result = subprocess.run([TOOL, *map(argument, names)], cwd=root, capture_output=True, text=True, timeout=30)
                self.assertEqual(result.returncode, 0, result.stderr)
                self.assertAlmostEqual(json.loads(result.stdout)['score'], 100, places=6)
                for name in names:
                    self.assertEqual((extended / name).read_bytes(), fixture.read_bytes())

    @unittest.skipUnless(sys.platform == 'win32', 'Windows extended-length paths')
    def test_the_longest_ordinary_path_and_the_next_one_are_both_measured(self):
        root = Path(self.root.name)
        self.addCleanup(shutil.rmtree, Path('\\\\?\\' + str(root)))
        directory = root / ('d' * 100)
        directory.mkdir()
        fixture = Path(__file__).with_name('fixtures') / 'colour.webp'
        shutil.copyfile(fixture, self.reference)
        for length in (259, 260):
            with self.subTest(length=length):
                name = 'c' * (length - len(str(directory)) - len('\\.webp')) + '.webp'
                candidate = str(directory / name)
                self.assertEqual(len(candidate), length)
                shutil.copyfile(fixture, '\\\\?\\' + candidate)
                result = subprocess.run([TOOL, str(self.reference), candidate], capture_output=True, text=True, timeout=30)
                self.assertEqual(result.returncode, 0, result.stderr)

    def test_pinned_codec_and_metric_parity(self):
        for name, expected in [('colour.jpg', 44.7604820629), ('colour.webp', 43.035274496)]:
            with self.subTest(name=name):
                shutil.copyfile(Path(__file__).with_name('fixtures') / name, self.candidate)
                self.assertAlmostEqual(self.measure()['score'], expected, delta=0.005)

    def test_a_jpeg_is_measured_whichever_segment_it_starts_with(self):
        # FFmpeg starts a JPEG with its comment when the source has no colour profile or pixel
        # aspect; other encoders start with a Photoshop segment or a Huffman table.
        jpeg = (Path(__file__).with_name('fixtures') / 'colour.jpg').read_bytes()
        self.assertEqual(jpeg[2:4], b'\xff\xe0')
        bare = jpeg[:2] + jpeg[4 + struct.unpack('>H', jpeg[4:6])[0]:]
        for name, start in [('comment', b'\xff\xfe\0\x10Lavc62.11.103\0'), ('photoshop', b'\xff\xed\0\4ab'),
                            ('fill byte', b'\xff\xff\xfe\0\4ab')]:
            with self.subTest(start=name):
                self.candidate.write_bytes(bare[:2] + start + bare[2:])
                self.assertAlmostEqual(self.measure()['score'], 44.7604820629, delta=0.005)
        self.candidate.write_bytes(bare[:2] + b'not a marker' + bare[2:])
        self.measure(success=False)

    def damaged_score(self, profile):
        extra = iccp(profile)
        png(self.reference, extra=extra)
        png(self.candidate, extra=extra)
        self.assertAlmostEqual(self.measure()['score'], 100, places=6)
        shutil.copyfile(Path(__file__).with_name('fixtures') / 'colour.jpg', self.candidate)
        return self.measure()['score']

    def test_old_and_new_iphone_display_p3_photos_score_alike(self):
        self.assertAlmostEqual(self.damaged_score(display_p3(ROUNDED_SRGB_CURVE)),
                               self.damaged_score(display_p3(SRGB_CURVE)), delta=0.05)

    def test_an_sdr_curve_without_a_name_is_measured(self):
        named = self.damaged_score(display_p3(b'curv\0\0\0\0\0\0\0\1\x02\x33'))
        self.assertAlmostEqual(self.damaged_score(display_p3(table(lambda x: x ** (0x233 / 256)))), named, delta=0.05)
        self.damaged_score(display_p3(table(lambda x: ((100 * x + 16) / 116) ** 3 if x > 0.08 else 100 * x / 903.3)))

    def test_a_grey_photo_with_an_unnamed_sdr_curve_is_measured(self):
        extra = iccp(grey(table(lambda x: x ** 1.75)))
        png(self.reference, extra=extra, grey=True)
        png(self.candidate, extra=extra, grey=True)
        self.assertAlmostEqual(self.measure()['score'], 100, places=6)
        png(self.candidate, damaged=True, extra=extra, grey=True)
        self.assertLess(self.measure()['score'], 50)

    def assert_unavailable(self, profiles, **options):
        """A ruined candidate is used, so a refusal that is missing shows up as a score."""
        for name, damaged in profiles:
            with self.subTest(profile=name):
                png(self.reference, extra=iccp(damaged), **options)
                png(self.candidate, damaged=True, extra=iccp(damaged), **options)
                self.measure(success=False)

    def test_a_profile_that_could_be_hdr_stays_unavailable(self):
        gamma = table(lambda x: x ** 2.2)
        self.assert_unavailable([
            ('PQ table', display_p3(table(pq))),
            ('HLG table', display_p3(table(hlg))),
            ('PQ cut off at 100 nits', display_p3(table(lambda x: min(1, pq(x) * 100)))),
            ('PQ in one channel', display_p3(gamma, blue=table(pq))),
            ('declared PQ', display_p3(ROUNDED_SRGB_CURVE, [cicp(9, 16, matrix=9, full_range=0)])),
            ('PQ lookup table', display_p3(gamma, [(b'A2B0', lookup_table(pq))]))])
        self.assert_unavailable([('grey PQ', grey(table(pq))), ('grey lightness', grey(gamma, b'Lab '))], grey=True)

    def test_a_damaged_profile_cannot_hide_a_ruined_picture(self):
        gamma = lambda x: x ** 2.2
        # Rises only at the 32 evenly spaced points k/32 and stays flat at every 8-bit pixel value j/255.
        n_32k = 32767
        only_32_steps = [32768] * n_32k
        only_32_steps[0], only_32_steps[-1] = 0, 65535
        for step in range(1, 32):
            centre = round(step * (n_32k - 1) / 32)
            for delta in (-1, 0, 1):
                only_32_steps[centre + delta] = 32768 + step * 2
        # Matches sRGB only at the five levels libjxl samples per channel, and stays flat elsewhere.
        n_5lvl = 4001
        five_level_srgb = [32768] * n_5lvl
        five_level_srgb[0], five_level_srgb[-1] = 0, 65535
        for level in (0.001, 0.201, 0.401, 0.601, 0.801):
            centre = round(level * (n_5lvl - 1))
            value = round(65535 * srgb_eotf(level))
            for delta in (-1, 0, 1):
                five_level_srgb[centre + delta] = value
        # Jumps to nearly half light at pixel 1, then creeps up at a quarter of the reference slope.
        cliff_steps = [0.25 * min((i + 1) / 255 - i / 255, ((i + 1) / 255) ** 3 - (i / 255) ** 3) for i in range(255)]
        cliff = [0.0]
        for step in cliff_steps:
            cliff.append(cliff[-1] + step)
        offset = 0.52 - 0.5 * (cliff[127] + cliff[128])
        cliff_curve = curv_entries([0, *(round(65535 * min(1.0, max(0.0, offset + cliff[i]))) for i in range(1, 255)), 65535])
        self.assert_unavailable([
            ('flat white curve', display_p3(table(lambda x: 1))),
            ('flat grey curve', display_p3(table(lambda x: 0.5))),
            ('nearly flat curve', display_p3(table(lambda x: 0.5 + x / 100))),
            ('single-entry gamma 1/256', display_p3(b'curv\0\0\0\0\0\0\0\1\0\1')),
            ('gamma 0.02', display_p3(table(lambda x: x ** 0.02))),
            ('33-entry nearly flat table', display_p3(curv_entries([0, *(32768 + i for i in range(31)), 65535]))),
            ('32767-entry table rising only at 32 steps', display_p3(curv_entries(only_32_steps))),
            ('Display P3 five-level sRGB mimic', display_p3(curv_entries(five_level_srgb))),
            ('sRGB five-level mimic', display_p3(curv_entries(five_level_srgb), colorants=SRGB_COLORANTS)),
            ('upside-down curve', display_p3(table(lambda x: 1 - x))),
            ('clipped curve', display_p3(table(lambda x: min(1, 2 * gamma(x))))),
            ('dim white', display_p3(table(lambda x: 0.9 * gamma(x)))),
            ('raised black', display_p3(table(lambda x: 0.1 + 0.9 * gamma(x)))),
            ('cliff jump at black', display_p3(cliff_curve)),
            ('tiny primaries', display_p3(ROUNDED_SRGB_CURVE, primaries=0.001)),
            ('half-size primaries', display_p3(ROUNDED_SRGB_CURVE, primaries=0.5)),
            ('negative primaries', display_p3(ROUNDED_SRGB_CURVE, primaries=-1)),
            ('HLG clipped at its own white', display_p3(table(lambda x: min(1, hlg(x) / hlg(0.75))))),
            ('curve clipped from three quarters', display_p3(table(lambda x: min(1, gamma(x / 0.76))))),
            ('staircase', display_p3(table(lambda x: gamma(math.floor(x * 8) / 8)))),
            ('32-step staircase', display_p3(table(lambda x: gamma(math.floor(x * 32) / 32)))),
            ('three equal primaries', display_p3(ROUNDED_SRGB_CURVE, colorants=(tuple(v / 3 for v in D50),) * 3))])
        self.assert_unavailable([('flat grey-scale curve', grey(table(lambda x: 1)))], grey=True)

    def test_a_cicp_tag_cannot_vouch_for_what_the_profile_does(self):
        named_p3, named_srgb = cicp(12, 13), cicp(1, 13)
        black, flat = lookup_table(lambda x: 0), table(lambda x: 0.5)
        self.assert_unavailable([
            ('black lookup table', display_p3(SRGB_CURVE, [named_p3, (b'A2B0', black)])),
            ('flat curves', display_p3(flat, [named_p3])),
            ('tiny primaries', display_p3(SRGB_CURVE, [named_p3], primaries=0.001)),
            ('PQ curves named sRGB', display_p3(table(pq), [named_srgb])),
            ('PQ curves', display_p3(table(pq), [named_p3])),
            ('HLG curves', display_p3(table(hlg), [named_p3])),
            ('PQ named beside sRGB curves', display_p3(SRGB_CURVE, [cicp(9, 16, matrix=9, full_range=0)])),
            ('HLG named beside sRGB curves', display_p3(SRGB_CURVE, [cicp(9, 18, matrix=9, full_range=0)])),
            ('cut short', display_p3(SRGB_CURVE, [(b'cicp', named_p3[1][:8])])),
            ('oversized cicp tag', display_p3(SRGB_CURVE, [(b'cicp', named_p3[1] + b'\0\0\0\0')])),
            ('wrong cicp tag type', display_p3(SRGB_CURVE, [(b'cicp', b'text\0\0\0\0\1\x0d\0\1')]))])
        self.assert_unavailable([
            ('grey PQ cicp', grey(SRGB_CURVE, extra=[cicp(9, 16, matrix=9, full_range=0)]))], grey=True)
        # A tagged grey profile must reach the grey curve check rather than fail in pixel conversion.
        png(self.reference, extra=iccp(grey(flat, extra=[named_srgb])), grey=True)
        png(self.candidate, damaged=True, extra=iccp(grey(flat, extra=[named_srgb])), grey=True)
        stderr = self.measure(success=False)
        self.assertNotIn('Pixel conversion failed', stderr)

    def test_an_ordinary_profile_that_also_carries_a_cicp_tag_is_measured(self):
        expected = self.damaged_score(display_p3(SRGB_CURVE))
        for name, tag in (('named', cicp(12, 13)),
                          ('named for video', cicp(12, 13, matrix=6, full_range=0)),
                          ('not specified', cicp(2, 2)),
                          ('linear tag beside sRGB curves', cicp(1, 8))):
            with self.subTest(tag=name):
                self.assertAlmostEqual(self.damaged_score(display_p3(SRGB_CURVE, [tag])), expected, places=6)
        # Collision guard: hiding cicp still works when the profile already carries an xc00 tag.
        with self.subTest(tag='existing xc00 tag'):
            self.assertAlmostEqual(
                self.damaged_score(display_p3(SRGB_CURVE, [(b'xc00', b'data\0\0\0\0'), cicp(12, 13)])),
                expected, places=6)
        # A linear cicp tag beside sRGB curves on sRGB primaries must not skip the sRGB curve.
        srgb_untagged = display_p3(SRGB_CURVE, colorants=SRGB_COLORANTS)
        srgb_linear_tag = display_p3(SRGB_CURVE, [cicp(1, 8)], colorants=SRGB_COLORANTS)
        with self.subTest(tag='sRGB with linear cicp'):
            self.assertAlmostEqual(self.damaged_score(srgb_linear_tag), self.damaged_score(srgb_untagged), places=6)
        with self.subTest(tag='sRGB with linear cicp bright-tone damage'):
            bright_rows = bytearray()
            for y in range(64):
                bright_rows.append(0)
                for x in range(96):
                    for value in (x * 255 // 96, y * 255 // 64, (x * 13 + y * 7) % 256):
                        bright_rows.append(255 if value >= 180 else value)
            ihdr = chunk(b'IHDR', struct.pack('>IIBBBBB', 96, 64, 8, 2, 0, 0, 0))
            idat = chunk(b'IDAT', zlib.compress(bright_rows))
            iend = chunk(b'IEND', b'')
            scores = []
            for prof in (srgb_untagged, srgb_linear_tag):
                extra = iccp(prof)
                png(self.reference, extra=extra)
                self.candidate.write_bytes(b'\x89PNG\r\n\x1a\n' + ihdr + extra + idat + iend)
                scores.append(self.measure()['score'])
            self.assertAlmostEqual(scores[1], scores[0], places=6)
        # A valid grey profile with a cicp tag is measured identically to one without the tag.
        for name, tag in (('named sRGB', cicp(1, 13)), ('linear tag', cicp(1, 8))):
            with self.subTest(grey_tag=name):
                untagged = iccp(grey(SRGB_CURVE))
                tagged = iccp(grey(SRGB_CURVE, extra=[tag]))
                png(self.reference, extra=untagged, grey=True)
                png(self.candidate, damaged=True, extra=untagged, grey=True)
                expected_grey = self.measure()['score']
                png(self.reference, extra=tagged, grey=True)
                png(self.candidate, extra=tagged, grey=True)
                self.assertAlmostEqual(self.measure()['score'], 100, places=6)
                png(self.candidate, damaged=True, extra=tagged, grey=True)
                self.assertAlmostEqual(self.measure()['score'], expected_grey, places=6)

    def test_linear_and_rounded_16_bit_gamma_tables_are_measured(self):
        linear_identity = b'curv\0\0\0\0\0\0\0\0'
        linear_para = para(1.0, 1.0, 0.0, 0.0, 0.0)
        for name, prof in [
            ('linear Display P3 identity', display_p3(linear_identity)),
            ('linear sRGB identity', display_p3(linear_identity, colorants=SRGB_COLORANTS)),
            ('linear parametric', display_p3(linear_para)),
            ('linear parametric with cicp', display_p3(linear_para, [cicp(12, 8)])),
        ]:
            with self.subTest(profile=name):
                self.assertLess(self.damaged_score(prof), 80)
        self.assertAlmostEqual(self.damaged_score(display_p3(linear_para, [cicp(12, 8)])),
                               self.damaged_score(display_p3(linear_para)), places=6)
        for exponent in (1.0, 1.8, 2.2, 2.4, 3.0):
            for entries in (256, 1024, 4096):
                with self.subTest(gamma=exponent, entries=entries):
                    self.assertLess(self.damaged_score(display_p3(table(lambda x, g=exponent: x ** g, entries))), 80)
        # Real 16-bit tables can round several near-black entries to zero.
        with_zero_toe = curv_entries([0 if i < 5 else round(65535 * (i / 255) ** 2.2) for i in range(256)])
        with self.subTest(profile='five zero entries at black'):
            self.assertLess(self.damaged_score(display_p3(with_zero_toe)), 80)

    def test_incomplete_jpeg_icc_and_conflicting_png_colour_are_unavailable(self):
        jpeg = (Path(__file__).with_name('fixtures') / 'colour.jpg').read_bytes()
        self.candidate.write_bytes(jpeg[:-2])
        self.measure(success=False)
        payload = b'ICC_PROFILE\0\x01\x02incomplete'
        self.candidate.write_bytes(jpeg[:2] + b'\xff\xe2' + struct.pack('>H', len(payload) + 2) + payload + jpeg[2:])
        self.measure(success=False)
        for extra in [chunk(b'gAMA', struct.pack('>I', 100000)),
                      chunk(b'cICP', bytes([1, 16, 0, 1])),
                      chunk(b'sRGB', b'\0') + chunk(b'cICP', bytes([1, 13, 0, 1])),
                      chunk(b'iCCP', b'bad\0\0' + zlib.compress(b'invalid profile'))]:
            png(self.candidate, extra=extra)
            self.measure(success=False)

    def test_png_metadata_budget_is_shared_across_chunks(self):
        payload = zlib.compress(b'x' * (3 * 1024 * 1024))
        png(self.candidate, extra=chunk(b'zTXt', b'First\0\0' + payload))
        self.assertAlmostEqual(self.measure()['score'], 100, places=6)
        png(self.candidate, extra=chunk(b'zTXt', b'First\0\0' + payload)
            + chunk(b'zTXt', b'Second\0\0' + payload))
        self.measure(success=False)

    def test_empty_exif_and_decompression_budgets_fail_before_pixel_decode(self):
        bomb = zlib.compress(b'x' * (4 * 1024 * 1024 + 1))
        for extra in [chunk(b'eXIf', b''), chunk(b'iCCP', b'profile\0\0' + bomb),
                      chunk(b'zTXt', b'Comment\0\0' + bomb),
                      chunk(b'iTXt', b'Comment\0\1\0\0\0' + bomb),
                      chunk(b'tEXt', b'Raw profile type icc\0ignored')]:
            png(self.candidate, extra=extra)
            self.measure(success=False)


if __name__ == '__main__':
    unittest.main()
