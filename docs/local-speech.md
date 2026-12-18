# 本机中英文语音识别

下面先介绍 Whisper。需要识别中文句子里的英文单词或编号时，也可试用 [SenseVoiceSmall](#sensevoicesmall)。

已经准备好 [Base.en 和 SenseVoice 双语缓存](#双语快捷切换)时，可双击 [Start-Dictation.cmd](../Start-Dictation.cmd)。这会用临时设置启动中文界面、空白练习便笺和两个 CPU 识别服务。可切换至英文，使用本地指令和[实时听写](voice.md#实时听写一句)。此入口不加载规划或视觉模型，无法做依赖它们的图片定位。保持终端打开，退出面板时两个服务会自动关闭。

```powershell
.\tools\Start-Local.ps1 -SpeechOnly -Bilingual -Test
.\tools\Start-Local.ps1 -SpeechOnly -Bilingual -Demo
```

第一条用合成语音自检后退出，不开启麦克风。第二条启动应用。使用 `-Vision` 可改用完整视觉模式。两种选项不能同时使用。

## Whisper Base

没有安装英文 Windows 识别器时，可以用多语种 Whisper Base 在 CPU 上转写中英文。脚本使用 Windows x64、PowerShell 和 .NET Framework 4.8，不需要 Python 或 GPU。首次在仓库根目录运行以下命令。

```powershell
.\tools\LocalSpeech.ps1 -Download -Test
```

脚本从 [whisper.cpp b5907](https://github.com/ggml-org/whisper.cpp/releases/tag/b5907) 和 [多语种 Base 权重仓库](https://huggingface.co/ggerganov/whisper.cpp/tree/5359861c739e955e79d9a303bcbc70fb988958b1) 下载约 150 MiB。若 Hugging Face 不可达，可显式添加 `-UseHfMirror` 从第三方镜像 hf-mirror.com 获取同一权重。也可把 `whisper-bin-x64.zip` 和 `ggml-base.bin` 预先放入 `.build\whisper`。每次运行都会校验两个文件的 SHA-256，再解压并启动服务。

```powershell
.\tools\LocalSpeech.ps1             # 使用缓存离线自检，完成后自动退出
.\tools\LocalSpeech.ps1 -Benchmark  # 用合成语音测试中英文各 20 条
.\tools\LocalSpeech.ps1 -Serve      # 供 AirPilot 使用，按 Ctrl+C 退出
```

在 AirPilot 设置中将「本地 Whisper 地址」填为 `http://127.0.0.1:18237/v1/audio/transcriptions`，模型名保留 `whisper-1`，密钥留空。选中所说的语言，先用按住说话和预览模式核对转写。服务仅监听本机，未启用身份验证，使用后请按 Ctrl+C 关闭。可用 `-Port` 更换端口并同步修改设置，用 `-Threads 4` 降低 CPU 占用。脚本不会修改 AirPilot 设置或注册后台服务。

自检用 Windows **合成**语音在内存中生成测试音频，通过 AirPilot 的转写与指令解析逻辑检查点击、滚动和停止。没有对应合成音色的语言会显示 `SKIP`。测试不录音、不播放，也不执行桌面操作。

## 合成语音实测

英文还可以单独使用 [Base.en 权重](https://huggingface.co/ggerganov/whisper.cpp/blob/main/ggml-base.en.bin)。首次运行英文专用配置需要额外缓存约 148 MB。脚本下载固定版本并校验 SHA-256。单服务识别两种语言时可选默认多语种版。使用麦克风菜单[切换双语](#双语快捷切换)需要 Base.en 和 SenseVoice 两套缓存。

```powershell
.\tools\LocalSpeech.ps1 -Download -EnglishOnly -Test
.\tools\Start-Local.ps1 -Vision -EnglishOnly -Demo
```

持续聆听在检测到语音时读取所选窗口的控件，直到该句识别结束。在普通窗口上，每次读取完成后约 350 毫秒再抽查一次。多个待识别语句和临时标注共享串行读取，单次最多等待 2.5 秒。此过程不截图，语音队列只保留本机窗口和字段指纹，最多 5 组，35 秒到期。没有待识别语句时停止抽查，停止聆听会清空队列。关联表格不做周期抽查。

检测到切页或字段改动后，旧标注会撤下。即使字段已恢复原值，旧写入请求仍会被拒绝，观察指令会提示曾有变化。两次抽查之间完成并恢复的变化可能漏过。

对标题、名称、备注等显示字段，持续聆听会为简单英文单词和字母编号建议首字母大写或去掉自动句号。引号中的原文、大小写混用的单词、长句和技术字段不做此转换。英文指引可提示仅差一个字母的唯一可编辑字段，提示不会点击或写入。

双语启动器的英文持续聆听会利用句尾的数字静音。语音停顿 200–350 毫秒且最后 100 毫秒的采样全为零时，程序可让空闲的本机 Whisper 提前计算一次。计算时将尾部补零到正常的 650 毫秒断句点，整段含预卷和尾部最多 6 秒。实际收音仍继续。到了断句点，只有收到的完整音频与提前计算的音频逐字节相同，才交付这次结果。

若重新开口、尾声有任一字节不同，或提前请求失败，程序会用实际完整音频重新识别。这可能多用一次 CPU 推理。带底噪的麦克风可能完全用不到这项加速。按住说话、文件转写、专门听写、语音开关、语音滚动、中文和自定义地址沿用原流程。[查看句尾与标注实测](parity.md#持续聆听的标注和英文识别延迟)

确认单步语音填写时，可单独说或键入「保留原文」或「用建议格式」。例如，识别出的 `api.` 可能被建议改成 `Api`。想保留小写并去掉句号，点「编辑文字」填入 `api`，重新核对后确认。切换写法和打开编辑器都会撤销旧确认。详见[使用方法](voice.md#保留原文或编辑文字)和[本机语音实测](parity.md#语音填写时保留原文)。

2026-12-17 在 i9-13900H 上使用 6 个线程，快速自检的 6 条短指令均匹配。完整测试用 `.\tools\LocalSpeech.ps1 -Benchmark -Port 18239` 运行，覆盖控件定位、点击、填写、追问、滚动、快捷键、取消和停止。中文请求携带简体中文提示。

| 合成音色 | 转写匹配 | 解析匹配 | 未解析 | 写入内容有误 | 其他动作有误 | 转写 P50 / P95 |
| --- | --- | --- | ---: | ---: | ---: | ---: |
| Huihui zh-CN | 11/20（55%） | 10/20（50%） | 8 | 2 | 0 | 587 / 621 ms |
| Zira en-US | 14/20（70%） | 14/20（70%） | 2 | 4 | 0 | 543 / 570 ms |

转写评分忽略英文大小写及末尾的句号、感叹号。解析时保留原始转写，要求动作、控件、滚动量和写入文字与键入指令所得结果完全一致。追问使用预设的成功上一步。延迟从交付合成 PCM 到收到转写完成事件，分位数取向上取整的样本排名。测试只检查候选动作，未派发任何写入。真人麦克风和实际操作成功率仍需另测。

- 中文把「高亮」听成「高量」、「下一页」听成「下一夜」，本地规则未解析。两次错误的拟写入值是「周五立会。」和「周一早会。」，后者多了句号。
- 英文把 “Notes” 听成 “nodes”，把 “Fill Title” 听成 “Phil titled”。滚动步数转成 “one” 和 “three” 时，本地规则仍能正确解析。4 个拟写入值出现数字格式、大小写或末尾标点差异，包括 “Project plan” 变成 “Project Plan”。

[完整题目和判定逻辑](../tests/LocalSpeech.cs)可复查。基准模式逐条输出实测转写、匹配情况和耗时，存在错字时仍会完成统计。请在执行前核对正文。

## 持续聆听时的临时转写

在持续聆听中，本机启动器会向它启动的语音服务发送临时片段，边听边显示转写。仅完整语句会提交。手动配置的服务默认只接收完整语句。按住说话和 WAV 导入不发送临时片段。直接运行 `Start-Local.ps1` 且不指定语音选项时优先用已安装的 Windows 识别器，此机中文走 Windows，英文走 Whisper。

普通指令中，Whisper 在累积约 700 ms 音频后可提交第一份片段，之后每隔至少 800 ms 更新一次。SenseVoice 的首次阈值是 500 ms，持续说话时约每 300 ms 更新一次，短暂停顿时可能补一次预览。普通指令最多取最近 6 秒，句末静音阈值保持 650 ms。单服务模式优先处理整句。双语模式下，英文临时片段由独立线程交给本机 SenseVoice，每次只保留最新待处理片段，Whisper Base.en 可以同时转写整句。临时请求超过 1.5 秒或失败时，本次聆听退回整句转写。分段、取消或重新开始会使尚未送达的旧提示失效。临时提示通过 `Partial` 显示，只有整句转写会发出 `Final`。

批准[实时听写一句](voice.md#实时听写一句)后，内置双语和 `-Sense` 单语启动器可在 6 至 12 秒内继续预览从句首开始的完整音频。中文共用解码器时，间隔至少 1 秒。英文有独立预览解码器时，间隔至少 600 ms。到达上限后停止发送临时片段，整句仍保留最多 25 秒的语音。更改服务地址、模型、密钥或改用 Windows 识别器会关闭这项扩展。用户手动改回地址不会恢复它。

```powershell
.\tools\LocalSpeech.ps1 -Port 18239 -OnReady { .\tests\VoiceTests.ps1 -StreamPort 18239 }
```

同一台电脑上以每 50 ms 一块的速度送入合成音频。下表从开始送入音频计时，包含说话时长和停顿。每种语言各测一句，均得到 4 次临时提示和 1 次整句结果。

| 语句 | 首次 Partial | Final | 实际整句转写 |
| --- | ---: | ---: | --- |
| 在标题填入周五例会，改成周一早会 | 1418 ms | 5183 ms | 在标题填入周五立会,改成周一早会。 |
| Fill title with Friday meeting, change to Monday morning meeting | 1290 ms | 4992 ms | Fill title with Friday meeting. Change to Monday morning meeting. |

英文第一次提示为 “Phil Tidal.”，整句转写时恢复为 “Fill title”。中文临时结果中曾出现正确的「例会」，整句仍误作「立会」。本测试验证事件时序和次数，未验证写入或真人对话效果。

## 从语音中断到改口写入

2026-12-17，在同一台电脑上另测[完整桌面流程](../tests/SpokenDesktop.cs)。两种语言都指定本机 Whisper Base，使用上表同一对合成指令，每种语言重复 5 次。测试把音频以 50 毫秒为一块送入录音接口，不打开麦克风或扬声器。真实目标是新开的练习便笺。

每轮只批准一次两步计划。写入标题 East 后开始送入语音，确认第二步的备注 West 未写入。检测到声音即可取消后续操作，无需等模型返回。临时转写只作界面提示。完整转写中的明确改口让确认卡只保留「周一早会」或 “Monday morning meeting”。批准并读回后，在同一聆听会话键入「改成 Green」或 “Change to Green”，再次确认并核实标题，备注仍为空。**10/10 轮通过**。这些重复样本衡量同一任务的时序和行为，不能估算不同说话人的识别成功率。

| 阶段（毫秒） | 中文 P50 / P95 | 英文 P50 / P95 |
| --- | ---: | ---: |
| 音频开始到收到语音起始事件 | 267 / 276 | 269 / 274 |
| 音频开始到发现旧任务已停止 | 309 / 311 | 306 / 308 |
| 音频开始到首次临时转写 | 1,342 / 1,876 | 1,353 / 2,002 |
| 语音结束到首次临时标注 | −1,531 / −216 | −210 / 133 |
| 语音结束到修订确认卡 | 1,561 / 2,556 | 1,473 / 1,547 |

结束时点取最后一个超过语音活动阈值的 50 毫秒块末尾。负值表示说完前已观察到标注。旧任务是否停止按 50 毫秒轮询，临时标注和确认卡按 20 毫秒轮询。每组 5 个样本，P95 取最大值。中文首句仍有「立会」错字，改口规则只替换明确修订的短字段，带引号或含多条指令时保留原文。建议先核对最终确认卡。

从仓库根目录复测一轮，先退出常驻 AirPilot 和使用 18237 端口的本机服务。

```powershell
.\build.ps1
.\build.ps1 -TestHost
.\tools\LocalSpeech.ps1 -OnReady {
    foreach ($lang in 'zh','en') {
        & .\.build\InteractiveTests.exe --speech "--$lang"
        if ($LASTEXITCODE) { throw "Speech desktop test failed for $lang" }
    }
}
```

## SenseVoiceSmall

### 双语快捷切换

内置双语和单独 SenseVoice 的持续聆听在收集第一段声音时，先在本机准备 HTTP 客户端、音频表单和响应解析器。准备阶段不连接服务，也不发送测试音频。临时结果和终稿各用一个客户端，超时分别为 1.5 秒和 45 秒。只有同一次收音的同一个识别线程会复用它们，退出时释放。带密钥的配置、音频文件和按住说话不走此路径。无需增开服务或调整线程数。

本机两批各 16 次的[对照实测](parity.md#首段识别与短口令回读)中，第一次请求的耗时中位数从 105 毫秒降至 63 毫秒。这段时间包含模型推理，不包括收集音频、排队、绘制字幕或核实点击。

准备好下方的 SenseVoice 缓存和上文的 Whisper Base.en 后，双击 [Start-Dictation.cmd](../Start-Dictation.cmd) 使用 CPU 双语模式，或执行 `.\tools\Start-Local.ps1 -Vision -Bilingual -Demo` 加载视觉模型。麦克风菜单可以单独切换语音语言，界面语言保持不变。中文语音交给本机 SenseVoice（18244）。英文整句交给本机 Whisper Base.en（18237）。英文按住说话和 WAV 导入只使用 Whisper Base.en。修改识别服务地址、模型、密钥或启用 Windows 优先后，快捷切换关闭。退出时两项服务都停止。

双语配置下的英文持续聆听、实时听写和语音滚动会把临时音频片段交给本机 SenseVoice。普通指令的临时转写可以提示目标或停止任务。单独批准[听写](voice.md#实时听写一句)或[语音滚动](voice.md#语音滚动)后，连续两次一致的识别结果可以提前写入草稿或移动半屏。两种操作均可用鼠标或键盘中断。

一次 CPU 自检中，SenseVoice 在就绪前以 0 退出，随后原样重试两次均成功。另用独立进程复现了向启动管道写入 UTF-8 编码标记会触发提前退出的问题，无法确认首次异常的具体原因。现在服务读到管道末尾才退出。修复后管道测试通过，连续三次 `.\tools\Start-Local.ps1 -SpeechOnly -Bilingual -Test` 均通过，每次中英文各三句。该自检使用合成音频。

双击仓库里的 `Start-AirPilot.cmd` 时，脚本检查 SenseVoice 就绪标记、Base.en 权重与 uv 命令。三者齐全时启用双语方案，缺少时沿用默认选项。启动前仍会核对模型和运行时的哈希。语音识别依赖的文件均不随便携包分发。

### 准备与资源

这套备选服务使用 CPU，适用于 Windows x64。需已安装 64 位 CPython 3.13 和 [uv](https://docs.astral.sh/uv/getting-started/installation/)。双语自检还需要 Windows 的中文、英文合成音色和 .NET Framework 4.8。在仓库根目录运行以下命令。

```powershell
.\tools\LocalSense.ps1 -Download -Test
.\tools\LocalSense.ps1 -Benchmark -Port 18244 -Threads 4
python -I -S -B .\tests\SenseTests.py
```

[启动脚本](../tools/LocalSense.ps1)首次下载约 261 MiB 到 `.build\sense`。每次启动都校验[固定版本的 int8 模型、词表和许可文件](https://huggingface.co/csukuangfj/sherpa-onnx-sense-voice-zh-en-ja-ko-yue-2024-07-17/tree/2365baeacb507f821a0c8120fcee3d484dba7a07)及三个 Python 安装包的 SHA-256。uv 从缓存离线安装 sherpa-onnx、sherpa-onnx-core 2.0.4 和 NumPy 2.2.6 到本次运行目录，退出时清理。后续用 `-Test` 即可。需要第三方模型镜像时，在下载命令中显式添加 `-UseHfMirror`。模型转换见 [sherpa-onnx 说明](https://k2-fsa.github.io/sherpa/onnx/sense-voice/pretrained.html)，权重许可见 [FunASR 模型协议](https://github.com/modelscope/FunASR/blob/main/MODEL_LICENSE)。

单独运行 `.\tools\LocalSense.ps1 -Serve`，在 AirPilot 的本机语音设置里填入 `http://127.0.0.1:18244/v1/audio/transcriptions`，模型名用 `sensevoice`，密钥留空，取消勾选「优先使用 Windows 识别器」。用完按 Ctrl+C 关闭。若已准备好[本机规划模型](models.md)，也可用 `.\tools\Start-Local.ps1 -Sense` 启动整套会话，此时语音端口为 18237。

默认最多使用 4 个 CPU 线程，可加 `-Threads 2` 降低占用。本机单独加载模型并识别下表语料时，Python 进程峰值工作集约 345 MiB，不含 AirPilot 和规划模型。

在 Windows x64 混合核电脑上，启动器会尝试让临时 SenseVoice 进程只用性能核。如果性能核数量多于推理线程数，且每个性能核都对应两个逻辑处理器，就为每个性能核选编号较小的一个，减少识别线程挤在同一物理核上的机会。线程数恰好等于性能核数量，或性能核的超线程配置不一致时，保留性能核的全部逻辑处理器。性能核不够、系统已有 CPU 限制、处理器分属多个组或无法可靠识别时，沿用 Windows 调度。

本机 i9-13900H 有 6 个性能核。默认 4 线程的临时服务使用分布在这 6 个核上的 6 个逻辑处理器。指定 6 线程时可以使用全部 12 个，指定 7 线程时沿用系统调度。此设置不修改系统电源计划、线程数、AirPilot 界面或 Whisper 进程。运行 `.\tools\LocalSense.ps1 -SystemScheduling -Serve` 可对这次启动关闭优化。详见[短口令对照](parity.md#识别线程与短口令)与[原速滚动记录](parity.md#短口令的滚动时机)。单机样本不能预测其他设备的速度或功耗。

[识别服务](../tools/SenseServer.py)只监听 `127.0.0.1`，不验证调用者身份，其他本机程序也能访问。它在内存中逐条处理 WAV，不保存音频、文件名或转写日志。每次请求最多 2 MiB，音频最多 60 秒，格式为 16 kHz、单声道、16 位 PCM。上传限时 8 秒，单次推理超过 35 秒时服务会退出。

服务自动判断语种，默认启用数字和标点格式化，可用 `-NoItn` 关闭。仅明确标记为中文的请求会缩短开头的近静音段，最多移除 150 毫秒，保留发声前至少 50 毫秒已有音频。

### 合成语音基准

2026-12-17 在 i9-13900H 上使用 4 个线程和默认格式化设置。[自检](../tests/SenseTests.cs)通过 6 条中英文短指令和 10 项请求拒绝检查，[音频边界测试](../tests/SenseTests.py)通过 6 项。下表每组使用相同的 61 条指令，分别在切段前加入 0 和 400 毫秒静音，模拟刚开始录音及已经在聆听的情况。混合组用 Huihui 朗读含英文词或编号的中文指令，另两组分别使用 Huihui 和 Zira。

| 开头静音 | 语料 | 候选动作与内容正确 | 未解析 | 拟写入值有误 | 转写 P50 / P95 |
| --- | --- | ---: | ---: | ---: | ---: |
| 0 ms | 中英混合 | 12/21 | 1 | 8 | 71 / 79 ms |
| 0 ms | 普通话 | 15/20 | 1 | 4 | 61 / 82 ms |
| 0 ms | 英文 | 15/20 | 3 | 2 | 54 / 75 ms |
| 400 ms | 中英混合 | 12/21 | 1 | 8 | 64 / 75 ms |
| 400 ms | 普通话 | 15/20 | 1 | 4 | 56 / 82 ms |
| 400 ms | 英文 | 15/20 | 4 | 1 | 56 / 78 ms |

两组各 **42/61** 条建议正确。计时从交付内存中的合成音频到识别完成，包含切段和本机 HTTP 往返，不含合成、实际说话或审批时间。测试对照键入同一句得到的动作、字段和完整值，包含面板的英文格式建议。由于标点和大小写等差异，两组逐字完全相同的原始转写均为 0/61。编号仍可能把 `Z9` 听成 `C9`，正文也可能多出句号。执行前请核对完整内容。以上测试使用模拟字段，未打开麦克风或派发桌面操作。
