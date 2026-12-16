# AirPilot 开发交接 · v0.1.0

[简体中文首页](README.zh-CN.md) · [English](README.md) · [Windows builds](https://github.com/YichengQiao/AirPilot/actions/workflows/windows.yml)

**Start here on a second PC.** Build the tagged preview, run both practice workflows, then test a real microphone and a second display. The next milestone is reliable bilingual use in real Windows apps. Feature parity with Freefall on macOS remains a goal.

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
```

- `.\tests\NativeSmoke.ps1 -Drive` 会控制前台鼠标、键盘。只在可独占的测试桌面上运行。
- `.\tests\VoiceBenchmark.ps1` 需要相应 Windows 语音引擎。[合成语音结果](docs/voice.md)不能代替真人测试。
- [本机模型复现步骤](docs/models.md)包括 CPU 推理服务和真实练习窗口写入。云端适配器目前主要由协议样例覆盖。
- `.\tools\Showcase.ps1` 读取中英文交互测试的截图，重新生成 `docs/media`。发布前检查每一帧，只保留合成示例内容。
- Windows CI 覆盖构建、模型协议、MCP 和打包。桌面、麦克风和真实模型测试需要另外执行。

## 3. 下一台电脑的第一项工作

**先做一份第二台电脑的兼容性报告。** 建议新建 `docs/compatibility.md`，记录 Windows build、应用版本、屏幕数量、缩放、识别器、语言、输入方式及失败原因。只记录虚构示例。每种任务分别记录成功、主动拒绝、误操作和耗时。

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
| 授权、执行循环、停止 | [Session.cs](src/Session.cs)、[Shortcuts.cs](src/Shortcuts.cs) |
| 中英文规则、追问、目标校验 | [Local.cs](src/Local.cs)、[Contracts.cs](src/Contracts.cs) |
| 窗口身份、控件树、后台操作、接管 | [Native](src/Native/)、[Overlay.cs](src/Overlay.cs)、[Monitor.cs](src/Monitor.cs) |
| 模型、语音、MCP | [Models](src/Models/)、[Voice](src/Voice/)、[Bridge](src/Bridge/) |
| 可丢弃的练习应用与端到端测试 | [Practice.cs](src/Practice.cs)、[InteractiveTests.cs](tests/InteractiveTests.cs) |
| 打包与展示 | [tools](tools/)、[Windows CI](.github/workflows/windows.yml)、[安装说明](docs/packaging.md) |

发布后续版本时，同步修改 `src/App.cs` 的版本、`tools/START-HERE.txt`、两个 README 的下载链接和安装说明。重新构建、跑测试、打包，确认 ZIP、校验文件和 Git 标签来自同一次发布。
