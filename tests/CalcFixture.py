"""Appended only by BrowserLab.ps1. Never part of the application resource."""


class Session(Session):
    def __init__(self, *args):
        super().__init__(*args)
        require(not self.doc.URL and not self.doc.isModified())
        self.original = self.controller.getActiveSheet()
        self.neutral = self.original.getCellByPosition(1, 0).NumberFormat
        self.slow = None
        self.reads = 0

    def inputs(self, *args):
        self.reads += 1
        return super().inputs(*args)

    def command(self, message):
        op = message["op"]
        if not op.startswith("test-"):
            if op == self.slow:
                self.slow = None
                time.sleep(0.4)
            return super().command(message)
        if op == "test-return":
            self.controller.setActiveSheet(self.original)
        sheet, identity = self.page()
        require(not self.doc.URL and sheet.RangeAddress.Sheet == self.original.RangeAddress.Sheet)
        a, b, c = [sheet.getCellByPosition(1, i) for i in range(3)]
        if op == "test-reset":
            sheet.getCellRangeByName("A3:C3").merge(False)
            a.Rows.IsVisible = True
            for cell in (a, b, c):
                cell.NumberFormat = self.neutral
            a.Value = 7.0
            b.Value = 5.0
            c.Formula = ""
        elif op == "test-change":
            a.Value = 8
        elif op == "test-text":
            a.String = "7"
        elif op == "test-expression":
            b.Formula = "=2+3"
        elif op == "test-hidden":
            a.Rows.IsVisible = False
        elif op == "test-merged":
            sheet.getCellRangeByName("B3:C3").merge(True)
        elif op == "test-covered":
            sheet.getCellRangeByName("A3:B3").merge(True)
        elif op == "test-range":
            sheet.getCellRangeByName("D1:K8").setDataArray(tuple((1.0,) * 8 for _ in range(8)))
        elif op == "test-fill":
            c.Value = 98
        elif op == "test-rename":
            sheet.Name = "Changed"
        elif op == "test-switch":
            self.doc.Sheets.insertNewByName("Other", 1)
            self.controller.setActiveSheet(self.doc.Sheets.getByName("Other"))
        elif op == "test-count":
            return dict(hwnd=self.hwnd, identity=identity, sheet=sheet.Name, formula=str(self.reads))
        elif op in ("test-delay-view", "test-delay-write"):
            self.slow = op.split("-")[-1]
        else:
            require(op in ("test-inspect", "test-return"))
        return dict(hwnd=self.hwnd, identity=identity, sheet=sheet.Name,
                    formula="|".join([a.String, b.String, c.Formula, c.String]))

    def disconnect(self):
        super().disconnect()
        require(not self.doc.URL and self.doc.RuntimeUID == self.uid)
        require(self.window.getWindowHandle((), self.win32) == self.hwnd)
        self.doc.setModified(False)
        self.doc.close(True)
        try:
            self.office.terminate()
        except Exception:
            pass
        return True
