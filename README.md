<p align="center">
  <img src="docs/media/airpilot-en.png" alt="AirPilot — Say the next step. Watch it happen." width="100%">
</p>

<p align="center">
  <a href="https://github.com/YichengQiao/AirPilot/releases/download/v0.1.0/AirPilot-0.1.0-win-x64.zip"><strong>Download for Windows x64</strong></a>
  &nbsp; · &nbsp; <a href="README.zh-CN.md">简体中文</a>
  &nbsp; · &nbsp; <a href="#build-from-source">Build</a>
  &nbsp; · &nbsp; <a href="PLAN.md">Roadmap</a>
</p>

<p align="center">
  <a href="https://github.com/YichengQiao/AirPilot/actions/workflows/windows.yml"><img alt="Windows build" src="https://github.com/YichengQiao/AirPilot/actions/workflows/windows.yml/badge.svg"></a>
  <a href="https://github.com/YichengQiao/AirPilot/releases/tag/v0.1.0"><img alt="v0.1.0 preview" src="https://img.shields.io/badge/v0.1.0-preview-6559c8"></a>
  <a href="LICENSE"><img alt="MIT license" src="https://img.shields.io/badge/license-MIT-258275"></a>
</p>

**AirPilot is a native voice and screen assistant for Windows.** Pick a window and say “Fill Title with Weekly review.” AirPilot shows you the field. Approve the edit, then say “Change to Monday sync.” The first run works offline with typed commands, without an account or API key.

![AirPilot previews the Title field, asks for approval, fills a practice note, points to Save, then clicks it once after approval.](docs/media/demo-en.gif)

*Eight screenshots from the desktop test, shown at two seconds per step. The practice note runs in its own process and discards its contents on close.*

## Try the practice note

1. Download the [portable ZIP and SHA-256 checksum](https://github.com/YichengQiao/AirPilot/releases/tag/v0.1.0). Extract the entire ZIP and open `AirPilot.exe`. This preview is unsigned. See [installation and verification](docs/packaging.md).
2. Choose **Try a practice note**. In **Preview**, type `Fill Title with Weekly review` and press Enter. The field stays blank.
3. Choose **Review in Background**, check the proposed text, then **Run once**. AirPilot reads the field back. Try `Change to Monday sync`.
4. Switch to **Guide** and try `Click Save`. The button lights up. Switch to **Background** and repeat the request to approve a real click.

Hold **Ctrl + Alt + V** to speak, release to check the transcript, then press **Enter**. **Ctrl + Alt + Space** toggles the panel. Press **Esc twice** to stop. Speech needs a matching Windows recognizer or a local Whisper service.

## Choose how much help you want

| Mode | What happens |
| --- | --- |
| Preview | Inspect one proposed action before anything changes. This is the default. |
| Guide | Get an explanation or an on-screen marker and operate the app yourself. |
| Background | Fill a named field, toggle a checkbox, invoke a button or scroll without moving your pointer. Support depends on the app's controls. |
| Drive | Approve one foreground action, including supported keyboard and pointer operations. Move the mouse or press a key to interrupt. |

AirPilot binds a task to one window, checks the target again after approval and stops when it cannot verify a model-driven action. **Check the destination app after a click.** A button accepting a click does not prove that a document was saved. Some custom-drawn, elevated and GPU-rendered windows provide limited controls or blank images.

## Bring a model when you need one

- **[Local commands and speech](docs/voice.md)** cover English and Mandarin input, push-to-talk, continuous listening, WAV transcription and spoken replies. Continuous listening submits recognized phrases automatically.
- **[Optional planners](docs/models.md)** include Ollama, LM Studio, OpenAI, Anthropic, Gemini, OpenRouter and OpenAI-compatible servers. The default runs direct commands locally. No model weights ship in the ZIP.
- **[MCP proposals](docs/bridge.md)** let a local client suggest text for your review. The bridge is off by default. The client cannot approve an action or read the screen.

When you allow a model for a task, it can receive your request, recent steps, the selected window's title and control contents. Window images are optional. Avoid sensitive windows. Settings use Windows DPAPI for the current user. Saving recent commands is opt-in.

## Build from source

Use Windows 10 or 11 x64 with .NET Framework 4.8, Git and PowerShell. The build uses the Windows C# compiler and WPF. No NuGet restore is needed.

```powershell
git clone https://github.com/YichengQiao/AirPilot.git
cd AirPilot
.\build.ps1
.\out\AirPilot.exe --en --demo
```

## What has been tested

| Check | Evidence on the development PC |
| --- | --- |
| [Windows controls](docs/native-tests.md) | 30 actions × 3 runs passed in dedicated WinForms windows, plus 20 rounds of boundary checks. |
| [Desktop workflow](tests/InteractiveTests.cs) | English and Chinese practice runs checked preview, cancellation, follow-up edits, guidance and exactly one save. |
| [Speech](docs/voice.md) | 27 of 30 synthesized clips matched. Human voices and room noise still need testing. |
| [Model planning](docs/models.md) | Protocol fixtures and a local CPU model writing to two practice windows. Live cloud accounts remain unverified. |

To contribute, start with the [handoff and test plan](PLAN.md). Reports with a Windows build, app version, display scale, a harmless command and the observed result are especially useful. Leave out private screenshots, keys and personal data.

[MIT](LICENSE) · Independent Windows implementation inspired by [Freefall](https://github.com/walidboulanouar/freefall) and [OpenAI Skydive](https://openai.com/index/meet-skydive/). AirPilot is unaffiliated with either project.
