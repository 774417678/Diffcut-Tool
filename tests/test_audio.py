from pathlib import Path
import json
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]/'app/rpg'))
import delta


class AudioTests(unittest.TestCase):
    def test_invalid_quality(self):
        for quality in (-1, 10, True, 7.0):
            with self.assertRaisesRegex(ValueError, '音频'):
                delta.build('absent', 'MZ', 'unused', audio=quality)

    def test_compact_retry_guards(self):
        self.assertEqual(set(delta.AUDIO_FLOORS), set(range(1, 10)))
        with tempfile.TemporaryDirectory() as tmp:
            track = Path(tmp)/'a.ogg'
            data = b'a'*100000
            track.write_bytes(data)
            for q, gap, tags, accept in [(1, 1, [], True), (2, 83, [], True), (3, 88, [], True),
                                          (3, 89, [], False), (2, -1, [], False), (4, 1, [], False),
                                          (2, 63, [b'LOOPSTART=10'], False)]:
                src = (2, 44100, 132300, tags)
                short = (2, 44100, 132300-gap, tags)
                with self.subTest(q=q, gap=gap, tags=tags), \
                     patch.object(delta, 'vorbis_info', side_effect=[src, short, src]), \
                     patch.object(delta, 'ff_audio', side_effect=[b'one', b'two', b'']) as enc:
                    packed, _ = delta.compress_audio(track, None, q, 'ffmpeg')
                    self.assertEqual(packed, b'two' if accept else None)
                    self.assertEqual(enc.call_count, 3 if accept else 1)
                    if accept:
                        enc.assert_any_call('ffmpeg', data, q, tail=gap)
            src = (2, 44100, 132300, [])
            short = (2, 44100, 132217, [])
            for retry, info in [(b'bad', short), (data, src), (b'bad', (2, 44100, 132300, [b'LOOPSTART=1']))]:
                with patch.object(delta, 'vorbis_info', side_effect=[src, short, info]), \
                     patch.object(delta, 'ff_audio', side_effect=[b'one', retry]):
                    self.assertIsNone(delta.compress_audio(track, None, 2, 'ffmpeg')[0])

    def test_missing_encoder(self):
        with patch.object(delta, 'audio_encoder', return_value=None):
            self.assertEqual(delta.audio_pass([], None, None, None, set(), 7, 2), (0, 0))

    def test_non_vorbis(self):
        for data in (b'', b'OggS', b'OggS\0'+bytes(100), b'OpusHead'):
            with self.assertRaises(ValueError):
                delta.vorbis_info(data)

    @unittest.skipUnless(delta.audio_encoder(), 'Requires FFmpeg with libvorbis')
    def test_audio_only_and_loop_guard(self):
        exe = delta.audio_encoder()
        cmd = [str(exe), '-v', 'error', '-f', 'lavfi', '-i', 'anoisesrc=d=4:r=48000:seed=512',
               '-metadata', 'LOOPSTART=4000', '-metadata', 'LOOPLENGTH=144000',
               '-c:a', 'libvorbis', '-q:a', '10', '-f', 'ogg', 'pipe:1']
        data = subprocess.check_output(cmd, timeout=20)
        info = delta.vorbis_info(data)
        self.assertEqual(info, (1,48000,192000,[b'LOOPLENGTH=144000',b'LOOPSTART=4000']))
        with tempfile.TemporaryDirectory() as tmp:
            src = Path(tmp)/'src'
            dst = Path(tmp)/'dst'
            (src/'js').mkdir(parents=True)
            (src/'js/rmmz_core.js').touch()
            (src/'index.html').write_text('<body></body>')
            (src/'audio/save').mkdir(parents=True)
            (src/'audio/save/ignore.ogg').write_bytes(data)
            track = src/'audio/test.ogg'
            track.write_bytes(data)
            result = delta.build(src, 'MZ', dst, audio=7)
            self.assertEqual(result['audio'], 1)
            self.assertEqual(track.read_bytes(), data)
            self.assertEqual((dst/'audio/save/ignore.ogg').read_bytes(), data)
            self.assertEqual(json.loads((dst/'js/cgt-audio.json').read_text())['quality'], 7)
            self.assertTrue((dst/delta.HELP_FILE).is_file())
            params=json.loads((dst/delta.PARAM_FILE).read_text('utf8'))
            self.assertEqual(params['audio']['quality'],7)
            self.assertEqual(params['audio']['count'],1)
            self.assertNotIn('image',params)
            packed = (dst/'audio/test.ogg').read_bytes()
            self.assertEqual(delta.vorbis_info(packed), info)
            self.assertLessEqual(len(packed), len(data)*0.95)
            with self.assertRaisesRegex(ValueError, '原版'):
                delta.build(dst,'MZ',Path(tmp)/'second',audio=7)
            for bad in [packed.replace(b'LOOPSTART=4000', b'LOOPSTART=5000'), packed[:-50], data]:
                with patch.object(delta, 'ff_audio', return_value=bad):
                    self.assertIsNone(delta.compress_audio(track, None, 7, exe)[0])
            with patch.object(delta, 'ff_audio', side_effect=OSError('encoder failed')):
                self.assertIsNone(delta.compress_audio(track, None, 7, exe)[0])
            track.write_bytes(packed)
            with patch.object(delta, 'ff_audio') as encoder:
                self.assertIsNone(delta.compress_audio(track, None, 9, exe)[0])
                encoder.assert_not_called()
            track.write_bytes(data[:16000])
            self.assertIsNone(delta.compress_audio(track, None, 7, exe)[0])
