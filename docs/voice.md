# Speak to AirPilot

Choose the practice window, hold **Ctrl + Alt + V**, say **“Highlight Title”** and release. Check the transcript before pressing **Enter**. The microphone button works the same way. Use **Esc twice** or the stop button to cancel.

## Input modes

| Workflow | What happens |
| --- | --- |
| Hold to talk | Records while held, up to 60 seconds. Check or edit the transcript in the prompt field before submitting it. |
| Voice menu → Hands-free listening | With a window selected, submits each recognized phrase until stopped. Keep Preview enabled while trying it out. Say “stop” or “停止” to cancel. Use the stop button if recognition fails. |
| Voice menu → Transcribe a WAV file | Transcribes one file for review. Use 16-bit PCM, mono or stereo, 8–96 kHz, up to 60 seconds. |
| Settings → Speak replies | Uses an installed Windows voice. Beginning a new recording interrupts playback. Listening suppresses playback so the assistant does not hear its own answer. |

### Windows speech

Leave **Loopback Whisper URL** blank. Choose **中文 (zh-CN)** or **English (en-US)** and check that the selected code appears beside **Windows recognizers**. If missing, install the matching Windows desktop speech language or use the local service below. The microphone must be available to desktop apps. Try the WAV option separately to distinguish an audio device issue from a recognizer problem.

AirPilot uses Windows speech recognition locally. It displays partial results and combines a held recording into one transcript. Command grammars help with navigation and common calendar and note phrases alongside free dictation. Verify names, numbers and mixed-language phrases. Dictation can mistake similar sounds, and there may be no final transcript if the engine rejects the phrase.

### Local Whisper

For a CPU-only setup, open PowerShell in the source checkout and run

```powershell
.\tools\Start-Whisper.ps1 -Install
```

The script downloads about 198 MB to `.build\whisper` on first use. It verifies SHA-256 hashes for the [whisper.cpp v1.9.2 Windows x64 release](https://github.com/ggml-org/whisper.cpp/releases/tag/v1.9.2) and the [multilingual small-q5_1 weights](https://huggingface.co/ggerganov/whisper.cpp/blob/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-small-q5_1.bin). No administrator access or startup task is required.

1. Leave the terminal open. Copy the complete printed address, including its random path and `/inference`, into **Settings → Loopback Whisper URL**. Leave the token blank. The script selects the model.
2. Set the speech language. Import a WAV file or hold **Ctrl + Alt + V** to test. The first transcription may take several seconds. For Chinese on `/inference`, the app sends a short Simplified Chinese desktop vocabulary hint. The model may still choose homophones or different characters.
3. Press **Ctrl + C** in that terminal to stop the service. Next time run `.\tools\Start-Whisper.ps1` offline and paste the new address. Use `-Port 18732` if port 18731 is busy. Clear the URL to switch back to Windows speech.

This upstream example server listens only on IPv4 loopback. It can load models and has no authentication. Use it on a trusted PC, keep the address private and stop it when finished. The random path changes on each launch. Avoid exposing the service via a proxy or a tunnel.

#### Other local services

Run a trusted local transcription service separately. Enter its full transcription URL, for example `http://127.0.0.1:8080/v1/audio/transcriptions`, the model identifier and, if needed, the service token. The host must be `127.0.0.1`, `localhost` or `[::1]`. Redirects and proxies are disabled. Use a service that accepts a multipart POST with `file`, `model`, `language` and `response_format=json` and returns a JSON string field called `text`. The default model name is `whisper-1`. This setting does not download or start a model.

Audio is converted in memory to mono 16 kHz PCM. Whisper receives the utterance on release. Hands-free mode sends speech segments after a pause or after 25 seconds of continuous speech. The local service controls its own data handling. No partial words are available in this mode.

AirPilot does not save microphone recordings. A submitted **text transcript** may be shared with a configured planner and saved in local history if you enable it. Review settings before using private information.

## Test the pipeline without a microphone

```powershell
.\tests\VoiceTests.ps1
.\tests\VoiceBenchmark.ps1
```

The first script checks synthesis to memory, WAV import, synthetic block streaming, hold and continuous behavior, cancellation, silence segmentation, local HTTP multipart transfer, redirect refusal and remote address rejection. It also delays 24 responses during restarts, alternating 12 explicit cancellations with 12 sessions replaced in flight. Each replacement must produce exactly one fresh transcript with no stale result, error or extra completion. Missing language engines are reported as skipped.

The second script creates 30 named samples and a per-clip report in `.build\voice\benchmark`. On the development PC, **27 of 30** synthetic clips matched the expected text ignoring case, including **23 of 25** Mandarin and **4 of 5** English samples. Microsoft Huihui Desktop and Microsoft Zira Desktop generated the audio. Some examples overlap the app's command grammars. These are development checks, and their scores cannot predict accuracy with human voices or room noise.

Read the [Windows per-clip results](voice-results.tsv). The recognizer heard “夏夜” for “下一页”, used “纪要” for “记要”, and rejected “Page up”. Hardware microphone capture and actual speaker playback remain separate checks.

### Reproduce the local Whisper measurements

```powershell
.\tests\VoiceWhisper.ps1 -Install
```

This optional check needs both Windows synthesis voices. It starts a temporary local server, submits all 30 synthetic clips through the same WAV import and HTTP client as the app, shuts down the server, then scores transcripts against the local parser. Omit `-Install` once the two verified files are cached. See `.build\voice\whisper\voice-whisper.tsv` for your own run.

| Measured on the development PC | Mandarin | English | Total |
| --- | ---: | ---: | ---: |
| Transcripts returned by the real model | 25/25 | 5/5 | 30/30 |
| Exact transcript, ignoring case | 19/25 | 2/5 | 21/30 |
| Accepted by the local parser | 25/25 | 5/5 | 30/30 |
| Same action, control, scroll amount and text value | 20/25 | 5/5 | 25/30 |

The [Whisper per-clip results](voice-whisper.tsv) use a simulated localized Title, Notes and Save form, with a prior scroll for “repeat”. The check calls `Local.Parse` and `Local.StopWord` and performs no desktop actions. The parser handled final periods, “PageUp” and six requests that began with the homophone “再” for “在”. Five field values still differed. Two used spaced digits, one added spaces around “AI” and two rendered “纪要” or “记要” as “计要”. **Review field values before applying a command.** The vocabulary hint and parser were tuned using these clips, so this is a regression check on known samples. It does not estimate real-world accuracy.

## 中文快速上手

在设置里选择中文识别，确认本机识别器中有 `zh-CN`。选中练习窗口后，按住 **Ctrl + Alt + V** 说「高亮标题」或「在备注填入明天上午十点」。松开后核对文字，按 **Enter** 提交。语音菜单也能导入 WAV。

「持续聆听」会自动提交每句转写，建议先使用预览模式。说「停止」、点击停止按钮或连按两次 **Esc** 即可中止。没有系统识别包时可指定本机 Whisper 服务。转写在本机完成，提交的文字是否发送给外部模型取决于所选规划服务。

在源码目录运行 `.\tools\Start-Whisper.ps1 -Install` 可下载并校验约 198 MB 的本机 CPU 版引擎和多语言模型。复制终端输出的完整地址到「本地 Whisper 地址」，令牌留空。用完在终端按 **Ctrl + C** 结束。下次直接运行 `.\tools\Start-Whisper.ps1`，每次启动都要更新地址。仅在可信电脑上使用，请勿转发端口。

实测 30 条合成录音均完成转写，其中 21 条文字匹配（忽略大小写）。本地解析器能解析全部 30 条，其中 25 条的操作及内容完全匹配。另 5 条存在数字写法、空格或同音字差异。结果仅适用于这些开发样本，使用前请核对转写内容。
