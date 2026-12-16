# Connect a planner

AirPilot starts in **Local commands only**. Try a direct command such as “Highlight Notes” in the practice window first. A planner is optional. It can help with less literal requests, such as “Which control would keep this note on top?”

## Choose a service

1. Open **Settings → Model & privacy → Planner**. Choose one provider, enter an available model ID and supply an API key if that service needs one. Changing an editable endpoint clears its key field.
2. Leave **Include an image of the selected window** off to start. Enable it only for image-capable models and windows you are comfortable sharing.
3. Save, pick a window and try **Preview**. AirPilot checks its bilingual local shortcuts first. For unmatched tasks, inspect the provider and window in the prompt before approving. Review the proposed action and its target.

| Planner | Protocol or base URL | What to enter |
| --- | --- | --- |
| [OpenAI](https://developers.openai.com/api/docs/guides/streaming-responses) | Responses | API key and a Responses model such as [GPT-6 Luna](https://developers.openai.com/api/docs/models/gpt-6-luna) |
| [Anthropic](https://platform.claude.com/docs/en/build-with-claude/streaming) | Messages | API key and a [Claude model ID](https://platform.claude.com/docs/en/about-claude/models/overview) |
| [Gemini](https://ai.google.dev/api/generate-content) | streamGenerateContent | API key and a model such as [Gemini 3.6 Flash](https://ai.google.dev/gemini-api/docs/models/gemini-3.6-flash) |
| [OpenRouter](https://openrouter.ai/docs/api-reference/streaming) | Chat Completions | API key and a routed ID such as [google/gemini-3.6-flash](https://openrouter.ai/google/gemini-3.6-flash) |
| [Ollama](https://docs.ollama.com/api/openai-compatibility) | `http://127.0.0.1:11434/v1` | A model you have installed, such as [qwen3-vl:8b](https://ollama.com/library/qwen3-vl) |
| [LM Studio](https://lmstudio.ai/docs/developer/openai-compat) | `http://127.0.0.1:1234/v1` | Start the local server and replace `local-model` with its loaded model ID |
| OpenAI-compatible | Defaults to `http://127.0.0.1:8000/v1` | Your server's base URL and model ID. AirPilot appends `/chat/completions` if absent. |

Cloud endpoints are fixed for their respective presets. The Ollama and LM Studio presets require loopback. For another host, choose OpenAI-compatible and use HTTPS. API URLs cannot contain credentials, queries or fragments. AirPilot's planner does not follow redirects, forward cookies, use a system proxy or read keys from your environment. Model availability and charges depend on the service you choose.

## What is shared

Each model turn sends your request, recent steps from this task, the chosen window title and size, and up to 150 visible control descriptions. These can include labels, short values and positions. A local model may receive fewer fields when visible labels duplicate editable controls. Images are optional. If the capture marks a window sensitive, AirPilot omits the image and control values. Labels, titles and task text can still contain sensitive information. Avoid confidential windows, transcripts and instructions.

With a loopback URL, the first destination is on your computer. Your server may still proxy requests elsewhere. Choose a server you trust. **Local commands only** skips the model service entirely. Speech settings are independent.

The planner streams each response into a bounded parser. It accepts one complete action, checks the referenced control or point, and discards malformed or interrupted replies. Guide limits the model to explanations, waits and annotations. The desktop app applies its own execution checks and approval policy. If the result looks wrong, cancel, select a more specific target or use a direct command. Small models may choose the wrong control even when they produce valid JSON.

## Test without an account

Run from the repository root in PowerShell. The default suite uses synthetic windows, fixture responses for each wire protocol and a local TCP test service. It exercises cancellation, Unicode streaming, redirects, schema rejection and data minimization. It requires no model download.

```powershell
.\tests\ModelTests.ps1
```

### Optional CPU inference and real window check

For the reproducible local test, use [llama.cpp b13368 for Windows x64 CPU](https://github.com/ggml-org/llama.cpp/releases/tag/b13368) and [Qwen2.5-0.5B-Instruct Q4_0](https://huggingface.co/Qwen/Qwen2.5-0.5B-Instruct-GGUF/blob/9217f5db79a29953eb74d5343926648285ec7e67/qwen2.5-0.5b-instruct-q4_0.gguf). These files are separate from AirPilot. Verify their SHA-256 hashes, put the GGUF in `.build\model-lab` and extract the runtime so that `.build\model-lab\llama\llama-server.exe` exists.

| File | SHA-256 |
| --- | --- |
| `llama-b13368-bin-win-cpu-x64.zip` | `6ddc1b22f4d41c191097cb1474e6ccc64d76f006c2b178cb04c61e64cddc103f` |
| `qwen2.5-0.5b-instruct-q4_0.gguf` | `7671c0c304e6ce5a7fc577bcb12aba01e2c155cc2efd29b2213c95b18edaf6ed` |

Use an unused loopback port. Start the server in one PowerShell session and leave it running while the tests execute.

```powershell
.\.build\model-lab\llama\llama-server.exe --host 127.0.0.1 --port 18331 -m .\.build\model-lab\qwen2.5-0.5b-instruct-q4_0.gguf -a airpilot-test -c 4096 -t 4 -np 1 --offline --no-ui --temp 0
```

In a second PowerShell session at the repository root, run the following on an unlocked desktop. The practice test opens and closes two temporary AirPilot windows. Leave them untouched until the test finishes.

```powershell
.\build.ps1
.\tests\ModelTests.ps1 -LocalInference -Port 18331
.\tests\ModelPractice.ps1 -Port 18331
```

Stop the model server with Ctrl+C after testing. The first inference test uses a synthetic form. The second starts practice windows in English and Chinese, binds the new process and window, reads their actual UI Automation controls and requests one step from the local model. The harness only permits writing the literal `Coffee` to the blank Notes or 备注 field. It checks the resulting value and verifies that Title or 标题 stayed blank. A different model response fails the test without executing it.

These text-only tests go directly through the planner and Windows backend, independently of the desktop consent UI. They do not exercise a cloud account, image understanding, voice or general task accuracy. The 0.5B model is a small smoke-test fixture. Complex tasks benefit from a stronger model.

### Optional CPU vision check

Use the same llama.cpp runtime with both files from the [ggml-org Qwen3.5-0.8B conversion](https://huggingface.co/ggml-org/Qwen3.5-0.8B-GGUF/tree/1c0b5292de5ccd62235595d1557c0d70d46c3d9d). Put them in `.build\model-lab`. The two files total 1.04 GB.

| File | SHA-256 |
| --- | --- |
| `Qwen3.5-0.8B-Q8_0.gguf` | `49738991d8d1441056f9048043a518bf61ff8c83bb51eed9b621358f7797da30` |
| `mmproj-Qwen3.5-0.8B-BF16.gguf` | `e95f653ef9d99f755bff0f1a60856b5f95a040d67a4f81c2a700723c7243b519` |

Start the server from the repository root.

```powershell
.\.build\model-lab\llama\llama-server.exe --host 127.0.0.1 --port 18332 -m .\.build\model-lab\Qwen3.5-0.8B-Q8_0.gguf --mmproj .\.build\model-lab\mmproj-Qwen3.5-0.8B-BF16.gguf -a airpilot-vision -c 8192 -t 4 -np 1 --offline --no-ui --temp 0 --reasoning off --seed 42
```

On an unlocked desktop, open another PowerShell session at the repository root and run the following. Keep the test windows untouched. Stop the server with Ctrl+C afterwards.

```powershell
.\tests\ModelVision.ps1 -Port 18332
```

The script builds an isolated host in `.build\model-vision` and starts four temporary WPF child windows. It binds each child directly by process and handle. No desktop enumeration, global input, saved screenshots or API credentials are needed.

- **Image-only localization** uses two layouts with red and blue squares in reversed positions. The model receives a fresh JPEG without control labels or bounds. To pass, the center of the predicted highlight must land inside the red control in each layout. This checks the target region. The predicted rectangle can be smaller than the square.
- **English and Chinese practice notes** send the JPEG together with the real accessibility tree. The request identifies the button by color. Only the practice window's Save or 保存 control ID can be invoked. Fresh captures must show exactly one in-memory save, changed pixels and two blank fields. The accessible labels also offer clues in this test.

One Windows CPU run with the configuration above passed both 675 × 375 tile layouts and both 594 × 663 notes. The first localization attempts with a point prompt missed the target. Asking for a box placed its center inside the target on both sides, with imprecise edges. The final note runs took 9.61 s and 8.82 s for planning, respectively. Hardware, server caches, window size and model builds affect the results.

For image requests to loopback models, AirPilot maps each axis onto a 0–1000 grid. It converts both endpoints back to physical window pixels before validation and preview. Invalid, incomplete or collapsed regions are rejected. A small model can still pick the wrong control. Neither test measures general desktop accuracy, mouse control or the approval UI.

## 中文设置

打开「设置 → 模型与隐私 → 规划模型」。默认的「仅使用本地快捷指令」无需密钥。选择 Ollama 或 LM Studio 后，先启动本机服务并填写已加载的模型名称。使用其他兼容服务时，填写带版本号的基础地址，例如 `http://127.0.0.1:8000/v1`。建议先用「预览」和练习便笺测试。

本地快捷指令匹配失败后，AirPilot 会在首次调用模型前询问授权。即使关闭截图，任务内容、步骤记录、窗口标题、控件名称和短值仍可能传给所选服务。请避开敏感窗口。上面的可选实测只用本机模型和专用窗口。文字测试会写入并读回中英文备注字段。视觉测试会交换色块位置，只用截图检查定位，再结合截图和控件信息验证中英文练习便笺各保存一次。定位通过只表示预测框中心落在目标内，边界仍可能有偏差。这些测试不验证云端模型、语音识别或通用任务准确率。
