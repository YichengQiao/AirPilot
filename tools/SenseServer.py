"""LocalSense.ps1 launches this worker with -I -S -B and freshly verified wheels."""

import ctypes
import io
import json
import os
import re
import socket
import struct
import sys
import threading
import wave
from email.message import Message
from email.parser import BytesHeaderParser
from http.server import BaseHTTPRequestHandler, HTTPServer
from pathlib import Path


MAX_BODY = 2 * 1024 * 1024
RATE = 16000
ENDPOINT = "/v1/audio/transcriptions"


def read_form(content_type, body):
    # LoopbackWhisper sends a single WAV and a few short UTF-8 metadata
    # fields. Never process a path, a client-specified model or a prompt.
    mime = Message()
    mime["Content-Type"] = content_type
    boundary = mime.get_boundary() or ""
    if mime.get_content_type() != "multipart/form-data" or not re.fullmatch(
        r"[0-9A-Za-z'()+_,./:=?-]{1,70}", boundary
    ):
        raise ValueError
    parts = body.split(b"--" + boundary.encode("ascii"), 7)
    if not 3 <= len(parts) <= 7 or parts[0] or parts[-1] not in (b"--", b"--\r\n"):
        raise ValueError
    fields = {}
    for part in parts[1:-1]:
        if not part.startswith(b"\r\n") or not part.endswith(b"\r\n"):
            raise ValueError
        header, separator, value = part[2:-2].partition(b"\r\n\r\n")
        if not separator or len(header) > 4096:
            raise ValueError
        headers = BytesHeaderParser().parsebytes(header + b"\r\n\r\n")
        if (headers.defects or headers.get_content_disposition() != "form-data"
                or len(headers.get_all("Content-Disposition")) != 1 or "Content-Transfer-Encoding" in headers):
            raise ValueError
        name = headers.get_param("name", header="Content-Disposition")
        if name in fields or name not in ("file", "model", "language", "response_format", "prompt"):
            raise ValueError
        if name == "file":
            if headers.get_content_type() not in ("audio/wav", "audio/x-wav", "application/octet-stream"):
                raise ValueError
        elif len(value) > 4096 or headers.get_filename() is not None:
            raise ValueError
        fields[name] = value
    if fields.get("response_format", b"json") != b"json" or "file" not in fields:
        raise ValueError
    return fields["file"], fields.get("language")


def samples(data):
    if len(data) < 44 or int.from_bytes(data[4:8], "little") + 8 != len(data):
        raise ValueError
    with wave.open(io.BytesIO(data), "rb") as audio:
        n = audio.getnframes()
        if (audio.getnchannels() != 1 or audio.getsampwidth() != 2 or audio.getframerate() != RATE
                or audio.getcomptype() != "NONE" or not 0 < n <= RATE * 60):
            raise ValueError
        pcm = audio.readframes(n)
        if len(pcm) != 2 * n:
            raise ValueError
    return pcm


def trim_quiet_lead(pcm, language):
    """Shorten near-silent pre-roll on explicitly Mandarin input only."""
    if language != b"zh":
        return pcm
    # Same 50 ms blocks and RMS threshold as AirPilot's SpeechSegments.
    # Only drop whole blocks below about -70 dBFS. Keep at least one full
    # block before the first voiced block, including any softer consonants.
    size = RATE // 20
    values = memoryview(pcm).cast("h")
    frames = len(values) // size
    quiet = 0
    for i in range(min(3, frames)):
        if any(abs(x) > 10 for x in values[i * size:(i + 1) * size]):
            break
        quiet += 1
    if not quiet:
        return pcm
    for i in range(quiet, frames):
        window = values[i * size:(i + 1) * size]
        if sum(x * x for x in window) >= 180 * 180 * size:
            return pcm[2 * size * min(quiet, i - 1):]
    return pcm


class Server(HTTPServer):
    # The synchronous server admits exactly one inference, with a small backlog.
    allow_reuse_address = False
    request_queue_size = 2

    def server_bind(self):
        self.socket.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1)
        super().server_bind()

    def handle_error(self, request, client_address):
        # Never print a request, URL, filename, model output or traceback.
        pass


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, *args):
        pass

    def reply(self, code, text=None):
        self.close_connection = True
        body = json.dumps({"text": text} if code == 200 else {"error": code}).encode()
        self.send_response_only(code)
        self.send_header("Content-Type", "application/json")
        self.send_header("Cache-Control", "no-store")
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Connection", "close")
        self.end_headers()
        self.wfile.write(body)

    def send_error(self, code, message=None, explain=None):
        self.reply(code)

    def handle(self):
        # Socket inactivity and total upload time are both bounded.
        self.connection.settimeout(4)
        self.upload = threading.Timer(8, self.connection.shutdown, (socket.SHUT_RDWR,))
        self.upload.start()
        try:
            self.handle_one_request()
        finally:
            self.upload.cancel()

    def do_POST(self):
        h = self.headers
        if self.path != ENDPOINT:
            return self.reply(404)
        if (self.client_address[0] != "127.0.0.1"
                or h.get_all("Host") != [f"127.0.0.1:{self.server.server_port}"]
                or any(key in h for key in ("Origin", "Referer", "Sec-Fetch-Site"))):
            return self.reply(403)
        lengths = h.get_all("Content-Length", [])
        if (len(lengths) != 1 or not re.fullmatch("[0-9]{1,9}", lengths[0])
                or "Transfer-Encoding" in h or "Content-Encoding" in h
                or len(h.get_all("Content-Type", [])) != 1):
            return self.reply(400)
        length = int(lengths[0])
        if not 0 < length <= MAX_BODY:
            return self.reply(413)
        body = self.rfile.read(length)
        self.upload.cancel()
        if len(body) != length:
            return self.reply(400)
        try:
            wav, language = read_form(h["Content-Type"], body)
            pcm = trim_quiet_lead(samples(wav), language)
        except (ValueError, TypeError, wave.Error, EOFError):
            return self.reply(400)
        # Native inference cannot be interrupted safely from a Python thread.
        # Terminate this disposable worker if the runtime stalls indefinitely.
        deadline = threading.Timer(35, os._exit, (2,))
        deadline.start()
        try:
            text = self.server.transcribe(pcm)
        except Exception:
            return self.reply(500)
        finally:
            deadline.cancel()
        if len(text) > 4000:
            return self.reply(422)
        self.reply(200, text)


def follow_launcher():
    # The launcher owns the only write handle to this pipe. EOF also arrives
    # if PowerShell is terminated without getting a chance to run its finally.
    # A redirected .NET writer can send an encoding preamble while still open.
    try:
        fd = sys.stdin.fileno()
        while os.read(fd, 4096):
            pass
    finally:
        os._exit(0)


def _performance_mask(records, system, threads):
    # SYSTEM_CPU_SET_INFORMATION has a variable stride. CoreIndex is shared
    # by SMT siblings, while LogicalProcessorIndex supplies the affinity bit.
    cores, ids, seen, offset = {}, set(), 0, 0
    while offset < len(records):
        if len(records) - offset < 32:
            return 0
        size, kind, uid, group, logical, core, rank, flags = struct.unpack_from(
            "<IIIHBB2xBB", records, offset)
        if size < 32 or size > len(records) - offset or kind or group or logical >= 64:
            return 0
        # Parking is transient. Reject allocated, real-time or unknown flags.
        bit = 1 << logical
        if flags & ~1 or uid in ids or seen & bit or core >= 64:
            return 0
        if core in cores and cores[core][0] != rank:
            return 0
        cores[core] = (rank, cores.get(core, (0, 0))[1] | bit)
        ids.add(uid)
        seen |= bit
        offset += size
    ranks = {rank for rank, _ in cores.values()}
    if seen != system or len(ranks) < 2:
        return 0
    fastest = max(ranks)
    masks = [mask for rank, mask in cores.values() if rank == fastest]
    if len(masks) < threads:
        return 0
    # Avoid scheduling two inference threads on one physical core when
    # spare performance cores are available. Keep all siblings when the
    # pool could fill the cores or the fast group has a mixed topology.
    if len(masks) > threads and all(m.bit_count() == 2 for m in masks):
        # Choose a stable representative regardless of record order and
        # transient parking at launch. Windows still schedules the worker.
        return sum(m & -m for m in masks)
    return sum(masks)


def _cpu_api():
    k = ctypes.WinDLL("kernel32")
    ptr, word, dword = ctypes.c_void_p, ctypes.c_uint16, ctypes.c_uint32

    def declare(name, result, *args):
        fn = getattr(k, name)
        fn.restype, fn.argtypes = result, args

    declare("GetCurrentProcess", ptr)
    declare("GetCurrentThread", ptr)
    declare("OpenProcess", ptr, dword, dword, dword)
    declare("CloseHandle", dword, ptr)
    declare("IsWow64Process2", dword, ptr, ptr, ptr)
    declare("GetActiveProcessorGroupCount", word)
    declare("GetActiveProcessorCount", dword, word)
    declare("GetSystemCpuSetInformation", dword, ptr, dword, ptr, ptr, dword)
    declare("GetProcessDefaultCpuSets", dword, ptr, ptr, dword, ptr)
    declare("GetThreadSelectedCpuSets", dword, ptr, ptr, dword, ptr)
    declare("GetThreadGroupAffinity", dword, ptr, ptr)
    declare("GetProcessAffinityMask", dword, ptr, ptr, ptr)
    declare("SetProcessAffinityMask", dword, ptr, ctypes.c_size_t)
    return k


def _worker_mask(k, threads):
    ref = ctypes.byref
    worker, thread = k.GetCurrentProcess(), k.GetCurrentThread()
    guest, native = ctypes.c_uint16(), ctypes.c_uint16()
    if (not k.IsWow64Process2(worker, ref(guest), ref(native)) or guest.value
            or native.value != 0x8664 or k.GetActiveProcessorGroupCount() != 1):
        return 0
    # A single group has at most 64 logical processors. Fail closed if this
    # bounded buffer cannot hold the full set of records.
    data, length = ctypes.create_string_buffer(65536), ctypes.c_uint32()
    if (not k.GetSystemCpuSetInformation(data, len(data), ref(length), worker, 0)
            or not 0 < length.value <= len(data)):
        return 0
    # Check the launcher's policy too, even if a CPU set was not inherited.
    parent = k.OpenProcess(0x1000, False, os.getppid())  # QUERY_LIMITED_INFORMATION
    if not parent:
        return 0
    try:
        count, allowed, system = ctypes.c_uint32(), ctypes.c_size_t(), ctypes.c_size_t()
        for process in (parent, worker):
            if (not k.GetProcessDefaultCpuSets(process, None, 0, ref(count)) or count.value
                    or not k.GetProcessAffinityMask(process, ref(allowed), ref(system))
                    or not system.value or allowed.value != system.value):
                return 0
    finally:
        k.CloseHandle(parent)
    affinity = (ctypes.c_uint64 * 2)()  # x64 GROUP_AFFINITY: mask, group + reserved
    if (not k.GetThreadSelectedCpuSets(thread, None, 0, ref(count)) or count.value
            or not k.GetThreadGroupAffinity(thread, affinity) or affinity[1] & 0xFFFF
            or affinity[0] != system.value or system.value.bit_count() != k.GetActiveProcessorCount(0)):
        return 0
    return _performance_mask(data[:length.value], system.value, threads)


def _prefer_performance_cores(threads):
    if sys.platform != "win32" or ctypes.sizeof(ctypes.c_void_p) != 8:
        return
    try:
        k = _cpu_api()
        mask = _worker_mask(k, threads)
        if mask:
            k.SetProcessAffinityMask(k.GetCurrentProcess(), mask)
    except (AttributeError, OSError, ValueError, ctypes.ArgumentError):
        pass  # Optional optimization. Never retry or change the thread count.


def _worker_args(args):
    port, threads, itn = map(int, args[:3])
    if not 1024 <= port <= 65535 or not 1 <= threads <= 32 or itn not in (0, 1):
        raise ValueError
    if args[3:] == ["--performance-cores"]:
        _prefer_performance_cores(threads)
    elif args[3:]:
        raise ValueError
    return port, threads, itn


def main():
    port, threads, itn = _worker_args(sys.argv[1:])
    root = Path.cwd()
    sys.path.insert(0, str(root / "packages"))
    import numpy as np
    import sherpa_onnx

    model = sherpa_onnx.OfflineRecognizer.from_sense_voice(
        model=str(root.parent / "model.int8.onnx"), tokens=str(root.parent / "tokens.txt"),
        provider="cpu", num_threads=threads, language="auto", use_itn=bool(itn),
    )

    def transcribe(pcm):
        stream = model.create_stream()
        stream.accept_waveform(RATE, np.frombuffer(pcm, dtype="<i2").astype(np.float32) / 32768.0)
        model.decode_stream(stream)
        return stream.result.text

    with Server(("127.0.0.1", port), Handler) as server:
        # Start the blocking pipe read after the Windows runtime has loaded
        # native libraries. Loading them while holding stdin can stall the CRT.
        threading.Thread(target=follow_launcher, daemon=True).start()
        server.transcribe = transcribe
        server.serve_forever()


if __name__ == "__main__":
    main()
