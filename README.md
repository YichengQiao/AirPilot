<p align="center">
  <img src="docs/media/airpilot-en.png" alt="AirPilot — Say the next step. Watch it happen." width="100%">
</p>

<p align="center">
  <a href="https://github.com/YichengQiao/AirPilot/releases/download/v0.1.0/AirPilot-0.1.0-win-x64.zip"><strong>Download v0.1.0 for Windows x64</strong></a>
  &nbsp; · &nbsp; <a href="README.zh-CN.md">简体中文</a>
  &nbsp; · &nbsp; <a href="#build-from-source">Build</a>
  &nbsp; · &nbsp; <a href="PLAN.md">Roadmap</a>
</p>

<p align="center">
  <a href="https://github.com/YichengQiao/AirPilot/actions/workflows/windows.yml"><img alt="Windows build" src="https://github.com/YichengQiao/AirPilot/actions/workflows/windows.yml/badge.svg"></a>
  <a href="https://github.com/YichengQiao/AirPilot/releases/tag/v0.1.0"><img alt="v0.1.0 preview" src="https://img.shields.io/badge/v0.1.0-preview-6559c8"></a>
  <a href="LICENSE"><img alt="MIT license" src="https://img.shields.io/badge/license-MIT-258275"></a>
</p>

**AirPilot is a native voice and screen assistant for Windows.** Pick a window and try “Fill Title with Project review, then fill Notes with Friday at 10, then click Save.” Numbers appear on the actual controls. Review each step and stop anywhere. The practice note works offline without an account or API key.

![AirPilot marks three controls on the practice note, verifies two edits and asks before clicking Save.](docs/media/steps-en.gif)

*The six screenshots above show the [0.2.0 development build](#build-from-source), two seconds per frame. The [v0.1.0 download](https://github.com/YichengQiao/AirPilot/releases/tag/v0.1.0) runs [one instruction at a time](docs/media/demo-en.gif).*

## Try a sequence in the development build

Open the practice note. In **Preview** or **Guide**, pause while typing to see the matched controls. Windows speech can do the same as partial transcripts arrive. Drafts use local control names only. AirPilot takes no screenshots and calls no model for this preview.

- Join two to six actions on different named controls with “then”. Keep button clicks last. Use quotes to keep a phrase like “Write, then read” together.
- In **Background**, check each proposed change. AirPilot rechecks the fields before it clicks. If you edit a field while Save is pending, the remaining steps stop. Completed changes stay in place.
- A configured planner may need your help after it clicks a button. Check the result in the app and choose **Verified, continue** to share a fresh observation for the next step.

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

AirPilot binds a task to one window, checks the target again after approval and pauses when it cannot verify a model-driven action. **Check the destination app after a click.** A button accepting a click does not prove that a document was saved. Some custom-drawn, elevated and GPU-rendered windows provide limited controls or blank images.

## Bring a model when you need one

- **[Local commands and speech](docs/voice.md)** cover English and Mandarin input, push-to-talk, continuous listening, WAV transcription and spoken replies. Continuous listening submits recognized phrases automatically.
- **[Optional planners](docs/models.md)** include Ollama, LM Studio, OpenAI, Anthropic, Gemini, OpenRouter and OpenAI-compatible servers. The default runs direct commands locally. No model weights ship in the ZIP.
- **[MCP proposals](docs/bridge.md)** let a local client suggest text for your review. The bridge is off by default. The client cannot approve an action or read the screen.

When you allow a model for a task, it can receive your request, recent steps, the selected window's title and control contents. Window images are optional. Avoid sensitive windows. Settings use Windows DPAPI for the current user. Saving recent commands is opt-in.

## Build from source

Use Windows 10 or 11 x64 with .NET Framework 4.8, Git and PowerShell. The build uses the Windows C# compiler and WPF. No NuGet restore is needed.

```powershell
git clone -b codex/voice-guided-tasks https://github.com/YichengQiao/AirPilot.git
cd AirPilot
.\build.ps1
.\out\AirPilot.exe --en --demo
```

## What has been tested

| Check | Evidence on the development PC |
| --- | --- |
| [Windows controls](docs/native-tests.md) | 30 actions × 3 runs passed in dedicated WinForms windows, plus 20 rounds of boundary checks. |
| [Application checks](docs/compatibility.md) | 11 checks passed in an offline Edge form and 7 in the open-source simple-notepad editor. |
| [Sequences](tests/SequenceTests.cs) | Both languages covered numbered previews, partial cancellation, stale values and a change while Save was pending. |
| [Desktop workflow](tests/InteractiveTests.cs) | English and Chinese practice runs checked preview, cancellation, follow-up edits, guidance and exactly one save. |
| [Speech](docs/voice.md) | 27 of 30 synthesized clips matched. Human voices and room noise still need testing. |
| [Model planning](docs/models.md) | A local vision model found the right region in two layouts and selected Save in both languages. Live cloud accounts remain unverified. |

To contribute, start with the [handoff and test plan](PLAN.md). Reports with a Windows build, app version, display scale, a harmless command and the observed result are especially useful. Leave out private screenshots, keys and personal data.

[MIT](LICENSE) · Independent Windows implementation inspired by [Freefall](https://github.com/walidboulanouar/freefall) and [OpenAI Skydive](https://openai.com/index/meet-skydive/). AirPilot is unaffiliated with either project.
