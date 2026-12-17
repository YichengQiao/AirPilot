# AirPilot 开发交接 · v0.1.0

[简体中文首页](README.zh-CN.md) · [English](README.md) · [Windows builds](https://github.com/YichengQiao/AirPilot/actions/workflows/windows.yml)

## 2026-12-17 暂停时的交接

当前分支为 `codex/windows-field-tests`，基于 `v0.1.0`。本轮按 Skydive 公开能力在 Windows 上实测，尚无 Mac 同题结果。测试已暂停，以下是开发快照，尚未发布新版。

- **本机适配**　i9-13900H 和 64 GiB 内存承担双语识别。中文用 4 线程 SenseVoiceSmall int8，英文整句用 6 线程 Whisper Base.en。只用语音和本地指令可启动 [Start-Dictation.cmd](Start-Dictation.cmd)。[Start-AirPilot.cmd](Start-AirPilot.cmd) 额外启用 RTX 4090 Laptop 上的 Qwen3-VL。模型缓存保留在本机，换机见[环境说明](docs/compatibility.md)。
- **已实现**　持续聆听和改口、听写草稿与整句修正、语音滚动、跟随标注、局部图像跟踪、跨窗口复制、关联 Calc 和前台接管保护。最新的[分步指引](docs/parity.md#分步指引与屏幕箭头)能编号并连接 2–6 个控件，支持语音换步，也能在用户填对内容后自动前进。[中文演示](docs/media/walkthrough-zh.gif)。
- **已保存的结果**　分步指引三组独立检查共 3,043 项通过。中英文隔离 Edge 专项 26/26，随后调整了指引回调持有的数据，调整后中英文练习便笺及常规桌面流程通过，未重跑完整专项。此前的听写 28/28、滚动 32/32 属于各自当时的回归，语音输入使用合成音频。
- **恢复测试时优先处理**　[最后一轮旧功能回归](docs/parity.md#暂停前的回归)出现 14 条失败记录，另有 7 条未跑。先区分 Edge 测试页加载、窗口可见性和实际操作失败，再复测单点标注、编号选择和跨页保护。真人麦克风、真实键鼠接管及混合 DPI 仍待验证。

## 之前各轮的开发记录

**2026-12-17 续开发进度**　已在第二台 Windows 电脑上复现首版并完成一轮实测。先看[第二台电脑兼容性报告](docs/compatibility.md)和[双平台 30 题清单](docs/parity.md)。当前工作分支基于 `v0.1.0`，尚未发布。已准备本机模型缓存时，可双击 `Start-AirPilot.cmd`，或运行 `.\tools\Start-Local.ps1 -Vision -Demo`。

**Start here on a second PC.** Build the tagged preview, run both practice workflows, then test a real microphone and a second display. The next milestone is reliable bilingual use in real Windows apps. Use the [paired test plan](docs/parity.md) to evaluate the experience against Skydive on macOS.

**边说边滚动**　双击 [Start-Dictation.cmd](Start-Dictation.cmd)，在 Edge 中打开[从雪线到海](tests/fixtures/voice-scroll.html)。选中该窗口，在「后台」输入「语音滚动项目列表」。核对边框和识别器，批准后试说「向下滚动」「慢一点」「暂停」「继续」「停止」。每次只允许滚动一个区域，最长 30 秒。识别到两次一致的方向后，说完前最多先移半屏。隔离 Edge 最终通过 32/32。按正常速度送入合成音频，五轮中英文测试均在首句说完前读回移动。见[中英文实测、早期失败和复现步骤](docs/parity.md#边说边滚动)。下一步优先验证真人随时插话、英文短句时延、混合 DPI 和 Mac 同题表现。

**边说边写**　双击 [Start-Dictation.cmd](Start-Dictation.cmd) 启动 CPU 双语模式，选择练习便笺，在「后台」输入或说「听写到备注」。核对空白字段，批准后等「可以说话了」再说一句。目标应用会收到草稿和整句修正，停止后保留已写文字。[实时听写与中途接管](docs/parity.md#实时听写与中途接管)中英文隔离 Edge 最终通过 28/28，含四次本地识别合成语音。首段草稿在正文开始后 2.11–2.44 秒写入并读回。下一步分别测真人收音、识别和控件核验用时，优先减少首段等待，并在 Mac 上做同题对照。

**图像跟踪与语音追问**　双击 [Start-AirPilot.cmd](Start-AirPilot.cmd)，在 Edge 打开[图形练习页](tests/fixtures/lab.html)。选中这个窗口和「指引」，试试「跟随绿色三角形」。核对两次授权后点「连续交换」，再问「它移动了吗？」。独显模型只接收一次裁剪图和定位指令，后续由 CPU 在本机比较，最多 30 秒。此功能只跟随固定图框中外观稳定的目标，不用图像坐标点击。窗口切换、遮挡、目标消失或重复会停止跟踪。[实测及复现步骤](docs/parity.md#图像跟踪与实时追问)含中英文键入、边说边换位置的合成语音、拒绝授权和到期测试。下一步需评估真人说话时的延迟、快速画面变化、混合 DPI 及 macOS 同题表现。

**跟随标注继续说**　启动后选练习便笺，问「标题输入框在哪里？」。看到「正在跟随」后，说或输入「在这里填入周五」。预览和指引中需先切换到后台核对，再单独批准。标注最多跟随同一控件 20 秒。页面重排后可以重新定位，控件被遮挡、过期或改值后不会沿用旧请求。中英文隔离 Edge 专项 26/26，包含两条双句合成语音流程。首次绘制核对的 22 个键入样本中位数为 741 毫秒。见[测试方法和早期失败](docs/parity.md#实时标注和就地追问)。下一轮应在真人双语、混合 DPI 和 macOS 对照中复核。

**本轮进度**　新增中英文快捷切换、[关联 Calc 表格](docs/compatibility.md#关联表格)及同名窗口防误操作测试。双语启动配置下，Edge 第 11–14、26 题合成语音共 10/10。中英文各连续停止重启 20 次，未发现旧指令写入。第 22、23 题用实际 Calc 和 Edge 验证了动态公式与合计填表，中英文 4/4。第 27–30 题改值、切页、关窗和跨页追问均明确拒绝旧指令，8/8。原有 13 题键入回归本次复测 26/26，早期三轮 78/78。第 16 题语音观察和第 17 题局部图像标注各 6/6。各项独立统计，详见[结果与失败记录](docs/parity.md)。仍需真人双语、真实键鼠接管、混合 DPI 副屏、隔离记事本及 Mac 同题对照。

**前台连续执行**　「接管」在具名空白字段上新增整组授权。审批时显示应用、进程号和网页来源。执行期间逐字核验，焦点变化、中途改值或用户中断后保留进度。第 24、25 题已有独立的前台信号测试和真人测试入口。隔离 Edge 前台回归中英文 28/28，按键送达由测试程序模拟。见[测试结果与计分边界](docs/parity.md#前台连续执行)，仍需真人前台接管及 Mac 配对测试。

**编号选择和语音澄清**　同名控件会短时标出编号。可以说「选第二个」或「选右侧那个」，核实后再批准。跨窗口复制遇到方向不明，可说「从正文到备注」或 “From Body to Notes”，仍需手选来源窗口。英文第 20 题原句的识别偏差仍保留。见[编号与方向实测](docs/parity.md#编号选择和复制方向)。系统 RichEdit 的末尾段落符已单独适配，详见[原生控件测试](docs/notepad.md#原生控件回归)。

**开口打断与等待变化**　持续聆听中，开口就会撤销旧确认。可以在「在标题填入 Old，然后点击保存」的确认卡出现后直接说「改成 Gold」，再单独批准新标题。新增「等标题变化后，把新值填入备注」，支持准备好新值后再核对写入。详见[实测边界与命令](docs/parity.md#开口打断和等待变化)。

**语音与接管复测**　英文持续聆听用本机 SenseVoice 提供临时标注，Whisper Base.en 转写整句。检测到字段改值再恢复时会撤下标注并拒绝旧写入。英文第 20 题原句的复制方向仍会听错，现在可以手动选择目标、来源窗口和来源字段，核对整段结果后再批准。第 24、25 题已有自动取消信号回归和独立的真人入口，两者分开计分。见[持续聆听和接管](docs/parity.md#持续聆听和接管)。

**本机启动**　双击 `Start-AirPilot.cmd` 使用已准备的缓存，或运行 `.\tools\Start-Local.ps1 -Vision -Bilingual -Demo`。中文语音由 SenseVoice 处理，英文整句由 Whisper Base.en 处理。在麦克风菜单切换。视觉模型使用 RTX 4090 Laptop。其他电脑需另备[语音与模型缓存](docs/local-speech.md)和可选的 Calc 程序。

## 1. 换机后先复现首版

在 Windows 10/11 x64 上使用 PowerShell、Git 和 .NET Framework 4.8。桌面要处于登录、解锁状态。无需安装 Visual Studio、Python、Node 或模型。只想试用时直接下载[便携版](https://github.com/YichengQiao/AirPilot/releases/tag/v0.1.0)。

```powershell
git clone https://github.com/YichengQiao/AirPilot.git
cd AirPilot
git log -1 --oneline
git rev-parse v0.1.0
.\build.ps1
.\out\AirPilot.exe --zh --demo
```

以上命令运行主分支。严格复现首版时，在构建前执行 `git switch --detach v0.1.0`。要继续开发，先从托盘退出程序，再回到最新主分支创建工作分支。

```powershell
git switch main
git pull --ff-only
git switch -c codex/windows-field-tests
```

第一次验收请用「练习便笺」。先在预览中输入 `在标题填入周五例会`，确认标题为空。切到后台确认执行，再输入 `改成周一早会`。切到指引后说或输入 `点击保存`，确认保存计数不变。回到后台批准一次，计数应变为 1。

- 不用搬运 `out`、`dist`、`.build`。编译和测试会重建这些目录。模型运行时、权重、语音包单独配置。
- 不用复制 `%LOCALAPPDATA%\AirPilot\settings.bin`。它用原 Windows 账户的 DPAPI 加密。请在新电脑上重新配置模型、密钥和语音识别器。
- 如果重复启动只唤起旧窗口，请从托盘完全退出，再带 `--zh --demo` 或 `--en --demo` 启动。程序按用户会话限制单实例。
- 需要脱机迁移源码时，可在原电脑执行 `git bundle create AirPilot.bundle --all`，复制文件后在新电脑执行 `git clone AirPilot.bundle AirPilot`，再进入目录并执行 `git remote set-url origin https://github.com/YichengQiao/AirPilot.git`。

## 2. 可重复的检查

先退出日常使用的 AirPilot。下面的本地测试使用合成数据或独立测试窗口。脚本失败时先看首条异常，避免跳过断言直接发布。

```powershell
.\build.ps1
.\tests\ModelTests.ps1
.\tests\BridgeTests.ps1
.\tests\VoiceTests.ps1
.\tests\ScrollSpeechTests.ps1
.\tests\ScrollMotionTests.ps1
.\tests\DictationTextTests.ps1
.\tests\DictationGuardTests.ps1
.\tests\MicTrial.ps1 -SelfTest
.\tests\GeometryTests.ps1
.\tests\TransferTests.ps1
.\tests\WatchRequestTests.ps1
.\tests\SheetRequestTests.ps1
python -I -S -B .\tests\SenseTests.py
python -I -S -B .\tests\CalcWorkerTests.py
.\tools\Package.ps1
.\tests\PackagingTests.ps1
```

桌面测试逐条执行。运行中不要拖动窗口或输入文字。两个交互测试都应输出 `PASS desktop workflow`。`NativeMatrix` 会开启多批专用窗口，完整检查需要一些时间。

```powershell
.\build.ps1 -TestHost
.\.build\InteractiveTests.exe --zh
.\.build\InteractiveTests.exe
.\tests\NativeSmoke.ps1
.\tests\NativeMatrix.ps1
.\tests\EdgeTests.ps1
.\tests\BrowserLab.ps1
.\tests\BrowserLab.ps1 -ScrollSafetyOnly
.\tests\BrowserLab.ps1 -ChoiceSafetyOnly
.\tests\BrowserLab.ps1 -ListMutationOnly
.\tests\BrowserLab.ps1 -Case 27,28,29,30
.\tests\BrowserLab.ps1 -ListeningOnly
.\tests\BrowserLab.ps1 -SteeringOnly
.\tests\BrowserLab.ps1 -WatchCopyOnly
.\tests\BrowserLab.ps1 -WatchTypingOnly
.\tests\BrowserLab.ps1 -TakeoverCase 24,25
.\tests\DriveGuardTests.ps1
.\tests\SequenceTests.ps1
.\tests\RunProgressTests.ps1
.\tests\BrowserLab.ps1 -DriveSignalCase (324..337)
.\tests\CrossAppTests.ps1
.\tests\EdgeSurface.ps1 -Live
.\tests\BrowserLab.ps1 -PictureSafetyOnly
.\tools\LocalVision.ps1 -Port 18335 -OnReady { .\tests\BrowserLab.ps1 -PictureOnly }
.\tools\LocalSpeech.ps1 -OnReady { .\tests\BrowserLab.ps1 -SpokenWatchOnly }
.\tests\TransferTests.ps1
.\tests\WatchRequestTests.ps1 -Desktop
```

- `.\tests\NativeSmoke.ps1 -Drive` 会控制前台鼠标、键盘。只在可独占的测试桌面上运行。
- 用 `.\tests\BrowserLab.ps1 -ChoiceReplyOnly` 复测编号与切换同名标签。用 `.\tests\CrossAppTests.ps1 -DirectionReply` 回放原句和补充方向。用 `.\tests\RichEditLab.ps1 -SystemOnly` 测试独立原生编辑器。
- 缓存了英文模型时，用 `.\tests\CrossAppTests.ps1 -ClarifySpeech` 复测英文第 20 题。测试会保留识别错误，并验证取消、来源改名和手动选定字段后的写入。
- 真实录音使用[真人逐句验收](docs/voice.md#真人逐句验收)。`.\tests\MicTrial.ps1 -Synthetic` 只做中英文合成音频自检，不开启麦克风。
- `.\tests\VoiceBenchmark.ps1` 需要相应 Windows 语音引擎。[合成语音结果](docs/voice.md)不能代替真人测试。
- 用 `.\tools\Prepare-Calc.ps1 -Download` 准备可选表格程序，随后运行 `.\tests\BrowserLab.ps1 -SheetCase 22,23`。双语语音、重启和跨窗口测试命令见[专项复测](docs/parity.md#本机双语配置与表格复测)。
- [本机模型复现步骤](docs/models.md)包括 CPU 推理服务和真实练习窗口写入。云端适配器目前主要由协议样例覆盖。
- `.\tools\Showcase.ps1` 读取中英文交互测试的截图，重新生成 `docs/media`。发布前检查每一帧，只保留合成示例内容。
- Windows CI 配置覆盖构建、模型协议、MCP、语音回调、坐标计算和打包。真实桌面、麦克风和模型测试需要另外执行。

## 3. 下一台电脑的第一项工作

已建立[兼容性报告](docs/compatibility.md)。后续优先补齐[隔离记事本](docs/notepad.md)、真人双语麦克风、混合 DPI 实机和接管中断，保留原生基线。每轮只记录虚构示例，将成功、主动拒绝、误操作和耗时分开。

| 优先级 | 提议的任务 | 合并前的验收条件 |
| --- | --- | --- |
| P0 | 在练习便笺、记事本、Edge 离线表单验证预览、写入、取消和追问 | 至少 10 个可重复场景。切换标签、改值、重名窗口、关窗后，不得把旧指令写进新目标。每个失败补一项回归测试 |
| P0 | 用真实麦克风测试按住说话和持续聆听，包括纠正、停止、再启动 | 普通话与英语各 20 句，分开记录转写和动作成功率。连续 20 次停止与重启后旧指令不得执行 |
| P0 | 验证多显示器、混合 DPI 和接管中断 | 覆盖 100%、125%、150%、200% 及负坐标副屏。标注命中目标，无越窗点击。移动鼠标或按键后不得继续派发后续动作 |
| P1 | 测一个真实视觉模型和一个本地模型，比较控件与图像输入 | 用无私密数据的 10 项任务，记录首步延迟、完成率与出错步骤。拒绝授权时无模型请求，失败的写入不自动重试 |
| P1 | 改善首次运行的诊断 | 缺识别器、快捷键冲突、模型服务离线、空白截图都显示中英文原因并给出可行的下一步 |

## 4. 从预览版走向日常使用

| 里程碑 | 重点 | 完成标准 |
| --- | --- | --- |
| v0.1.x | 可靠性 | 解决上表 P0，公开第二台机器的可复现结果。保留现有[原生控件基线](docs/native-tests.md) |
| v0.2 | 语音与连续操作 | 增加流式转写、打断后重规划和可见的任务进度。记录从说完到看到预览的中位数与 P95，按模型和设备拆分 |
| v0.3 | 真实应用与视觉指引 | 建立浏览器、文档和表格的公开样例。覆盖滚动后重新定位、图像坐标校正和无法验证时转人工 |
| v0.4 | 分发与体验 | 在干净系统验证便携版与安装版，完善签名、更新校验、回滚、无障碍和故障诊断 |
| 1.0 评估 | 与 macOS 工作流同题对测 | 固定 30 个中英文任务、同一模型和明确的结果检查。公布完成率、耗时、人工干预次数和误操作。未实际完成对测前不声称体验等同 |

## 5. 代码入口

| 需要改什么 | 从哪里读 |
| --- | --- |
| 启动、界面、设置 | [App.cs](src/App.cs)、[Cockpit.cs](src/Cockpit.cs)、[Preferences.cs](src/Preferences.cs) |
| 授权、连续操作、停止 | [Session.cs](src/Session.cs)、[Sequence.cs](src/Sequence.cs)、[Shortcuts.cs](src/Shortcuts.cs) |
| 选择重名控件、滚动后定位、跨窗口复制 | [Clarify.cs](src/Clarify.cs)、[Reveal.cs](src/Reveal.cs)、[Transfer.cs](src/Transfer.cs) |
| 语音起点、跨窗口指令、浏览器图片预览 | [Listening.cs](src/Listening.cs)、[TransferRequest.cs](src/TransferRequest.cs)、[PictureGuide.cs](src/PictureGuide.cs) |
| 一句听写、稳定草稿、录音与字段核验 | [LiveDictation.cs](src/LiveDictation.cs)、[DictationText.cs](src/DictationText.cs)、[VoiceInput.cs](src/Voice/VoiceInput.cs)、[Dictation.cs](src/Native/Dictation.cs) |
| 语音滚动授权、口令、暂停与位置核验 | [VoiceScroll.cs](src/VoiceScroll.cs)、[ScrollSpeech.cs](src/ScrollSpeech.cs)、[ScrollMotion.cs](src/ScrollMotion.cs)、[LiveScroll.cs](src/Native/LiveScroll.cs) |
| 中英文规则、追问、目标校验 | [Local.cs](src/Local.cs)、[Contracts.cs](src/Contracts.cs) |
| 窗口身份、控件树、后台操作、接管 | [Native](src/Native/)、[Overlay.cs](src/Overlay.cs)、[Monitor.cs](src/Monitor.cs) |
| 模型、语音、MCP | [Models](src/Models/)、[Voice](src/Voice/)、[Bridge](src/Bridge/) |
| 可丢弃的练习应用与端到端测试 | [Practice.cs](src/Practice.cs)、[InteractiveTests.cs](tests/InteractiveTests.cs) |
| 打包与展示 | [tools](tools/)、[Windows CI](.github/workflows/windows.yml)、[安装说明](docs/packaging.md) |

发布后续版本时，同步修改 `src/App.cs` 的版本、`tools/START-HERE.txt`、两个 README 的下载链接和安装说明。重新构建、跑测试、打包，确认 ZIP、校验文件和 Git 标签来自同一次发布。
