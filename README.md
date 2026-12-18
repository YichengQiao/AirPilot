<p align="center">
  <img src="docs/media/airpilot-en.png" alt="AirPilot — Say the next step. Watch it happen." width="100%">
</p>

<p align="center">
  <a href="https://github.com/YichengQiao/AirPilot/releases/download/v0.2.0/AirPilot-0.2.0-win-x64.zip"><strong>Download v0.2.0 preview for Windows x64</strong></a>
  &nbsp; · &nbsp; <a href="README.zh-CN.md">简体中文</a>
  &nbsp; · &nbsp; <a href="#build-from-source">Build</a>
  &nbsp; · &nbsp; <a href="docs/compatibility.md">Compatibility</a>
</p>

<p align="center">
  <a href="https://github.com/YichengQiao/AirPilot/actions/workflows/windows.yml"><img alt="Windows build" src="https://github.com/YichengQiao/AirPilot/actions/workflows/windows.yml/badge.svg"></a>
  <a href="https://github.com/YichengQiao/AirPilot/releases/tag/v0.2.0"><img alt="v0.2.0 preview" src="https://img.shields.io/badge/v0.2.0-preview-6559c8"></a>
  <a href="LICENSE"><img alt="MIT license" src="https://img.shields.io/badge/license-MIT-258275"></a>
</p>

**AirPilot is a native voice and screen assistant for Windows.** Pick a window and say “Fill Title with Weekly review.” AirPilot shows you the field. Approve the edit, then say “Change to Monday sync.” The first run works offline with typed commands, without an account or API key.

**New in v0.2.0** · [Correct a request before the preview appears](docs/voice.md#correct-a-request-before-the-preview-appears) or [work across two paired windows](docs/voice.md#switch-windows-while-listening). The ZIP includes the app and an offline practice note. Speech needs a recognizer. The [bilingual setup](docs/local-speech.md#双语快捷切换) uses scripts from the source tree and two separate models.

**Source builds only** · You can [type a correction after a spoken preview](docs/voice.md#review-a-spoken-preview) or [copy a field to a paired window](docs/voice.md#copy-a-field-to-another-window). [Set up offline speech](docs/voice.md#offline-speech-in-source-builds) from the panel and check a synthetic phrase with the mic off. Import a cache or download about 258 MB. This option needs no Python and is not included in v0.2.0.

![AirPilot previews the Title field, asks for approval, fills a practice note, points to Save, then clicks it once after approval.](docs/media/demo-en.gif)

*Eight screenshots from the desktop test, shown at two seconds per step. The practice note runs in its own process and discards its contents on close.*

## Try the practice note

1. Download the [portable ZIP and SHA-256 checksum](https://github.com/YichengQiao/AirPilot/releases/tag/v0.2.0). Extract the entire ZIP and open `AirPilot.exe`. This preview is unsigned. See [installation and verification](docs/packaging.md).
2. Choose **Try a practice note**. In **Preview**, type `Fill Title with Weekly review` and press Enter. The field stays blank.
3. Choose **Review in Background**, check the proposed text, then **Run once**. AirPilot reads the field back. Try `Change to Monday sync`.
4. Switch to **Guide** and try `Click Save`. The button lights up. Switch to **Background** and repeat the request to approve a real click.

[How did your first run go?](https://github.com/YichengQiao/AirPilot/issues/new?template=first-run.md) Tell us which step worked or where you got stuck. Use sample text only.

Hold **Ctrl + Alt + V** to speak, release to check the transcript, then press **Enter**. **Ctrl + Alt + Space** toggles the panel. Press **Esc twice** to stop. Speech needs a matching Windows recognizer or a local Whisper service.

## Choose how much help you want

| Mode | What happens |
| --- | --- |
| Preview | Inspect one proposed action before anything changes. This is the default. |
| Guide | Get an explanation or an on-screen marker and operate the app yourself. |
| Background | Fill a named field, toggle a checkbox, invoke a button or scroll without moving your pointer. Support depends on the app's controls. |
| Drive | Approve keyboard and pointer actions individually or review a complete local form plan. Move the mouse or press a key to interrupt. |

For more time to follow or interrupt the pointer, open **Settings → Control & history → Mouse speed in Drive** and choose **Normal** or **Slow**. **Preview speed** moves only the sample icon inside the panel. [See the three speeds and measurements](docs/parity.md#接管时的鼠标速度).

AirPilot binds a task to one window, checks the target again after approval and stops when it cannot verify a model-driven action. **Check the destination app after a click.** A button accepting a click does not prove that a document was saved. Some custom-drawn, elevated and GPU-rendered windows provide limited controls or blank images.

## Bring a model when you need one

- **[Local commands and speech](docs/voice.md)** cover English and Mandarin input, push-to-talk, continuous listening, WAV transcription and spoken replies. Continuous listening submits recognized phrases automatically.
- **[Optional planners](docs/models.md)** include Ollama, LM Studio, OpenAI, Anthropic, Gemini, OpenRouter and OpenAI-compatible servers. The default runs direct commands locally. No model weights ship in the ZIP.
- **[Custom instructions](docs/models.md#custom-instructions)** let you save a response style or default values for a provider. You can read the full text or leave it out of a task when you approve model access.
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

## More things to try

**Walk through a form.** Open the practice note and enter “Show me Title, Notes and Save in order”. Say or type “Next step”, “Go back” or “End guide”. In Guide, try “Fill Title with Plan, then fill Notes with Friday, then click Save”. Type the two values yourself. The highlight advances as each value matches and leaves Save for you to click. [Test results and known issues](docs/parity.md#分步指引与屏幕箭头).

![The walkthrough moves from Title to Notes and then to Save in the practice note](docs/media/walkthrough-en.gif)

**[Stop a task and keep listening](docs/voice.md#stop-a-task-and-keep-listening).** Select a window and choose **Listen** below the prompt. Choose **Stop task** or say “Drop this task” on its own to cancel the current review and stay on mic. You can also type a correction and click Send. **End voice**, saying “Stop” or pressing Esc twice ends both the task and listening.

**[See live captions](docs/voice.md#live-captions).** With **Listen** on, the meter and provisional words appear above the prompt. Long captions keep the latest words in view. Start typing to dismiss the phrase. Erasing your draft won’t submit the old phrase.

**[Correct a request as you speak](docs/voice.md#correct-a-request-before-the-preview-appears).** In Preview, click **Listen** and say “Fill Notes with Green”. You can follow immediately with “Use Title instead” to change the field or “Change to Gold” to change the text. Once you see the revised preview, say “Review this step”. Check the field and value, then click **Run once** to write.

**[Correct the text before writing](docs/voice.md#keep-the-original-text-or-edit-it).** If a spoken fill suggests `Api` for `api.`, say “Use the original” to keep the period or choose **Edit text** to enter `api`. Check the new review and approve once.

**[Switch windows while listening](docs/voice.md#switch-windows-while-listening).** In hands-free mode, click the window name at the top. You can also say or type “Switch windows” on its own. The microphone turns off and pending approvals are canceled. Pick a window to start listening again with the same speech settings, or choose **Back** to leave the microphone off. During dictation, the phrase counts as text.

**[Move between two windows](docs/voice.md#go-back-and-forth-without-reopening-the-list).** Check **Pair for this session** when choosing another window. Try “Switch back to the previous window and fill Notes with Red”. Wait for the preview in the new window, then say “Change to Gold”. Check the destination and text before approving the write. If a local command cannot find a control, choose [Edit transcript](docs/voice.md#edit-an-unmatched-transcript) to correct it before sending.

**[Check or uncheck a box](docs/voice.md#ask-for-a-specific-checkbox-state).** In Edge, open the [offline form](tests/fixtures/lab.html) and add `?lang=en` to the file URL. In Background, say or type “Check Pin”. Review the change and choose **Run once**. Repeat the command to see whether Pin is already checked. “Uncheck Pin” asks for a new approval. You can keep listening throughout.

**[Click while speaking](docs/voice.md#voice-toggle).** In Background, enter “Voice toggle Pin”. Check the outline and direction. Choose **Allow voice check**, then say “Check this box for me, please”. A click can happen before you finish. Each approval covers one phrase and one change. [See timings and limits](docs/parity.md#语音开关的点击与核实).

**Scroll as you speak.** With the [local speech models](docs/local-speech.md) ready, run [Start-Dictation.cmd](Start-Dictation.cmd) and switch to English. Open [As the tide goes out](tests/fixtures/page-scroll.html) in Edge and append `?lang=en` to the local URL. Place Edge and AirPilot side by side. Select the window in Background and enter “Voice scroll the page”. This targets only the verified Edge document. It never falls back to a list named “Page”.

For an embedded list, choose **Voice scrolling** and pick the area if prompted, or try “Voice scroll Item list” in [From snow to sea](tests/fixtures/voice-scroll.html) with `?lang=en`. Check the outline and approve each session with **Allow voice scrolling**. Try “Scroll down”, “Pause”, “Resume” and “Stop” or “Stop, stop”. [Short commands can move the page before you finish speaking](docs/parity.md#短口令的滚动时机). A scroll already sent to Windows can finish after you pause. See [voice scrolling](docs/voice.md#voice-scrolling).

**Write as you speak.** With the [local speech models](docs/local-speech.md) prepared, double-click [Start-Dictation.cmd](Start-Dictation.cmd) for CPU speech and local commands. Select the practice note in Background. With an empty Notes field, type “Dictate into Notes” or choose **Dictate into an empty field** in the voice menu. Check the field, select **Dictate one phrase** and wait for **Speak now**. Stable drafts appear while you speak. The full transcript corrects the draft. Mouse movement or typing stops dictation and leaves existing edits in place. The destination can see the drafts. See [dictation and privacy](docs/voice.md#dictate-one-phrase).

**Dictate two phrases.** Say or type “Dictate two sentences into Notes” and approve **Dictate two phrases**. If the review says the microphone stays on, pause about 0.8 seconds and continue. Otherwise wait for **Phrase 2 · speak now**. [Both phrases share the same field and 35 seconds](docs/voice.md#dictate-two-phrases).

**Follow an object in a picture.** Start the GPU profile below. Open the [offline exercise](tests/fixtures/lab.html) in Edge and choose **English**. Select that window in Guide and ask “Track the green triangle”. Review the temporary window capture, then the crop and the local model address. After the outline appears, click **Cycle shapes** on the page and ask “Did it move?” AirPilot compares subsequent crops on device for up to 30 seconds. **Stop tracking** ends the session. See [capture limits](docs/models.md#following-an-object-in-edge).

**Find a field below the fold · 0.3.0-dev.** Open the [offline long form](tests/fixtures/delivery.html) from your local checkout in Edge. Choose English, select that window in AirPilot and switch to Background. Say or type “Scroll the list to Delivery notes”. Check that the review names the Delivery options group and approve the scroll. When the field is highlighted, say “Type blue here” and approve the edit separately. [Scope and instructions](docs/voice.md#find-a-field-in-a-list)

Select the practice note and ask “Where is the Title field?” When **Following** appears, say or type “What is in it?” or “Type Friday here”. The outline follows that control for up to 20 seconds. In Preview or Guide, choose **Review in Background** and check the proposal before approving the edit. **Stop following** clears the outline. See [follow-up examples and limits](docs/voice.md#follow-a-highlight).

After preparing the [model files](docs/models.md) and [Whisper cache](docs/local-speech.md), run `.\tools\Start-Local.ps1 -Vision -Language en -Demo` for local GPU inference. Omit `-Vision` for the CPU smoke-test model. The launcher uses temporary settings and closes its loopback services when you exit AirPilot. Keep its terminal open until then.

With [SenseVoice](docs/local-speech.md#sensevoicesmall) and Whisper Base.en cached, add `-Bilingual` to switch between Chinese and English in the microphone menu. Check the transcript before approving edits. To enable linked spreadsheets, run `.\tools\Prepare-Calc.ps1 -Download` once and launch through `Start-Local.ps1`. Choose **New linked sheet**, enter 7 and 5 in B1 and B2, and try “In B3, use a formula to add B1 and B2”. Preview shows the proposed sum. Background requires a separate approval. Only the new Calc workbook is linked. Save it in Calc.

In Drive, try “Fill Title with East, then fill Notes with West” on a form with two uniquely named empty fields. Check the application, page and all proposed values before choosing **Drive all 2 steps**. AirPilot brings the selected window forward and verifies the text as it types. Interrupted edits stay in the form. Check any step marked unverified before trying again. See the [test procedure and limits](docs/native-tests.md#foreground-form-plans).

In Background, try “Fill Title with Friday, then fill Notes with 10am”. Review each step individually or choose **Run all 2**. Moving the mouse or pressing a key interrupts the sequence. At the first review, type “Change to Monday” and press Enter to replace the pending task.

“Watch Title to change” reports the next update. Try “When Title changes, put the new value in Notes” and edit Title in the practice note. Background asks before replacing Notes. In hands-free mode, [speak to revise a pending edit](docs/voice.md#revise-an-unapproved-edit). If two buttons have the same name, look for the numbered outlines. Say “Choose the second one” or type “Choose the right one”. If the copy direction is unclear, try “From Body to Notes”. [Choosing a target](docs/voice.md#answer-a-question) still requires a separate review before a click or edit. The window menu can replace a field or append a new line from another window you choose. See [field results and limitations](docs/compatibility.md) and the [bilingual Edge tests](docs/parity.md).

**Copy a field between windows.** With the source selected, say “Copy Code to Notes in another window” and pick the destination window. Before approving, say or type “Use Title instead” to change the field in that same window. Check both windows, the field and the complete replacement on the new card, then choose **Run once** in Background. [The next command still goes to the source](docs/voice.md#copy-a-field-to-another-window). If the destination is already selected, say “Copy Title from another window to Notes” and pick the source.

Hands-free mode samples local controls while each phrase is being recognized. It briefly keeps fingerprints to detect changes. In bilingual mode, local SenseVoice handles spoken English previews and Whisper Base.en transcribes complete English phrases.

With local vision enabled, open the [offline form](tests/fixtures/lab.html) in Edge and ask “Circle the green triangle” in Guide. On eligible pages, the first approval permits temporary in-memory capture of the selected window for cropping. Review the crop before allowing the local model to receive it and the instruction. Dismiss any translation popup yourself before retrying. Avoid private pages.

## What has been tested

| Check | Evidence on the development PC |
| --- | --- |
| [Windows controls](docs/native-tests.md) | 30 actions × 3 runs passed in dedicated WinForms windows, plus 20 rounds of boundary checks. |
| [Desktop workflow](tests/InteractiveTests.cs) | English and Chinese practice runs checked preview, cancellation, follow-up edits, guidance and exactly one save. |
| [Speech](docs/voice.md) | 27 of 30 synthesized clips matched. Human voices and room noise still need testing. |
| [Model planning](docs/models.md) | Protocol fixtures and a local CPU model writing to two practice windows. Live cloud accounts remain unverified. |

When reporting a compatibility issue, include the Windows build, app version, display scale, a harmless command and the observed result. Leave out private screenshots, keys and personal data.

[MIT](LICENSE) · Independent Windows implementation inspired by [Freefall](https://github.com/walidboulanouar/freefall) and [OpenAI Skydive](https://openai.com/index/meet-skydive/). AirPilot is unaffiliated with either project.
