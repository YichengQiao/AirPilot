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

Run a trusted local transcription service separately. Enter its full transcription URL, for example `http://127.0.0.1:8080/v1/audio/transcriptions`, the model identifier and, if needed, the service token. The host must be `127.0.0.1`, `localhost` or `[::1]`. Redirects and proxies are disabled. Use a service that accepts a multipart POST with `file`, `model`, `language` and `response_format=json` and returns a JSON string field called `text`. The default model name is `whisper-1`. This setting does not download or start a model.

Audio is converted in memory to mono 16 kHz PCM. Whisper receives the utterance on release. Hands-free mode sends speech segments after a pause or after 25 seconds of continuous speech. The local service controls its own data handling. No partial words are available in this mode.

AirPilot does not save microphone recordings. A submitted **text transcript** may be shared with a configured planner and saved in local history if you enable it. Review settings before using private information.

## Test the pipeline without a microphone

```powershell
.\tests\VoiceTests.ps1
.\tests\VoiceBenchmark.ps1
```

The first script checks synthesis to memory, WAV import, synthetic block streaming, hold and continuous behavior, cancellation, silence segmentation, local HTTP multipart transfer, redirect refusal and remote address rejection. Missing language engines are reported as skipped.

The second script creates 30 named samples and a per-clip report in `.build\voice\benchmark`. On the development PC, **27 of 30** synthetic clips matched the expected text ignoring case, including **23 of 25** Mandarin and **4 of 5** English samples. Microsoft Huihui Desktop and Microsoft Zira Desktop generated the audio. Some examples overlap the app's command grammars. These are development checks, and their scores cannot predict accuracy with human voices or room noise.

Read the [per-clip results](voice-results.tsv). The recognizer heard “夏夜” for “下一页”, used “纪要” for “记要”, and rejected “Page up”. Hardware microphone capture, actual speaker playback and inference on a separately installed Whisper model remain separate checks.

## 中文快速上手

在设置里选择中文识别，确认本机识别器中有 `zh-CN`。选中练习窗口后，按住 **Ctrl + Alt + V** 说「高亮标题」或「在备注填入明天上午十点」。松开后核对文字，按 **Enter** 提交。语音菜单也能导入 WAV。

「持续聆听」会自动提交每句转写，建议先使用预览模式。说「停止」、点击停止按钮或连按两次 **Esc** 即可中止。没有系统识别包时可指定本机 Whisper 服务。转写在本机完成，提交的文字是否发送给外部模型取决于所选规划服务。
