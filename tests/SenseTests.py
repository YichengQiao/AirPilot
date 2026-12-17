"""Audio boundary checks. Run with python -I -S -B tests/SenseTests.py."""

import importlib.util
import struct
import subprocess
import sys
import unittest
from pathlib import Path


path = Path(__file__).resolve().parents[1] / "tools" / "SenseServer.py"
spec = importlib.util.spec_from_file_location("sense_server", path)
server = importlib.util.module_from_spec(spec)
spec.loader.exec_module(server)


def frame(sample):
    return struct.pack("<h", sample) * (server.RATE // 20)


class LauncherLifetime(unittest.TestCase):
    def test_preamble_is_not_eof(self):
        # Exercise the actual watchdog in a separate process. No model, socket
        # or microphone is needed, and os._exit cannot terminate this test.
        command = "import runpy, sys; runpy.run_path(sys.argv[1])['follow_launcher']()"
        with subprocess.Popen([sys.executable, "-I", "-S", "-B", "-c", command, str(path)],
                              stdin=subprocess.PIPE) as worker:
            try:
                worker.stdin.write(b"\xef\xbb\xbf")
                worker.stdin.flush()
                with self.assertRaises(subprocess.TimeoutExpired):
                    worker.wait(timeout=1)
                worker.stdin.close()
                self.assertEqual(worker.wait(timeout=5), 0)
            finally:
                if worker.poll() is None:
                    worker.kill()


class QuietLead(unittest.TestCase):
    def test_non_chinese_and_unspecified_are_byte_identical(self):
        pcm = frame(0) * 4 + frame(3000) * 2
        for lang in (b"en", b"auto", b"ja", b"zh-CN", b"", None):
            with self.subTest(language=lang):
                self.assertIs(server.trim_quiet_lead(pcm, lang), pcm)

    def test_three_block_cap_and_tail_preserved(self):
        tail = frame(500) + frame(-500) + frame(0) * 3 + b"\x12\x34"
        pcm = frame(0) * 7 + tail
        self.assertEqual(server.trim_quiet_lead(pcm, b"zh"), frame(0) * 4 + tail)

    def test_at_least_one_pre_roll_block(self):
        for count in range(1, 5):
            pcm = frame(0) * count + frame(180)
            with self.subTest(count=count):
                self.assertEqual(server.trim_quiet_lead(pcm, b"zh"), frame(0) + frame(180))

    def test_peak_threshold_and_quiet_consonant(self):
        for amplitude in (11, -11, -32768):
            consonant = struct.pack("<h", amplitude) + frame(0)[2:]
            tail = consonant + frame(0) + frame(1000)
            with self.subTest(amplitude=amplitude):
                pcm = frame(-10) + frame(10) + tail
                # A full 50 ms must also remain before an isolated loud impulse.
                keep = frame(10) if amplitude == -32768 else b""
                self.assertEqual(server.trim_quiet_lead(pcm, b"zh"), keep + tail)

    def test_silent_short_and_soft_input(self):
        for pcm in (b"", frame(0) * 2 + b"\xff\x7f", frame(0) * 6, frame(0) * 4 + frame(179) * 3):
            self.assertIs(server.trim_quiet_lead(pcm, b"zh"), pcm)

    def test_only_explicit_multipart_language_enables_trimming(self):
        body = (b'--abc\r\nContent-Disposition: form-data; name="file"; filename="zh.wav"\r\n'
                b'Content-Type: audio/wav\r\n\r\nfixture\r\n')
        for language in (None, b"en", b"zh"):
            item = b'' if language is None else (
                b'--abc\r\nContent-Disposition: form-data; name="language"\r\n\r\n' + language + b'\r\n')
            form = server.read_form('multipart/form-data; boundary="abc"', body + item + b"--abc--\r\n")
            self.assertEqual(form, (b"fixture", language))


if __name__ == "__main__":
    unittest.main()
