# 记事本手工回归

在一次性 Windows 测试账户或虚拟机中运行。新版记事本可能在启动时恢复旧标签，即使当前没有记事本进程。**若已有窗口、存在会话状态、无法确认账户隔离，跳过本项。** 不要清空会话、切换恢复设置或结束其他进程。

## 原生控件回归

以下测试只创建独立进程中的虚构文档，不启动记事本。运行 `.\tests\RichEditLab.ps1 -SystemOnly` 可在系统自带的 `RICHEDIT50W` 上验证后台读写。测试先离线核验系统组件，再用窗口正文和原生变更通知独立检查结果。

本机初测时，窗口正文为 `Delta 42`，UI 自动化接口返回的值多了一个末尾回车。现在仅对已核验的原生 RichEdit 可编辑控件比对两种读取结果。允许 UI 自动化接口把 CRLF 表示为 CR 并附加一个段落符，实际正文和用户输入的结尾空行以原生读数为准。其他不一致会阻止写入。

2026-12-17 在本机连续三轮测试中，英文替换、中文追问、结尾连续两个换行、追加、清空、从空白追加共 18 次写入，每次各产生一次 `EN_CHANGE`。提前取消、变成只读、外部改值和关窗后均未执行旧写入。另一次独立复查也通过。

不带参数时，宿主会尝试使用已安装并核验签名的 Microsoft Store 记事本包中的 `RichEditD2DPT` 控件。本机版本 11.2607.14.0，Windows 拒绝加载 `msptls.dll`，错误码 5，测试标为跳过。没有更改权限或复制组件。以下整应用回归仍需隔离账户。

## 准备唯一测试文件

在干净的测试桌面上，从仓库根目录运行以下 PowerShell 命令。保留终端以便收尾。测试只用键入的本地指令，无需麦克风、模型或接管模式。

```powershell
$ErrorActionPreference = 'Stop'
if (Get-Process -Name Notepad,AirPilot -ErrorAction SilentlyContinue) {
    throw 'SKIP - Notepad or AirPilot is already running'
}
$state = Join-Path $env:LOCALAPPDATA 'Packages\Microsoft.WindowsNotepad_8wekyb3d8bbwe\LocalState'
foreach ($kind in 'TabState','WindowState') {
    $path = Join-Path $state $kind
    if ((Test-Path -LiteralPath $path) -and (Get-ChildItem -LiteralPath $path -Force | Select-Object -First 1)) {
        throw 'SKIP - Notepad has saved session state'
    }
}
.\build.ps1
$marker = 'AirPilot-' + [guid]::NewGuid().ToString('N')
$fixture = New-Item -Path (Join-Path $env:TEMP "$marker.txt") -ItemType File -Value $marker
Write-Host $fixture.Name
Start-Process -FilePath "$env:WINDIR\System32\notepad.exe" -ArgumentList ('"{0}"' -f $fixture.FullName)
```

核对记事本只有一个新窗口、一个文档，文件名和正文中的随机标记都与终端一致。若看到其他标签、窗口或恢复提示，停止测试。运行 `.\out\AirPilot.exe --zh`，确认面板显示「本地指令」，选择带上述随机标记的窗口。

## 逐步核对

每步检查记事本正文。只在确认框指向本轮测试文档时批准。若标注落在其他控件上，立即取消。确认框等待时间为 60 秒，超时须重测该项。

| 场景 | 操作 | 预期结果 |
| --- | --- | --- |
| 预览 | 在「预览」输入 `输入周五例会` | 标注命中正文，随机标记原样保留 |
| 取消 | 点「切换到后台并重新预览」，再点「取消」 | 正文不变 |
| 后台写入 | 在「后台」输入 `Type Friday meeting`，确认一次 | 正文恰为 `Friday meeting`，面板报告读回成功 |
| 追问 | 输入 `改成周一早会`，核对目标后确认一次 | 同一正文变为 `周一早会` |
| 拒绝旧快照 | 输入 `Type Never apply`，在确认前手动将记事本正文改成 `人工修订`，再批准原步骤 | 拒绝原步骤，保留 `人工修订` |
| 关窗 | 输入 `输入不应执行`，在确认前关闭测试文档。若询问保存，选「不保存」。再批准原步骤 | 提示目标不可用，不向其他窗口输入 |

若记事本没有暴露唯一可编辑正文，记录具体提示并停止，不要改用前台接管。若首次写入后标题出现未保存标志，追问被拒绝时请记录标题变化及拒绝原因。安全拒绝与成功写入分开统计。每项记录 Windows 和记事本版本、缩放、从提交或确认到结果的耗时、成功或拒绝、是否误操作。只记录合成内容。

## 收尾

若中途退出，先取消 AirPilot 待执行的步骤。只关闭本轮测试文档并放弃更改，从托盘退出本轮 AirPilot。在同一终端确认测试文件仍为本轮创建的原始内容后清理，最后丢弃测试环境。

```powershell
if ($fixture -and $fixture.Name -eq "$marker.txt" -and
    [System.IO.File]::ReadAllText($fixture.FullName) -ceq $marker) {
    Remove-Item -LiteralPath $fixture.FullName
}
```
