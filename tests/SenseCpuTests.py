"""Offline CPU policy tests. Run with python -I -S -B tests/SenseCpuTests.py."""

import ctypes
import importlib.util
import struct
import sys
import unittest
from pathlib import Path
from unittest.mock import Mock, patch


path = Path(__file__).resolve().parents[1] / "tools" / "SenseServer.py"
spec = importlib.util.spec_from_file_location("sense_server", path)
server = importlib.util.module_from_spec(spec)
spec.loader.exec_module(server)


def cpu(logical, core, rank, *, group=0, flags=0, size=32, kind=0, uid=None):
    return struct.pack("<IIIHBBBBBBIQ", size, kind, 100 + logical if uid is None else uid,
                       group, logical, core, 0, 0, rank, flags, 0, 0) + bytes(max(0, size - 32))


# Two SMT cores and two slower cores. Neither order nor CPU-set IDs are bit positions.
RECORDS = (cpu(2, 1, 7, size=40) + cpu(5, 1, 7) + cpu(0, 3, 0)
           + cpu(1, 0, 7) + cpu(3, 0, 7, flags=1) + cpu(4, 2, 2))
FULL = 0b111111
FAST = 0b101110


class Topology(unittest.TestCase):
    def test_keep_siblings_at_capacity_and_count_physical_cores(self):
        self.assertEqual(server._performance_mask(RECORDS, FULL, 2), FAST)
        self.assertEqual(server._performance_mask(RECORDS, FULL, 3), 0)
        high = cpu(0, 0, 1) + cpu(63, 1, 9)
        self.assertEqual(server._performance_mask(high, (1 << 63) | 1, 1), 1 << 63)

    def test_spare_performance_cores_use_one_stable_sibling_each(self):
        self.assertEqual(server._performance_mask(RECORDS, FULL, 1), 0b110)
        # Nonadjacent siblings, different record order, lower logical CPU
        # parked in core 0, both parked in core 1. Never omit a whole core.
        pair = (cpu(63, 0, 9) + cpu(5, 1, 9, flags=1) + cpu(2, 1, 9, flags=1)
                + cpu(0, 0, 9, flags=1) + cpu(4, 2, 1))
        allowed = (1 << 63) | 0b110101
        self.assertEqual(server._performance_mask(pair, allowed, 1), 5)
        reordered = cpu(2, 1, 9) + cpu(5, 1, 9) + cpu(4, 2, 1) + cpu(0, 0, 9) + cpu(63, 0, 9)
        self.assertEqual(server._performance_mask(reordered, allowed, 1), 5)
        self.assertEqual(server._performance_mask(pair, allowed, 2), allowed ^ 16)

    def test_four_threads_on_six_dual_threaded_fast_cores(self):
        records = b"".join(cpu(i, i//2, 7) for i in reversed(range(12)))
        records += b"".join(cpu(i, i-6, 2) for i in range(12, 20))
        full = (1 << 20) - 1
        for n, expected in ((4, 0x555), (5, 0x555), (6, 0xfff), (7, 0)):
            self.assertEqual(server._performance_mask(records, full, n), expected)

    def test_use_all_fast_processors_with_asymmetric_smt(self):
        records = cpu(2, 0, 7) + cpu(0, 0, 7) + cpu(1, 2, 3) + cpu(3, 1, 7)
        self.assertEqual(server._performance_mask(records, 15, 1), 13)

    def test_ambiguous_or_incomplete_topology(self):
        for records in (b"", RECORDS[:-1], RECORDS[40:], RECORDS + b"\0", RECORDS + cpu(0, 0, 7)):
            with self.subTest(records=records):
                self.assertEqual(server._performance_mask(records, FULL, 1), 0)
        self.assertEqual(server._performance_mask(cpu(0, 0, 1) + cpu(1, 1, 1), 3, 1), 0)
        self.assertEqual(server._performance_mask(cpu(0, 0, 1) + cpu(1, 0, 2), 3, 1), 0)
        for changes in (dict(group=1), dict(flags=2), dict(flags=4), dict(flags=8), dict(flags=16),
                        dict(size=0), dict(size=24), dict(kind=1), dict(uid=100)):
            with self.subTest(changes=changes):
                records = cpu(0, 0, 1) + cpu(1, 1, 2, **changes)
                self.assertEqual(server._performance_mask(records, 3, 1), 0)


def fake_kernel():
    k = Mock()
    k.GetCurrentProcess.return_value, k.GetCurrentThread.return_value = 41, 42
    k.OpenProcess.return_value = 43
    k.GetActiveProcessorGroupCount.return_value = 1
    k.GetActiveProcessorCount.return_value = 6

    def architecture(worker, guest, native):
        native._obj.value = 0x8664
        return True

    def read(data, capacity, length, worker, flags):
        data[:len(RECORDS)] = RECORDS
        length._obj.value = len(RECORDS)
        return True

    def masks(process, allowed, system):
        allowed._obj.value = system._obj.value = FULL
        return True

    def thread_mask(thread, affinity):
        affinity[0] = FULL
        return True

    k.IsWow64Process2.side_effect = architecture
    k.GetSystemCpuSetInformation.side_effect = read
    k.GetProcessAffinityMask.side_effect = masks
    k.GetThreadGroupAffinity.side_effect = thread_mask
    k.GetThreadSelectedCpuSets.return_value = k.GetProcessDefaultCpuSets.return_value = True
    return k


@unittest.skipUnless(ctypes.sizeof(ctypes.c_void_p) == 8, "x64 worker")
class Worker(unittest.TestCase):
    def run_worker(self, k):
        with patch.object(server, "_cpu_api", return_value=k), patch.object(sys, "platform", "win32"):
            result = server._worker_args(["18244", "2", "1", "--performance-cores"])
        self.assertEqual(result, (18244, 2, 1))

    def test_only_self_even_if_setting_fails(self):
        for result in (True, False):
            k = fake_kernel()
            k.SetProcessAffinityMask.return_value = result
            self.run_worker(k)
            k.SetProcessAffinityMask.assert_called_once_with(41, FAST)
            k.OpenProcess.assert_called_once_with(0x1000, False, server.os.getppid())
            k.CloseHandle.assert_called_once_with(43)

    def test_parent_or_worker_limits(self):
        for target in (41, 43):
            for restriction in ("affinity", "default sets"):
                with self.subTest(target=target, restriction=restriction):
                    k = fake_kernel()

                    def masks(process, allowed, system):
                        system._obj.value = FULL
                        allowed._obj.value = FAST if process == target else FULL
                        return True

                    if restriction == "affinity":
                        k.GetProcessAffinityMask.side_effect = masks
                    else:
                        k.GetProcessDefaultCpuSets.side_effect = lambda p, *_: p != target
                    self.run_worker(k)
                    k.SetProcessAffinityMask.assert_not_called()
                    k.CloseHandle.assert_called_once_with(43)

    def test_unknown_or_constrained_environment(self):
        for name in ("IsWow64Process2", "GetSystemCpuSetInformation", "GetThreadSelectedCpuSets",
                     "GetThreadGroupAffinity", "GetProcessAffinityMask", "OpenProcess",
                     "GetActiveProcessorGroupCount", "GetActiveProcessorCount"):
            with self.subTest(name=name):
                k = fake_kernel()
                fn = getattr(k, name)
                fn.side_effect = None
                fn.return_value = 2 if name.startswith("GetActive") else False
                self.run_worker(k)
                k.SetProcessAffinityMask.assert_not_called()
        k = fake_kernel()
        k.GetSystemCpuSetInformation.side_effect = OSError()
        self.run_worker(k)
        k.SetProcessAffinityMask.assert_not_called()

    def test_existing_thread_constraints(self):
        def restricted(thread, affinity):
            affinity[0] = FAST
            return True

        def assigned(thread, ids, capacity, count):
            count._obj.value = 1
            return True

        for name, effect in (("GetThreadGroupAffinity", restricted), ("GetThreadSelectedCpuSets", assigned)):
            k = fake_kernel()
            getattr(k, name).side_effect = effect
            self.run_worker(k)
            k.SetProcessAffinityMask.assert_not_called()

    def test_opt_out_and_invalid_arguments_never_touch_scheduling(self):
        with patch.object(server, "_cpu_api") as api:
            self.assertEqual(server._worker_args(["18244", "8", "0"]), (18244, 8, 0))
            for args in (["18244", "2", "0", "bogus"], ["0", "2", "1", "--performance-cores"],
                         ["18244", "0", "1", "--performance-cores"]):
                with self.assertRaises(ValueError):
                    server._worker_args(args)
            api.assert_not_called()


if __name__ == "__main__":
    unittest.main()
