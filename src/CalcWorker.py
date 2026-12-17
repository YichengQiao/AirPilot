"""Private child of the Windows client. Runs with LibreOffice's isolated Python."""
import ctypes
import decimal
import hashlib
import json
import math
import os
import pathlib
import re
import secrets
import subprocess
import sys
import time


class Refused(Exception):
    pass


def require(condition, reason="changed"):
    if not condition:
        raise Refused(reason)


def address(text):
    require(isinstance(text, str), "address")
    match = re.fullmatch(r"([A-Z]{1,3})([1-9][0-9]{0,6})", text)
    require(match, "address")
    column = 0
    for c in match[1]:
        column = column * 26 + ord(c) - 64
    row = int(match[2])
    require(column <= 16384 and row <= 1048576, "address")
    return column - 1, row - 1


def fixed_number(value):
    """Match SheetRequest's decimal precision before issuing a ticket."""
    require(value.is_finite() and abs(value) < decimal.Decimal("1e15"), "number")
    text = format(value, "f")
    if "." in text:
        text = text.rstrip("0").rstrip(".")
    require(len(text.partition(".")[2]) <= 12 and
            len(text.replace(".", "").lstrip("-0")) <= 15, "number")
    return text


def fingerprint(values):
    return hashlib.sha256(json.dumps(values, ensure_ascii=True).encode("ascii")).digest()


def check_permit(name):
    # The client holds this event only for the current approved write. If
    # stopped, disconnected or timed out before setFormula, decline the write.
    require(re.fullmatch(r"Local\\AirPilotCalc-[a-f0-9]{32}", name), "canceled")
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.OpenEventW.argtypes = (ctypes.c_ulong, ctypes.c_int, ctypes.c_wchar_p)
    kernel.OpenEventW.restype = ctypes.c_void_p
    kernel.WaitForSingleObject.argtypes = (ctypes.c_void_p, ctypes.c_ulong)
    kernel.CloseHandle.argtypes = (ctypes.c_void_p,)
    handle = kernel.OpenEventW(0x00100000, False, name)  # SYNCHRONIZE
    require(handle, "canceled")
    try:
        require(kernel.WaitForSingleObject(handle, 0) == 258, "canceled")  # WAIT_TIMEOUT
    finally:
        kernel.CloseHandle(handle)


class Session:
    def __init__(self, office, document, win32):
        self.office = office
        self.doc = document
        self.win32 = win32
        self.controller = document.getCurrentController()
        self.frame = self.controller.getFrame()
        self.window = self.frame.getContainerWindow()
        self.hwnd = self.window.getWindowHandle((), win32)
        self.uid = document.RuntimeUID
        self.pending = None
        self.counter = 0
        require(self.hwnd and self.uid and self.doc.supportsService("com.sun.star.sheet.SpreadsheetDocument"))

    def page(self):
        require(self.office.getCurrentComponent() == self.doc and self.doc.RuntimeUID == self.uid)
        require(self.controller == self.doc.getCurrentController() and self.frame == self.controller.getFrame())
        require(self.window.getWindowHandle((), self.win32) == self.hwnd)
        sheet = self.controller.getActiveSheet()
        require(sheet.IsVisible and not sheet.isProtected() and not self.doc.isReadonly(), "protected")
        # No other sheets, documents or cell contents are enumerated.
        identity = [self.uid, self.hwnd, sheet.RangeAddress.Sheet, sheet.Name, self.counter]
        return sheet, json.dumps(identity, ensure_ascii=True, separators=(",", ":"))

    def disconnect(self):
        self.doc.removeModifyListener(self.listener)
        return False

    def cell(self, sheet, name):
        cell = sheet.getCellByPosition(*address(name))
        require(not cell.IsMerged and cell.Rows.IsVisible and cell.Columns.IsVisible, "protected")
        # A covered cell can look empty. Expand a private range cursor without
        # changing the user's selection and reject every part of a merged area.
        cursor = sheet.createCursorByRange(cell)
        cursor.collapseToMergedArea()
        area = cursor.RangeAddress
        require(area.StartRow == area.EndRow and area.StartColumn == area.EndColumn, "protected")
        guard = cell.CellProtection
        require(not (guard.IsHidden or guard.IsFormulaHidden), "protected")
        # UNO NumberFormat.NUMBER is 16. Reject text, dates, currency, logical,
        # percentages and arbitrary user-defined formats.
        require(self.doc.NumberFormats.getByKey(cell.NumberFormat).Type == 16, "number")
        return cell

    def inputs(self, sheet, names, dest):
        values = []
        for name in names:
            cell = self.cell(sheet, name)
            require(cell.Type.value == "VALUE" and not cell.Error, "number")
            value = cell.getValue()
            require(math.isfinite(value) and abs(value) < 1e15, "number")
            values.append(fixed_number(decimal.Decimal(str(value))))
        if dest:
            cell = self.cell(sheet, dest)
            require(cell.Type.value == "EMPTY" and not cell.Annotation.String, "occupied")
        return values

    def command(self, message):
        op = message["op"]
        previous = self.pending
        if op in ("read", "check", "write"):
            self.pending = None
        sheet, identity = self.page()
        result = dict(hwnd=self.hwnd, identity=identity, sheet=sheet.Name)
        if op == "view":
            return result
        if op == "read":
            require(message.get("identity") == identity)
            names = message["cells"]
            dest = message["dest"]
            require(isinstance(names, list) and 2 <= len(names) <= 64 and isinstance(dest, str))
            for name in names:
                address(name)
            if dest:
                address(dest)
            require(len(set(names)) == len(names) and dest not in names)
            values = self.inputs(sheet, names, dest)
            fixed_number(sum(decimal.Decimal(v) for v in values))
            require(self.page()[1] == identity)
            ticket = secrets.token_hex(24)
            self.pending = (ticket, identity, names, dest, fingerprint(values), time.monotonic(), False)
            return dict(result, values=values, ticket=ticket)

        require(op in ("check", "write") and previous is not None)
        ticket, then, names, dest, digest, at, checked = previous
        require(checked == (op == "write"))
        require(message.get("ticket") == ticket and time.monotonic() - at < 125)
        # Calc creates a new proxy for each getActiveSheet call. Bind using
        # document UID, HWND, sheet index and name, and the modify generation.
        require(then == identity)
        values = self.inputs(sheet, names, dest)
        require(fingerprint(values) == digest)
        require(self.page()[1] == identity)
        if op == "check":
            require(time.monotonic() - at < 125)
            if dest:
                self.pending = (ticket, then, names, dest, digest, at, True)
            return result

        # Never evaluate a supplied expression. Build a single addition from
        # validated addresses, then independently verify the expected result.
        require(dest and self.doc.isAutomaticCalculationEnabled(), "automatic")
        formula = "=" + "+".join(names)
        expected = sum(decimal.Decimal(v) for v in values)
        require(decimal.Decimal(message["total"]) == expected and message["formula"] == formula)
        cell = self.cell(sheet, dest)
        require(cell.Type.value == "EMPTY" and self.page()[1] == identity)
        require(time.monotonic() - at < 125)
        check_permit(message["permit"])
        try:
            cell.setFormula(formula)
            require(cell.Type.value == "FORMULA" and not cell.Error and cell.getFormula() == formula and
                    math.isclose(cell.getValue(), float(expected), rel_tol=0, abs_tol=1e-15))
            require(json.loads(self.page()[1])[:-1] == json.loads(identity)[:-1] and
                    self.inputs(sheet, names, "") == values)
            return dict(result, formula=formula, verified=True)
        except Exception as exc:
            raise Refused("unverified") from exc


def reply(data):
    sys.stdout.buffer.write(json.dumps(data, ensure_ascii=True, allow_nan=False).encode("ascii") + b"\n")
    sys.stdout.buffer.flush()


def run():
    # Only use this installation's UNO module. No user site or current document
    # folder is on Python's search path. Use a distinct profile and no TCP port.
    program = pathlib.Path.cwd()
    profile = pathlib.Path(sys.argv[1]).resolve()
    profile.mkdir(parents=True, exist_ok=False)
    os.environ["UserInstallation"] = profile.as_uri()
    sys.path.insert(0, str(program))
    import uno
    import unohelper
    from com.sun.star.lang.SystemDependent import SYSTEM_WIN32
    from com.sun.star.util import XModifyListener
    local = uno.getComponentContext()
    resolver = local.ServiceManager.createInstanceWithContext("com.sun.star.bridge.UnoUrlResolver", local)
    pipe = "pipe,name=AirPilot-" + secrets.token_hex(24) + ";urp;StarOffice.ComponentContext"
    flags = [str(program / "soffice.exe"), "-env:UserInstallation=" + profile.as_uri(),
             "--norestore", "--nologo", "--nofirststartwizard"]
    # This process owns only the connection. Closing AirPilot must never close
    # or discard a user's workbook, even when the original document was saved.
    app = subprocess.Popen(flags + ["--accept=" + pipe, "--calc"], stdin=subprocess.DEVNULL,
                           stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    session = None
    try:
        deadline = time.monotonic() + 65
        while True:
            require(app.poll() is None and time.monotonic() < deadline, "startup")
            try:
                context = resolver.resolve("uno:" + pipe)
                office = context.ServiceManager.createInstanceWithContext("com.sun.star.frame.Desktop", context)
                doc = office.getCurrentComponent()
                if doc is not None and doc.supportsService("com.sun.star.sheet.SpreadsheetDocument"):
                    break
            except Exception:
                pass
            time.sleep(0.15)
        session = Session(office, doc, SYSTEM_WIN32)

        class Revision(unohelper.Base, XModifyListener):
            def modified(self, event):
                session.counter += 1

            def disposing(self, event):
                session.counter += 1

        listener = Revision()
        doc.addModifyListener(listener)
        session.listener = listener
        reply(session.command({"op": "view"}))
        while True:
            line = sys.stdin.buffer.readline(8193)
            if not line or len(line) > 8192:
                break
            try:
                message = json.loads(line)
                if message.get("op") == "disconnect":
                    break
                reply(session.command(message))
            except Refused as refused:
                reply(dict(error=str(refused)))
            except Exception:
                reply(dict(error="changed"))
    except Exception:
        reply(dict(error="startup"))
    finally:
        closing = False
        if session is not None:
            try:
                closing = session.disconnect()
            except Exception:
                pass
        if closing:
            app.wait(timeout=12)
        elif app.poll() is None:
            # The unaccept process only contacts this per-run profile.
            subprocess.run(flags + ["--unaccept=all"], stdin=subprocess.DEVNULL,
                           stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=10)
