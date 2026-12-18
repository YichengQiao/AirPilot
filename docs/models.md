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

## Custom instructions

Choose a planner in **Settings → Model & privacy**. Set its endpoint and model ID first, then enter a preference such as “My default project label is Cedar. Answer with the label only.” Save and ask “What is my default project label?” in Preview.

On the permission card, select **View** to check the exact text. Clear **Include my custom instructions** to omit it from every subsequent request in that task. Cancel to send nothing. When included, the preference travels as a field in the user message on each planning turn. The current request takes priority. The model can misunderstand a preference, so check the proposed value and target. Sharing instructions grants no permission to operate the window.

AirPilot tries local commands first. For example, “Fill Notes with my default project label” can place the words *my default project label* in the local preview. To ask the model for the value, try “Put my default project label in Notes.” Check for the model permission card. Local commands and dedicated image targeting skip custom instructions.

Each provider has its own field. Changing the endpoint or model ID clears the draft. Save stores the selected profile, plus any explicit removals listed in the dialog. **Clear** and **Save** remove a saved preference. Normal settings use Windows account encryption. Isolated local sessions discard changes on exit. The limit is 1,200 UTF-16 code units after line endings are normalized. Avoid passwords and private data.

On the [bilingual Windows trial](parity.md#自定义指令与模型授权), the local 4B model matched 22 of 22 fixed examples. The 0.5B CPU model matched 7 and missed all eight edits that depended on preferences. Check the preview even when the answer looks plausible. The test did not run any proposed actions.

## What is shared

Each model turn sends your request, recent steps from this task, the chosen window title and size, and up to 150 visible control descriptions. These can include labels, short values and positions. A local model may receive fewer fields when visible labels duplicate editable controls. Images are optional. If the capture marks a window sensitive, AirPilot omits the image and control values. Labels, titles and task text can still contain sensitive information. Avoid confidential windows, transcripts and instructions.

With a loopback URL, the first destination is on your computer. Your server may still proxy requests elsewhere. Choose a server you trust. **Local commands only** skips the model service entirely. Speech settings are independent.

The planner streams each response into a bounded parser. It accepts one complete action, checks the referenced control or point, and discards malformed or interrupted replies. Guide limits the model to explanations, waits and annotations. The desktop app applies its own execution checks and approval policy. If the result looks wrong, cancel, select a more specific target or use a direct command. Small models may choose the wrong control even when they produce valid JSON.

## Test without an account

Run from the repository root in PowerShell. The default suite uses synthetic windows, fixture responses for each wire protocol and a local TCP test service. It exercises cancellation, Unicode streaming, redirects, schema rejection and data minimization. It requires no model download.

```powershell
.\tests\ModelTests.ps1
```

### Run an optional planner on this PC

Choose one of the following setups. Download the linked files into the indicated folder, keeping the original filenames and ZIP intact. The PowerShell launchers verify SHA-256, extract a temporary copy of [llama.cpp b13368](https://github.com/ggml-org/llama.cpp/releases/tag/b13368) and bind it to `127.0.0.1` with the web UI disabled. No installation or API key is required. The model files are separate from the AirPilot download. A fresh checkout needs its own copies.

| Setup | Download folder | OpenAI-compatible base URL | Model ID |
| --- | --- | --- | --- |
| CPU, text only (456 MB) | `.build\model-lab` | `http://127.0.0.1:18331/v1` | `airpilot-test` |
| Vulkan GPU, text and images (2.98 GB) | `.build\vision` | `http://127.0.0.1:18332/v1` | `airpilot-vision` |

To connect the desktop app, run `.\tools\LocalPlanner.ps1 -Serve` or `.\tools\LocalVision.ps1 -Serve`. Wait for the ready message. In AirPilot, choose **OpenAI-compatible**, enter the matching URL and model ID and leave the key blank. Keep image sharing off for the CPU model. Use Ctrl+C in PowerShell to stop the service. A busy port stops startup. Use `-Port` to choose a different one and update the URL accordingly. Other local applications can access the service while it runs.

The tests below start and stop their own service. Run them separately from `-Serve`. For practice tests, use an unlocked desktop and leave the temporary windows untouched. They exercise the planner and backend directly, outside the desktop approval UI.

### CPU inference and real window check

| File | SHA-256 |
| --- | --- |
| [`llama-b13368-bin-win-cpu-x64.zip`](https://github.com/ggml-org/llama.cpp/releases/download/b13368/llama-b13368-bin-win-cpu-x64.zip) | `6ddc1b22f4d41c191097cb1474e6ccc64d76f006c2b178cb04c61e64cddc103f` |
| [`qwen2.5-0.5b-instruct-q4_0.gguf`](https://huggingface.co/Qwen/Qwen2.5-0.5B-Instruct-GGUF/resolve/9217f5db79a29953eb74d5343926648285ec7e67/qwen2.5-0.5b-instruct-q4_0.gguf) | `7671c0c304e6ce5a7fc577bcb12aba01e2c155cc2efd29b2213c95b18edaf6ed` |

Run `.\tools\LocalPlanner.ps1` for the synthetic form alone. The script defaults to at most four CPU threads. Use `-Threads` to change this. The following sequence adds English and Chinese practice windows.

```powershell
.\build.ps1
.\tools\LocalPlanner.ps1 -Practice
```

The harness runs [ModelTests](../tests/ModelTests.ps1) with local inference, then [ModelPractice](../tests/ModelPractice.ps1). It only permits writing the literal `Coffee` to the blank Notes or 备注 field in a newly created practice window. It checks the resulting value and verifies that Title or 标题 stayed blank. A different model response fails the test without executing it. The 0.5B model is a small smoke-test fixture. These two examples do not measure general task accuracy.

### GPU vision inference and comparison

Use the Vulkan ZIP together with both GGUF files from [Qwen3-VL-4B-Instruct](https://huggingface.co/Qwen/Qwen3-VL-4B-Instruct-GGUF/tree/1cd86afb9a95c410a6038ab3b40d8b578c892266). The projector encodes images for this model. The script selects a Vulkan device, preferring a discrete GPU on recognized hybrid systems. Check the device printed at startup. To select it manually, use a name such as `-Device Vulkan1`. The first run may take longer while shaders compile.

| File | SHA-256 |
| --- | --- |
| [`llama-b13368-bin-win-vulkan-x64.zip`](https://github.com/ggml-org/llama.cpp/releases/download/b13368/llama-b13368-bin-win-vulkan-x64.zip) | `77549767d85ad0fa04d8c5823394baad7b24ee032e2f444b065c65d51e125a07` |
| [`Qwen3VL-4B-Instruct-Q4_K_M.gguf`](https://huggingface.co/Qwen/Qwen3-VL-4B-Instruct-GGUF/resolve/1cd86afb9a95c410a6038ab3b40d8b578c892266/Qwen3VL-4B-Instruct-Q4_K_M.gguf) | `66358cb18bb6b3b1b6675aa412c7a88ef01d228f481184d13668e5201c730a0a` |
| [`mmproj-Qwen3VL-4B-Instruct-Q8_0.gguf`](https://huggingface.co/Qwen/Qwen3-VL-4B-Instruct-GGUF/resolve/1cd86afb9a95c410a6038ab3b40d8b578c892266/mmproj-Qwen3VL-4B-Instruct-Q8_0.gguf) | `30ba2c7dd3127a4561b6cba9d13d0f711c91bdb38742e2f56d73c8cb596bd06d` |

First check two generated rectangles with the same question and different colors. This does not capture the desktop. The final command runs the optional [practice comparison](../tests/VisionPractice.cs) under the same server configuration, first with controls alone and then with a practice-window image.

```powershell
.\tools\LocalVision.ps1 -Test
.\build.ps1
.\tools\LocalVision.ps1 -OnReady { .\tests\VisionPractice.ps1 }
```

### Visual annotation checks

In Guide or Preview, an explicit request such as “Circle the striped umbrella” can use the local `airpilot-vision` profile when a named control does not match. For this path the planner sends only the request and the approved window image. A hidden, missing or protected image prevents localization. Small images are enlarged with the full aspect ratio intact. The locator returns a single box in [Qwen3-VL's normalized coordinates](https://github.com/QwenLM/Qwen3-VL/blob/main/cookbooks/2d_grounding.ipynb). AirPilot scales each axis independently to the captured window's physical pixels, then draws a highlight. This response format accepts no input commands or control IDs. Other providers retain their existing coordinate contract.

Run the synthetic image test from the repository root. It generates JPEGs in memory and measures the returned rectangle without opening or capturing a desktop window.

```powershell
.\tools\LocalVision.ps1 -Port 18335 -OnReady { .\tests\VisualGrounding.ps1 }
```

Each returned box must cover the requested object's center, exclude other object centers, and overlap the expected bounding box by at least 0.50 intersection over union. The seven cases include the two languages of task 17, a simulated form and objects distinguished by shape, color or position. All seven passed on the RTX 4090 Laptop GPU. These measurements concern model localization only. A semantically incorrect box is still possible, especially with ambiguous objects.

The [desktop annotation harness](../tests/BrowserGrounding.cs) checks the actual painted outline against independently measured canvas bounds. Run each command separately on an unlocked desktop. The first two inspect a temporary Edge profile without taking an image or requesting a model. The third tests a standalone WPF canvas, and the fourth attempts the Edge fixture with the production capture policy.

```powershell
.\tests\BrowserGrounding.ps1 -Inspect
.\tests\BrowserGrounding.ps1 -Inspect -App
.\tools\LocalVision.ps1 -Port 18335 -OnReady { .\tests\BrowserGrounding.ps1 -Canvas }
.\tools\LocalVision.ps1 -Port 18335 -OnReady { .\tests\BrowserGrounding.ps1 }
```

At 250% scaling, both WPF cases passed. The blue circle and green triangle were placed on the left for Chinese and on the right for English. The model received only a window JPEG and the instruction. AirPilot checked a fresh capture before drawing. The rendered bounds matched the proposed box within one physical pixel per edge. Both boxes covered the triangle center, excluded the circle center and left the click count at zero.

**Edge task 17 now has a separate local picture flow.** Edge 159.0.4402.55 exposed a visible 3068 × 1984 pane from a second process in a 3100 × 2000 window. Normal capture still withholds the window JPEG. The last command above exercises that ordinary path and deliberately fails on this machine. To test picture approval, run the following separately.

```powershell
.\tests\EdgeSurface.ps1 -Live
.\tests\EdgeSurface.ps1 -Live -NoTranslation -Language en
.\tests\BrowserLab.ps1 -PictureSafetyOnly
.\tools\LocalVision.ps1 -Port 18335 -OnReady { .\tests\BrowserLab.ps1 -PictureOnly }
```

Guide and Preview can offer a named, fully visible image in one document with a readable address. The app checks the installed Microsoft Edge signature offline, browser and GPU process identities, window ownership and capture policy. An owned popup, unknown embedded window, incomplete control tree, password field, known sensitive label in the document or overlapping control blocks this flow. The English test disables translation in its temporary profile. The default English popup is tested separately and blocks preview even when omitted from the cached accessibility tree.

The first prompt explicitly authorizes temporary captures of that window in local memory. On this GPU, PrintWindow ignored the destination clip and origin. AirPilot therefore renders the window, crops in physical pixels and clears the temporary bitmap. It never copies the desktop. The second prompt shows only the crop, with a full-size inspection option. Sharing requires a separate approval after the double-click interval. The model receives the crop, resized if needed, and the task. It receives no window caption, address, controls or history. This path only accepts the local airpilot-vision profile on a numeric loopback address. The app compares the document, image identity and crop before sending and again after inference. The result can only draw an outline. Custom-drawn secrets can be invisible to accessibility checks, so inspect the preview and avoid private pages.

Six consecutive serial runs on the bilingual fixture placed the mark over the green triangle and excluded the blue center. The page recorded no clicks. The separate refusal suite verified cancellation at either prompt, navigation that retained the same title and image, changed pixels and a password input. The loopback listener received no connections in those cases.

### Following an object in Edge

With the local vision profile in Preview or Guide, try “Track the green triangle”. The first prompt authorizes repeated temporary captures of the selected window. The second shows the crop and the exact grounding instruction, “Circle the green triangle”. AirPilot rechecks the crop before sending it once. Subsequent samples stay in the desktop process. The tracker compares them with sparse features from the first approved crop. It neither sends a video stream to the model nor turns a match into an action target. Keep the whole picture visible on one monitor, with the page and its image bounds fixed.

After the first match, tracking lasts up to 30 seconds. Ask “Where is it now?” or “Did it move?” The reply uses a sample started after the request and compares the new position with the starting point. Brief changes can be missed. Scale, rotation, occlusion, repeated patterns and uncertain matches can stop tracking. An identical replacement may look like the original object. Use **Stop tracking** to end sampling or **Stop** to end listening as well.

## 中文设置

打开「设置 → 模型与隐私 → 规划模型」。默认的「仅使用本地快捷指令」无需密钥。选择 Ollama 或 LM Studio 后，先启动本机服务并填写已加载的模型名称。使用其他兼容服务时，填写带版本号的基础地址，例如 `http://127.0.0.1:8000/v1`。建议先用「预览」和练习便笺测试。

本地快捷指令匹配失败后，AirPilot 会在首次调用模型前询问授权。即使关闭截图，任务内容、步骤记录、窗口标题、控件名称和短值仍可能传给所选服务。请避开敏感窗口。

### 自定义指令

在「设置 → 模型与隐私」选择规划模型，先填服务地址和模型名称，再填写偏好。例如「我的默认项目标签是 Cedar。回答时只说标签名称。」保存后，在预览模式问「我的默认项目标签是什么」。

授权卡上的「查看」会展开完整内容。取消勾选「本次附上自定义指令」后，这次任务的后续请求都不再附带它。点击「取消」不发送本次请求。勾选时，偏好随每轮普通规划请求放在用户消息的独立字段中。当前请求优先。模型可能理解有误，请核对目标和内容。授权分享不会自动批准窗口操作。

本地快捷指令优先。「在备注填入我的默认项目标签」可能会把「我的默认项目标签」当作要填写的原文。要让模型查找默认值，可以试试「把我的默认项目标签写到备注里。」留意是否出现模型授权卡。本地快捷指令和专用图片定位均不使用这些偏好。

每个服务单独设置。改动地址或模型名称会清空当前草稿。保存只更新所选服务的配置，并执行界面列出的其他服务清空操作。删除已存偏好时点「清空」再保存。普通启动使用当前 Windows 账户加密保存，隔离启动退出即丢弃。换行统一后上限为 1200 个 UTF-16 代码单元。请勿填写密码或隐私数据。

[本机双语测试](parity.md#自定义指令与模型授权)中，4B 模型通过 22/22 道固定题，0.5B 只通过 7/22，且 8 次按偏好填写都失败了。依赖偏好时建议先使用 4B 并核对预览。试验没有执行模型提出的操作。

### 在本机准备模型

在仓库根目录运行下方命令创建缓存目录。按需选择一组，下载上表中的对应文件。保留 ZIP 和 GGUF 原始文件名，无需手动解压。启动脚本每次运行都会校验 SHA-256。校验失败时，请核对文件版本及下载是否完整。

```powershell
New-Item -ItemType Directory -Force -Path .build\model-lab,.build\vision
```

- **CPU 文字模型**。把 CPU 版 ZIP 和 Qwen2.5 的 GGUF 放入 `.build\model-lab`。运行 `.\tools\LocalPlanner.ps1` 测试虚构表单。构建桌面程序后可加 `-Practice`，验证中英文练习便笺的备注写入和标题保持不变。
- **GPU 视觉模型**。把 Vulkan 版 ZIP、Qwen3-VL 的 Q4_K_M 主模型和 Q8_0 视觉投影文件放入 `.build\vision`。运行 `.\tools\LocalVision.ps1 -Test`，检查启动信息中的显卡名称和两张合成图的识别结果。双显卡电脑可用 `-Device Vulkan1` 等参数指定设备，编号以本机枚举为准。

仅启动模型服务时使用 `-Serve`。在 AirPilot 选择 OpenAI 兼容服务，填写上表中对应的地址和模型 ID，密钥留空。CPU 方案请关闭截图。测试、回调执行完后服务会自动停止，手动运行的 `-Serve` 服务用 Ctrl+C 停止。
