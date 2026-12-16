<p align="center">
  <img src="docs/media/airpilot-zh.png" alt="AirPilot · Windows 开源语音与屏幕助手" width="100%">
</p>

<p align="center">
  <a href="https://github.com/YichengQiao/AirPilot/releases/download/v0.1.0/AirPilot-0.1.0-win-x64.zip"><strong>下载 Windows x64 便携版</strong></a>
  &nbsp; · &nbsp; <a href="README.md">English</a>
  &nbsp; · &nbsp; <a href="#从源码运行">源码构建</a>
  &nbsp; · &nbsp; <a href="PLAN.md">换机开发与路线图</a>
</p>

**AirPilot 是一款 Windows 原生语音与屏幕助手。** 选中一个窗口，说「在标题填入周五例会」，先看它标出哪个输入框。确认写入后，再说「改成周一早会」，它会检查上一次编辑的字段和内容。第一次体验可以全程离线打字，无需注册或配置密钥。

![从预览标题、确认写入、追问修改到指引保存和单次执行](docs/media/demo-zh.gif)

*动图由桌面测试中的八组实际画面合成，每步展示两秒。练习便笺是独立进程，关窗后内容消失。*

## 试试这四步

1. 从[发布页](https://github.com/YichengQiao/AirPilot/releases/tag/v0.1.0)下载 ZIP 和校验文件，核对 SHA-256，完整解压后打开 `AirPilot.exe`。预览版未经代码签名。详见[安装与校验](docs/packaging.md)。
2. 选择「打开练习便笺」，保持「预览」，输入 `在标题填入周五例会`，按 Enter。标题框被标出，内容仍为空。
3. 点「切换到后台并重新预览」，核对内容后点「确认执行」。看到文字读回结果后，试试 `改成周一早会` 或 `在备注填入明天上午十点`。
4. 切换到「指引」，输入 `点击保存`，按钮会被标出。切回「后台」后重复这条指令，确认执行，再看便笺上的保存次数。

按住 **Ctrl + Alt + V** 说话，松开核对文字，按 **Enter** 提交。**Ctrl + Alt + 空格** 唤起或隐藏面板，**连按两次 Esc** 停止任务。语音输入需要对应的 Windows 桌面语音识别包或本机 Whisper 服务。

## 四种操作方式

| 模式 | 适合做什么 |
| --- | --- |
| 预览 | 默认模式。先看准备操作哪个控件，不输入、不点击。 |
| 指引 | 让 AirPilot 指出位置或解释步骤，自己动手操作。 |
| 后台 | 通过 Windows 控件接口填写、勾选、点击或滚动，鼠标保留在原处。 |
| 接管 | 单次批准前台键鼠操作。移动鼠标或按键可中断。 |

每个任务绑定一个窗口。批准后会再次检查目标。模型执行的步骤若无法核实结果，任务会停下。**点击后请检查目标应用的实际状态**，尤其是保存、提交等操作。某些自绘控件、管理员窗口和硬件加速窗口可能无法读取或截屏。

## 语音、模型和隐私

- [语音配置](docs/voice.md)支持按住说话、持续聆听、导入 WAV 和朗读回复。持续聆听会自动提交识别出的语句，初次建议保留预览模式。
- [模型配置](docs/models.md)可选 Ollama、LM Studio、OpenAI、Anthropic、Gemini、OpenRouter 或 OpenAI 兼容服务。默认仅匹配本地指令，安装包不带模型权重。
- [本机 MCP 提案](docs/bridge.md)默认关闭。启用后，客户端可以把建议送入输入框，由你检查并提交。客户端不能读取屏幕或批准动作。

授权模型处理任务后，指令、近期步骤、窗口标题和控件内容可能发送到所选服务。窗口截图可单独开启。请避开敏感窗口。设置使用当前 Windows 账户的 DPAPI 加密，保存历史指令需要手动启用。

## 从源码运行

需要 Windows 10 或 11 x64、.NET Framework 4.8、Git 和 PowerShell。使用系统 C# 编译器和 WPF，无需还原 NuGet 包。

```powershell
git clone https://github.com/YichengQiao/AirPilot.git
cd AirPilot
.\build.ps1
.\out\AirPilot.exe --zh --demo
```

## 首版验证范围

| 测试 | 开发机上的结果 |
| --- | --- |
| [Windows 控件](docs/native-tests.md) | 专用 WinForms 窗口中 30 项操作各跑 3 轮，90 次通过。另有 20 轮边界检查。 |
| [桌面交互](tests/InteractiveTests.cs) | 中英文练习便笺均通过预览、取消、追问、指引和单次保存验证。 |
| [中英文语音](docs/voice.md) | 30 条合成语音有 27 条匹配。真人声和环境噪声仍需验证。 |
| [模型规划](docs/models.md) | 已测协议样例和本地 CPU 小模型写入中英文练习便笺。云服务尚未逐家实测。 |

想参与开发，可以从[换机步骤和开发计划](PLAN.md)开始。反馈兼容性时，请附 Windows 版本、应用版本、显示缩放、可公开的示例指令和实际结果。请勿上传个人截图、凭据或私密信息。

[MIT 许可](LICENSE) · AirPilot 是独立开发的 Windows 项目，灵感来自 [Freefall](https://github.com/walidboulanouar/freefall) 和 [OpenAI Skydive](https://openai.com/index/meet-skydive/)，与两者均无隶属关系。
