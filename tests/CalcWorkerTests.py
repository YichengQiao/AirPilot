"""Run with python -I -S -B tests/CalcWorkerTests.py. No UNO, workbook or live IPC."""
import importlib.util
import math
from pathlib import Path
from types import SimpleNamespace as Obj
import unittest
from unittest.mock import Mock, patch


SOURCE = Path(__file__).resolve().parents[1] / "src" / "CalcWorker.py"
SPEC = importlib.util.spec_from_file_location("airpilot_calc_worker", SOURCE)
worker = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(worker)  # run() is intentionally never called.
PERMIT = "Local\\AirPilotCalc-" + "a" * 32


class Cell:
    def __init__(self, value=None):
        self.Type = Obj(value="EMPTY" if value is None else "VALUE")
        self.value = value
        self.Error = 0
        self.IsMerged = False
        self.Rows = Obj(IsVisible=True)
        self.Columns = Obj(IsVisible=True)
        self.CellProtection = Obj(IsHidden=False, IsFormulaHidden=False)
        self.Annotation = Obj(String="")
        self.NumberFormat = 16
        self.row_span = self.col_span = 1
        self.on_read = self.on_write = lambda: None
        self.writes = []
        self.reads = 0
        self.formula = ""
        # Independent simulated result. The tests never evaluate a formula.
        self.calculated = 12.0

    def getValue(self):
        self.reads += 1
        self.on_read()
        return self.value

    def setFormula(self, text):
        self.writes.append(text)
        self.Type.value = "FORMULA"
        self.formula = text
        self.value = self.calculated
        self.on_write()

    def getFormula(self):
        return self.formula


class Cursor:
    def __init__(self, cell):
        self.cell = cell
        self.RangeAddress = Obj(StartRow=3, EndRow=3, StartColumn=4, EndColumn=4)

    def collapseToMergedArea(self):
        self.RangeAddress.EndRow += self.cell.row_span - 1
        self.RangeAddress.EndColumn += self.cell.col_span - 1


class Fixture:
    def __init__(self):
        self.b1, self.b2, self.b3 = Cell(7.0), Cell(5.0), Cell()
        self.cells = {(1, 0): self.b1, (1, 1): self.b2, (1, 2): self.b3}
        self.lookups = []
        self.hwnd = 42
        self.readonly = self.protected = False
        self.automatic = True
        self.sheet = Obj(Name="本月", RangeAddress=Obj(Sheet=0), IsVisible=True,
                         isProtected=lambda: self.protected, getCellByPosition=self.lookup,
                         createCursorByRange=Cursor)
        self.window = Obj(getWindowHandle=lambda *_: self.hwnd)
        self.frame = Obj(getContainerWindow=lambda: self.window)
        self.controller = Obj(getFrame=lambda: self.frame, getActiveSheet=lambda: self.sheet)
        self.doc = Obj(RuntimeUID="fixture", getCurrentController=lambda: self.controller,
                       isReadonly=lambda: self.readonly, isAutomaticCalculationEnabled=lambda: self.automatic,
                       NumberFormats=Obj(getByKey=lambda key: Obj(Type=key)),
                       supportsService=lambda name: name == "com.sun.star.sheet.SpreadsheetDocument")
        self.active = self.doc
        self.session = worker.Session(Obj(getCurrentComponent=lambda: self.active), self.doc, 1)
        self.b3.on_write = self.modified
        self.identity = self.send(op="view")["identity"]

    def modified(self):
        self.session.counter += 1

    def lookup(self, column, row):
        self.lookups.append((column, row))
        return self.cells[column, row]

    def send(self, **message):
        return self.session.command(message)

    def read(self, **changes):
        message = dict(op="read", identity=self.identity, cells=["B1", "B2"], dest="B3")
        message.update(changes)
        return self.send(**message)

    def approved(self):
        ticket = self.read()["ticket"]
        self.send(op="check", ticket=ticket)
        return ticket

    def write(self, ticket, **changes):
        message = dict(op="write", ticket=ticket, formula="=B1+B2", total="12", permit=PERMIT)
        message.update(changes)
        return self.send(**message)


class WorkerTests(unittest.TestCase):
    def setUp(self):
        self.now = 1000.0
        # Replace the clock and event API at the module boundary. Production
        # permit validation still runs, but no Windows event is created or opened.
        self.kernel = Mock()
        self.kernel.OpenEventW.return_value = 81
        self.kernel.WaitForSingleObject.return_value = 258
        clock = patch.object(worker, "time", Obj(monotonic=lambda: self.now))
        dll = patch.object(worker.ctypes, "WinDLL", create=True, return_value=self.kernel)
        for replacement in (clock, dll):
            replacement.start()
            self.addCleanup(replacement.stop)
        self.f = Fixture()

    def refused(self, function, *args, reason=None, **kwargs):
        with self.assertRaises(worker.Refused) as error:
            function(*args, **kwargs)
        if reason is not None:
            self.assertEqual(str(error.exception), reason)

    def test_view_and_read_are_scoped(self):
        f = self.f
        self.assertEqual(set(f.send(op="view")), {"hwnd", "identity", "sheet"})
        self.assertEqual(f.lookups, [])
        response = f.read()
        self.assertEqual(response["values"], ["7", "5"])
        self.assertEqual(response["sheet"], "本月")
        self.assertEqual(f.lookups, [(1, 0), (1, 1), (1, 2)])
        self.assertNotIn(response["values"], f.session.pending)
        self.assertEqual(f.b3.writes, [])

    def test_wrong_or_missing_identity_never_reads_cells(self):
        for identity in (None, "", "other document"):
            self.refused(self.f.read, identity=identity)
        self.refused(self.f.send, op="read", cells=["B1", "B2"], dest="")
        self.assertEqual(self.f.lookups, [])

    def test_switches_before_read_never_touch_either_sheet(self):
        for replace in (
            lambda f: setattr(f, "active", object()),
            lambda f: setattr(f.doc, "RuntimeUID", "replacement"),
            lambda f: setattr(f, "frame", object()),
            lambda f: setattr(f, "controller", object()),
            lambda f: setattr(f, "hwnd", 43),
            lambda f: setattr(f.sheet, "Name", "another sheet"),
            lambda f: setattr(f.sheet.RangeAddress, "Sheet", 1),
            lambda f: f.modified(),
        ):
            with self.subTest(change=replace):
                f = Fixture()
                replace(f)
                self.refused(f.read)
                self.assertEqual(f.lookups, [])

    def test_changed_mid_read_issues_no_ticket(self):
        self.f.b1.on_read = self.f.modified
        self.refused(self.f.read)
        self.assertIsNone(self.f.session.pending)

    def test_invalid_addresses_and_limits(self):
        self.assertEqual(worker.address("XFD1048576"), (16383, 1048575))
        for bad in ("B0", "B01", "$A$1", "A1:B5", "Sheet2.B1", "XFE1", "B1048577", "A１", "B1\n"):
            self.refused(worker.address, bad, reason="address")
        for cells in ([], ["B1"], ["B1", "B1"], ["B1", "B3"], ["B%d" % n for n in range(1, 66)]):
            self.refused(self.f.read, cells=cells)
        self.assertEqual(self.f.lookups, [])

    def test_preflight_entire_request_before_first_lookup(self):
        for changes in (
            dict(cells=["B1", "B2", "Other.B4"]),
            dict(cells=["B1", "B2", "XFE1"]),
            dict(cells=["B1", "B2", "A1048577"]),
            dict(cells=["B1", None]),
            dict(cells=["B1", ["B2"]]),
            dict(dest="B3+1"),
            dict(dest="Other.B3"),
            dict(dest="B0"),
            dict(dest=None),
        ):
            with self.subTest(changes=changes):
                f = Fixture()
                self.refused(f.read, **changes)
                self.assertEqual(f.lookups, [])
                self.assertIsNone(f.session.pending)

    def test_full_64_cell_rectangle_uses_canonical_addresses(self):
        f = self.f
        names = []
        for row in range(8):
            for column in range(8):
                names.append("A" + chr(ord("A") + column) + str(row + 1))
                f.cells[26 + column, row] = Cell(1.0)
        result = f.read(cells=names)
        self.assertEqual(result["values"], ["1"] * 64)
        f.send(op="check", ticket=result["ticket"])
        f.b3.calculated = 64.0
        formula = "=" + "+".join(names)
        self.assertTrue(f.write(result["ticket"], formula=formula, total="64")["verified"])
        self.assertEqual(f.b3.writes, [formula])
        self.assertEqual(f.b1.reads + f.b2.reads, 0)

    def test_hidden_or_read_only_document(self):
        for target, attr, value in (("sheet", "IsVisible", False), (None, "protected", True), (None, "readonly", True)):
            f = Fixture()
            setattr(getattr(f, target) if target else f, attr, value)
            self.refused(f.read, reason="protected")
            self.assertEqual(f.lookups, [])

    def test_protected_or_merged_input_and_output(self):
        for cell in ("b1", "b3"):
            for part, attr, value in (
                ("Rows", "IsVisible", False), ("Columns", "IsVisible", False),
                ("CellProtection", "IsHidden", True), ("CellProtection", "IsFormulaHidden", True),
                (None, "IsMerged", True), (None, "row_span", 2), (None, "col_span", 2),
            ):
                with self.subTest(cell=cell, part=part, attr=attr):
                    f = Fixture()
                    c = getattr(f, cell)
                    setattr(getattr(c, part) if part else c, attr, value)
                    self.refused(f.read, reason="protected")
                    self.assertEqual(c.reads, 0)
                    self.assertEqual(c.writes, [])

    def test_only_plain_number_formats(self):
        for key in (2, 4, 8, 32, 128, 256, 1024, 17):
            for name in ("b1", "b3"):
                f = Fixture()
                c = getattr(f, name)
                c.NumberFormat = key
                self.refused(f.read, reason="number")
                self.assertEqual(c.reads, 0)
        for kind in ("FORMULA", "TEXT", "EMPTY"):
            self.f.b1.Type.value = kind
            self.refused(self.f.read, reason="number")
        self.f.b1.Type.value = "VALUE"
        self.f.b1.Error = 1
        self.refused(self.f.read, reason="number")
        self.assertEqual(self.f.b1.reads, 0)

    def test_occupied_or_annotated_destination(self):
        f = self.f
        for kind in ("VALUE", "TEXT", "FORMULA"):
            f.b3.Type.value = kind
            self.refused(f.read, reason="occupied")
        f.b3.Type.value = "EMPTY"
        f.b3.Annotation.String = "not empty"
        self.refused(f.read, reason="occupied")
        self.assertEqual(f.b3.writes, [])

    def test_plain_decimal_rendering_and_numeric_bounds(self):
        f = self.f
        for a, b, values in ((100.0, -0.25, ["100", "-0.25"]), (1e-12, 1.5, ["0.000000000001", "1.5"])):
            f.b1.value, f.b2.value = a, b
            self.assertEqual(f.read()["values"], values)
        for bad in (math.nan, math.inf, -math.inf, 1e15, -1e15):
            f.b1.value = bad
            self.refused(f.read, reason="number")
        self.assertIsNone(f.session.pending)

    def test_excess_decimal_places_or_significant_digits_are_not_authorized(self):
        f = self.f
        for bad in (1e-13, -0.1234567890123, 123456789012345.6, -1234.567890123456):
            with self.subTest(value=bad):
                f.b2.value = bad
                self.refused(f.read, reason="number")
                self.assertIsNone(f.session.pending)
        f.b1.value, f.b2.value = 100000000000000.0, 0.0
        self.assertEqual(f.read()["values"], ["100000000000000", "0"])

    def test_valid_operands_with_out_of_policy_total_get_no_ticket(self):
        f = self.f
        for a, b in ((999999999999999.0, 1.0), (-999999999999999.0, -1.0), (123456789012345.0, 0.1)):
            f.b1.value, f.b2.value = a, b
            self.refused(f.read, reason="number")
            self.assertIsNone(f.session.pending)
        self.assertEqual(f.b3.writes, [])

    def test_formula_commit_once_with_recalculation(self):
        f = self.f
        ticket = f.approved()
        self.assertEqual(f.b3.writes, [])
        result = f.write(ticket)
        self.assertTrue(result["verified"])
        self.assertEqual(result["formula"], "=B1+B2")
        self.refused(f.write, ticket)
        self.assertEqual(f.b3.writes, ["=B1+B2"])
        self.kernel.OpenEventW.assert_called_once_with(0x00100000, False, PERMIT)
        self.kernel.WaitForSingleObject.assert_called_once_with(81, 0)
        self.kernel.CloseHandle.assert_called_once_with(81)

    def test_transfer_ticket_can_only_check_once_and_never_write(self):
        f = self.f
        ticket = f.read(dest="")["ticket"]
        self.assertEqual(f.lookups, [(1, 0), (1, 1)])
        f.send(op="check", ticket=ticket)
        self.refused(f.send, op="check", ticket=ticket)
        self.refused(f.write, ticket)
        self.assertEqual(f.b3.writes, [])

    def test_no_direct_write_or_repeated_approval(self):
        f = self.f
        raw = f.read()["ticket"]
        self.refused(f.write, raw)
        self.refused(f.send, op="check", ticket=raw)
        checked = f.approved()
        self.refused(f.send, op="check", ticket=checked)
        self.refused(f.write, checked)
        self.assertEqual(f.b3.writes, [])

    def test_previous_or_forged_ticket_fails_closed(self):
        f = self.f
        previous = f.read()["ticket"]
        current = f.read()["ticket"]
        self.assertNotEqual(previous, current)
        self.refused(f.send, op="check", ticket=previous)
        self.refused(f.send, op="check", ticket=current)
        f.approved()
        self.refused(f.write, "unrelated")
        self.assertIsNone(f.session.pending)
        self.assertEqual(f.b3.writes, [])

    def test_refused_page_cannot_resurrect_an_earlier_ticket(self):
        for operation in ("read", "check", "write"):
            with self.subTest(operation=operation):
                f = Fixture()
                ticket = f.approved() if operation == "write" else f.read()["ticket"]
                f.protected = True
                if operation == "read":
                    self.refused(f.read, reason="protected")
                else:
                    self.refused(f.send, op=operation, ticket=ticket, reason="protected")
                self.assertIsNone(f.session.pending)
                f.protected = False
                if operation == "write":
                    self.refused(f.write, ticket)
                else:
                    self.refused(f.send, op="check", ticket=ticket)
                self.assertEqual(f.b3.writes, [])

    def test_passive_voice_views_do_not_consume_an_approval(self):
        f = self.f
        ticket = f.read()["ticket"]
        self.assertEqual(f.send(op="view")["identity"], f.identity)
        f.send(op="check", ticket=ticket)
        self.assertEqual(f.send(op="view")["identity"], f.identity)
        self.assertTrue(f.write(ticket)["verified"])
        self.assertEqual(f.b3.writes, ["=B1+B2"])

    def test_expired_before_check_or_write(self):
        for checked in (False, True):
            f = Fixture()
            ticket = f.approved() if checked else f.read()["ticket"]
            self.now += 125
            if checked:
                self.refused(f.write, ticket)
            else:
                self.refused(f.send, op="check", ticket=ticket)
            self.assertIsNone(f.session.pending)
            self.assertEqual(f.b3.writes, [])

    def test_expiry_during_slow_revalidation_prevents_write(self):
        f = self.f
        ticket = f.approved()
        self.now += 124
        f.b2.on_read = lambda: setattr(self, "now", self.now + 2)
        self.refused(f.write, ticket)
        self.assertEqual(f.b3.writes, [])

    def test_expiry_during_transfer_check_is_not_an_approval(self):
        f = self.f
        ticket = f.read(dest="")["ticket"]
        self.now += 124
        f.b2.on_read = lambda: setattr(self, "now", self.now + 2)
        self.refused(f.send, op="check", ticket=ticket)
        self.assertIsNone(f.session.pending)
        self.assertEqual(f.b3.writes, [])

    def test_changed_sheet_or_cell_invalidates_approval(self):
        for change in (
            lambda f: f.modified(),
            lambda f: setattr(f.sheet, "Name", "other"),
            lambda f: setattr(f.b2, "value", 6.0),  # simulate a missing modify callback
            lambda f: setattr(f.b3.Type, "value", "TEXT"),
            lambda f: setattr(f.b3.Annotation, "String", "new note"),
            lambda f: setattr(f, "automatic", False),
        ):
            f = Fixture()
            ticket = f.approved()
            change(f)
            self.refused(f.write, ticket)
            self.assertEqual(f.b3.writes, [])
            self.assertIsNone(f.session.pending)

    def test_wrong_total_or_formula_cannot_be_retried(self):
        f = self.f
        for changes in (dict(total="11.9999999999999"), dict(formula="=SUM(B1:B2)"),
                        dict(formula="=B1+B2+1"), dict(formula="=Other.B1+B2")):
            ticket = f.approved()
            self.refused(f.write, ticket, **changes)
            self.refused(f.write, ticket)
        self.assertEqual(f.b3.writes, [])
        self.kernel.OpenEventW.assert_not_called()

    def test_revoked_expired_or_missing_permit(self):
        f = self.f
        self.refused(f.write, f.approved(), permit="invalid", reason="canceled")
        self.kernel.OpenEventW.assert_not_called()
        self.kernel.OpenEventW.return_value = 0
        self.refused(f.write, f.approved(), reason="canceled")
        self.kernel.CloseHandle.assert_not_called()
        self.kernel.OpenEventW.return_value = 81
        for result in (0, 0xFFFFFFFF):
            self.kernel.WaitForSingleObject.return_value = result
            ticket = f.approved()
            self.refused(f.write, ticket, reason="canceled")
            self.refused(f.write, ticket)
        self.assertEqual(self.kernel.CloseHandle.call_count, 2)
        self.assertEqual(f.b3.writes, [])

    def test_small_binary_roundoff_is_accepted(self):
        f = self.f
        f.b1.value, f.b2.value = 0.1, 0.2
        f.b3.calculated = 0.1 + 0.2
        self.assertTrue(f.write(f.approved(), total="0.3")["verified"])

    def test_large_absolute_error_is_never_hidden_by_relative_tolerance(self):
        f = self.f
        f.b1.value, f.b2.value = 900000000000000.0, 4.0
        f.b3.calculated = 900000000000005.0
        ticket = f.approved()
        self.refused(f.write, ticket, total="900000000000004", reason="unverified")
        self.refused(f.write, ticket)
        self.assertEqual(f.b3.writes, ["=B1+B2"])

    def test_changed_after_dispatch_is_unverified_and_not_replayed(self):
        for change in (
            lambda f: setattr(f.b3, "Error", 1),
            lambda f: setattr(f.b3, "formula", "=B1-B2"),
            lambda f: setattr(f.b1, "value", 8.0),
            lambda f: setattr(f.sheet, "Name", "other"),
        ):
            f = Fixture()
            ticket = f.approved()
            f.b3.on_write = lambda: change(f)
            self.refused(f.write, ticket, reason="unverified")
            self.refused(f.write, ticket)
            self.assertEqual(f.b3.writes, ["=B1+B2"])

    def test_disconnect_releases_listener_without_closing_workbook(self):
        f = self.f
        f.session.listener = object()
        f.doc.removeModifyListener = Mock()
        f.doc.close = Mock()
        self.assertFalse(f.session.disconnect())
        f.doc.removeModifyListener.assert_called_once_with(f.session.listener)
        f.doc.close.assert_not_called()


if __name__ == "__main__":
    unittest.main()
