# Unity VR/MR 语音视觉交互项目说明

> **阅读入口（2026-11-10）：** 面向读者的中英文项目介绍 PDF 见 [项目介绍](项目介绍.md)。本文件是技术与操作指南；其中旧日志目录、中文 CSV 副本和 VLM 左墙位置已有后续更新，请结合 [修改记录目录](修改记录/README.md#2026-11-10) 阅读。

> **文档范围 / Scope:** Current behavior and setup notes. Values read from `Assets/Scenes/1.unity` describe that scene only; code defaults may differ. `ProjectSettings/EditorBuildSettings.asset` now lists `Assets/Scenes/1.unity` first and retains `SampleScene`. 静态文件核对日期：2026-11-09（未进入 Unity Play Mode）。

## 目录 / Contents

- [语音识别 / Speech recognition](#语音识别本地-whisper--speech-recognition-local-whisper)
- [视觉模型 / Vision model](#视觉模型ollama-与-gemini--vision-models-ollama-and-gemini)
- [无人机提问与纠正 / Drone questions and corrections](#无人机的提问与纠正--drone-questions-and-corrections)
- [用户实验 / User study](#用户实验--user-study)
- [手势指令 / Gesture commands](#手势指令只用指向--gesture-commands-pointing-only)
- [无人机后端 / Drone backend](#无人机后端--drone-backend)
- [场景与物理规则 / Scene and physics](#场景与物理规则--scene-and-physics-rules)
- [可调参数 / Tunable values](#可调参数一览)
- [清理记录 / Cleanup](#清理记录--cleanup-2026-10-27)

## 语音识别：本地 Whisper / Speech Recognition: Local Whisper

`VoiceManager.speechEngine` 默认为 **Whisper**（可切回 Wit.ai）。`WhisperSpeechInput` 录麦克风，发给本地服务 `WhisperServer/whisper_server.py`（faster-whisper，CPU int8）：默认（按住扳机说话）只录按住扳机期间的话，松开 0.25 s 后整段送去转写，中间停顿不切句；关闭 `VoiceManager.holdToTalk` 时一直在听，在约 1 秒停顿处切句，并需要唤醒词 "Leon"。转写结果照常经过澄清和命令流程。进入 Play 时若服务未运行会自动启动（日志在 `WhisperServer/server.log`），退出 Unity 时自动关闭；也可用 `Tools/Voice/Stop Whisper Server`、`start_whisper_server.bat`。

`VoiceManager.speechEngine` defaults to **Whisper** (Wit.ai remains selectable). `WhisperSpeechInput` records the microphone and sends utterances to the local server: by default only what is said while a trigger is held (one utterance per press, sent 0.25 s after release); with `VoiceManager.holdToTalk` off it always listens, cuts at ~1 s pauses and needs the wake word "Leon". Results go through the same clarification and command flow. The server starts with Play mode and stops when the Editor quits.

| 模型 / Model (int8, CPU) | 每句耗时 / per sentence | 内存 / RAM | 说明 / Note |
| --- | --- | --- | --- |
| `small.en`（默认 / default） | ~1.5 s | ~0.4 GB | 合成语音测试中关键词 0 错 / 0 key-word errors on synthetic tests |
| `medium.en` | ~3.9 s | ~0.9 GB | 真人识别不够准时再换 / switch if real speech needs it |
| `large-v3-turbo` | ~4.7 s | ~0.9 GB | 在本机 CPU 上太慢 / too slow on this CPU |

`vocabularyPrompt`（Leon、颜色、玩具名、box number …）显著减少唤醒词和物体名的误识别。`microphoneName` 留空时：在 Quest（Link / Air Link）中自动使用头显麦克风 "Headset Microphone (Oculus Virtual Audio Device)"（`headsetMicrophone`），在 XR Simulator 或平面窗口中用 Windows 默认麦克风；填写后按名称匹配。Windows 默认录音设备通常是笔记本麦克风，Link 不会改它，戴头显说话时离笔记本太远听不到。语音面板状态行显示当前麦克风和音量条（达到识别阈值时半满），说话时音量条不动就是麦克风选错了。依赖：Python 3.14 + `faster-whisper`（已安装）。

## 视觉模型：Ollama 与 Gemini / Vision Models: Ollama and Gemini

**`Assets/Scenes/1.unity` 保存的视觉后端是 Ollama**：服务器 `http://100.95.127.29:11434`，模型 `qwen3.5:9b-q8_0`。该场景同时保存了 Gemini 模型名 `gemma-4-26b-a4b-it` 和空回退列表，但这些设置在选择 Ollama 时不生效。运行时可在 **Study UI Settings** 中切换后端、服务器和模型。

注意区分场景值与代码默认值：`SceneVisionModel.cs` 新组件默认使用 Gemini、`gemini-3.6-flash`，并带有三个回退模型；该默认值不等于 `Assets/Scenes/1.unity` 当前保存的配置。本段参数仅对应 `1.unity`。

Gemini API key 可在 <https://aistudio.google.com/apikey> 创建，保存到 `UserSettings/GeminiApiKey.txt`（已被 git 忽略，修改后无需重启），或设置环境变量 `GEMINI_API_KEY`。主决策、精确定位和候选列表请求共用 `SceneVisionModel.cs` 的 `AskModel`。Gemini 坐标采用原生格式：点 `[y, x]`、框 `[ymin, xmin, ymax, xmax]`，取值 0–1000；429 限流按服务端等待提示最多重试一次。Gemini 免费层的数据使用和配额以当前 AI Studio 设置为准；正式实验前应核对伦理审批，并固定实验模型配置。

**历史性能备注（2026-10-27 测试，不代表当前场景配置）：** `gemma-4-31b-it` 曾出现 503 和 500 错误；`gemma-4-26b-a4b-it` 在当天测试中较稳定；Gemini Flash 免费层当时触发每日配额；本地 Ollama `qwen3.5:4b` 速度较快，但一次将 "yellow robot" 定位到鸭子。视觉流程和策略详见 [识图策略_VLM.md](识图策略_VLM.md)，模型调整历史见日期修改记录。

## 无人机的提问与纠正 / Drone Questions and Corrections

- **无人机显示 / Drone display**：`DroneDialogUI`（运行时自动加到无人机上）在无人机侧面显示对话气泡，在 UI 层上，不进 VLM 截图也不挡射线，按距离保持固定视角大小。任务进行中不显示文字，避免"读字"被当成凝视。
- **候选巡游 / Candidate tour**：目标不明确时，`SceneVisionShowing.cs` 让模型列出最多 `maxCandidates`（3）个候选包围框，每个框 9 条射线投票确定物体（或盒子），无人机按可能性依次飞到候选上方、放下爪子指着它、转向用户，问物体时是 `Is this the "pink bear"?`，问箱子时是 "Is this the destination?"（箱子名写在下一行）。回答 yes / 序号（"number two"）→ 选定并直接执行（复用模型已给出的另一目标；目的地是编号箱子时立即起飞，不再问模型，其它目的地再做一次精确定位）；no / next → 下一个；描述 → 模型带着整段对话重新判断；cancel → 取消。全部否定后改为文字提问。
- **凝视纠正 / Gaze correction**：在支持凝视停止的模式中，飞向物体途中（`FlyToSource`、`LowerClaw`），用户头部朝向对准无人机达到 `gazeDwellSeconds` 即停下、收爪、转向用户，问 "Is this the one you want?"（Quest 3 无眼动追踪，用头部朝向）。`Assets/Scenes/1.unity` 保存值为 3 s（`DroneMove.cs` 新组件代码默认值为 2 s）。下达指令后须先移开视线 0.5 s 才开始计时；看无人机下方的物体不算看无人机；`showGazeMeter` 控制 "Stop?" 进度条。回答 yes / continue → 继续；no 或描述 → 静默取消并按对话重新判断（被否定的物体不再被选）；等待期间不计超时。三个默认纠正实验条件会关闭凝视停下。

## 用户实验 / User Study

**2026-11-10 问卷流程：** Experiment 在 Post-hoc、During (no feedback)、During (feedback) 各条件的全部试次结束后显示同一份 12 题、1–7 分问卷，全部作答并保存成功后才进入下一条件；Debug 不强制问卷。三个条件问卷保存后，在 VR 面板回答最终比较题 Q1–Q4，再到本机 `127.0.0.1` 网页填写必答开放题 Q5；全部 5 题保存成功后才显示 Experiment complete。网页填写期间保持 Unity 运行，当前面向 PC Editor / Link，不代表 Quest standalone 已验证。问卷独立保存至 `ExperimentData/Experiment/Questionnaires/`（构建版根目录为 `Application.persistentDataPath`，受 `logFolder` 配置影响），每份条件后问卷即时保存；参与者、会话和条件顺序元数据固定，题目不含认知负荷或 NASA-TLX。题目、使用方法及验证步骤见 [项目问卷说明](实验后问卷_项目定制.md)，CSV 22 字段见 [日志字段说明](实验日志字段中文说明.md)。

**Questionnaire flow (2026-11-10):** Experiment requires the same twelve-item, seven-point questionnaire after each correction condition; every item must be answered and successfully saved before continuing. Debug keeps its existing flow. After all three condition forms are saved, participants answer comparative Q1–Q4 in VR, then complete required free-text Q5 in a browser on the same computer. The loopback page (`127.0.0.1`) requires Unity to remain running; this is the PC Editor / Link workflow, not verified Quest standalone support. Experiment completes only after all five comparative answers are saved. Each completed form is an independent CSV under `ExperimentData/Experiment/Questionnaires/`, relative to `Application.persistentDataPath` in a build and configurable through `logFolder`. Metadata preserves the participant, session, condition and experienced order. No cognitive workload or NASA-TLX questions are included. See the [questionnaire and test steps](实验后问卷_项目定制.md) and [CSV field guide](实验日志字段中文说明.md).

**2026-11-09 当前流程更新：** Play 后首先显示 **Debug / Experiment** 两个选项。Debug 保留条件选择菜单、语音状态面板和 VLM 识图调试层；VLM 截图预览固定在房间左侧墙面。Experiment 先显示实验总介绍，再逐页介绍全部条件的操作方法，随后自动按 `Condition Order` 执行，不出现条件选择菜单。每组完成后自动切换到下一条件的操作说明，按 Start 继续；`breakSeconds` 作为此页 Start 的最短等待时间。任务中隐藏进度 / 状态文字，保留 End experiment / Right 结果按钮与无人机的 `DroneDialogUI` 对话气泡。单次任务完成后仍显示不带次数的 Continue 页面，全部条件结束后显示 Experiment complete。所有运行时 UI 使用英文。项目定制的条件后问卷见 [实验后问卷_项目定制.md](实验后问卷_项目定制.md)，流程修改见 [顺序引导流程记录](修改记录/2026-11-09_Experiment顺序引导流程.md)。

**Current flow update (2026-11-09):** Play starts with **Debug / Experiment**. Debug keeps free condition selection and voice/VLM diagnostics; the screenshot preview stays on the left wall. Experiment presents an overview and every condition's instructions before the trials, then follows a snapshot of `Condition Order` automatically without a condition menu. At each transition it selects the next condition and repeats its instructions; Start waits at least `breakSeconds`. Trial status text stays hidden while End experiment, result confirmation and the drone dialogue remain available. Individual trials use Continue; the full sequence ends on Experiment complete. Runtime UI is English. See the [flow change record](修改记录/2026-11-09_Experiment顺序引导流程.md) and [project questionnaire](实验后问卷_项目定制.md).

> **2026-11-04 起的默认实验：三个纠正条件**（详见 [2026-11-04 修改记录](修改记录/修改记录_2026-11-04.md)）。研究问题：纠正的时机和助手的反馈方式如何影响用户纠正助手错误时的控制感、效率和偏好。三个条件都用 **语音 + 手势**：
> - **事后纠正**（Post-hoc，菜单名 Correct afterwards）：无人机工作时不听（按扳机无效）；完成后问 "Done! Is it right?"，参与者说 yes / 竖拇指 / 按 Right √ 确认，或按住扳机说要改什么，无人机重新执行（错的玩具先放回原处）。
> - **过程中纠正、无反馈**（During, no feedback，Correct on the way）：工作时按住扳机说纠正，无人机不停、不转向、不回答，途中直接改目标。
> - **过程中纠正、有反馈**（During, feedback，Stop and correct）：按下扳机无人机立刻停下并转向参与者，松开并识别出话后说 "OK, box 5!"，按新目标继续。
>
> 纠正可以说号码（"no, box five"）、指着说（"there"、"this one"），或逐步补充描述（"the brown bear" → "the one in the middle"）。当前大圈策略保留前几轮描述，优先核对目标可见表面的实际命中；若定位未取得目标，默认开启的 `Execute Best Region Candidate On Miss` 会在大圈内估计一个实际可搬候选并继续执行，另记估计事件，不能当成已验证命中。识别和判断有延迟：条件 2、3 里听懂时玩具已放下、或任务已完成而话还没处理完的纠正，会在完成后重新执行（试次等它处理完再结束）。三个条件都关闭凝视停下和举掌停下。当前实现见 [Teddy (4) 确认修复与站位恢复](修改记录/2026-11-09_Teddy4确认修复与用户站位恢复.md)。
>
> 麦克风：头显摘下一段时间再戴上后，经 Link 的头显麦克风可能只传静音（11-04 日志），快速摘戴一次即恢复。戴上头显后会自动重开麦克风；按扳机却没声音时，左侧 Menu 面板会提示参与者摘戴一次，日志记 `microphone_silent` / `microphone_reopened` / `microphone_ok`。条件顺序在 `UserStudy.conditionOrder` 手动设置（留空 = 按被试编号轮换 6 种顺序），每个条件 5 个 trial，条件之间有休息面板（`breakSeconds`）。每个 trial 可在 Post Hoc / During No Feedback / During With Feedback Tasks 中设置可选的计划错误（Wrong Toy / Wrong Box）。下面描述的 Voice / Gesture / Voice + Gesture 三个输入条件**代码全部保留**，只是默认不在菜单上，加回 Condition Order 即可恢复。
>
> **Since 2026-11-04 the default study has three correction conditions**, all with voice and pointing: post-hoc (not heard while working; checked and redone afterwards), during without feedback (heard while working; no stop, no turn, no answer; target changed on the way) and during with feedback (the trigger stops it, it turns to the user, carries on toward the corrected target when let go). Order: `UserStudy.conditionOrder`; Experiment switches automatically to the next instruction page, with a minimum rest set by `breakSeconds`; Debug uses a break panel. Planned errors per trial are optional. The input conditions below remain available when added to the order.

`VoiceManager.commandInput` 默认为 **Ask At Start**：进入 Play 后由 `UserStudy` 接管，在参与者面前显示 Debug / Experiment 选择面板，触碰按钮或按 1 / 2。Debug 进入条件菜单，可自由选择、继续或重做某一条件，最多显示四项；Change mode 返回入口。Experiment 进入总介绍和全部条件的操作介绍，只提供 Continue / Begin experiment，然后从配置的第一条件开始，按顺序自动进入下一条件的说明页。Experiment 使用开始时固定的完整顺序，支持六种不同条件，不受 Debug 四个按钮的限制。按钮支持指尖、手柄前端、面板射线、鼠标和对应键盘按键。

- 每个条件 `commandsPerCondition`（5）次命令。三个默认纠正条件先显示对应说明；旧的 Voice / Gesture / Voice + Gesture 输入条件仍保留原来的说明卡或互动教程（摆出指向手势 → 指一个玩具 → 指一个箱子，每一步检测到做对了才进入下一步，练习时无人机不动，可跳过）。按 Start 开始。
- 无人机报告 "Task completed" 才算完成一次：完成面板显示 Continue 和下一次的指令（如有），按 Continue 才开始下一次；任务运行期间不显示 trial 数或状态文字。失败、取消、被拒绝不计数，继续当前这一次。面板显示期间说的命令不执行（显示 "Not now"）。
- 说明、教程、完成提示仍显示主面板。Experiment 执行任务时，`hideTrialStatusText` 清空 HUD 的标题 / 状态文字，保留 End experiment 和结果确认按钮。End experiment 需要再次确认，未完成的当前试次记为 abandoned，已经完成的试次日志保留；再次从入口选择 Experiment 会开始新的一整轮。Debug 的 Menu 保留原有继续 / 重做逻辑。全部条件做完后只显示 Experiment complete 和 Finish。
- 面板在出现时放在用户面前（Menu 按钮在左下方），之后固定在原处，不跟随头部移动；摘下头显再戴上时重新放到面前。
- 防误触延迟和面板文字都在 Hierarchy 根目录的 **Study UI Settings** 物体上（`StudyUISettings` 组件；`UserStudy.uiSettings` 指向它）。
- **防误触**：面板换上新按钮（或刚出现在面前）后 `buttonDelaySeconds`（0.6 s）内按钮变暗、按不了（触碰、鼠标、按键都一样）；这段时间里碰到按钮的手指要先离开再按。这样按完上一个面板，手指不会连带按到下一个面板同一位置的按钮。
- **面板文字**：所有面板上的文字都在 Study UI Settings 的 **Texts** 里改；新增 Guided experiment 分组管理总介绍、条件预览标题、自动切换提示、结束页和退出确认。花括号是占位符，显示时自动替换：`{total}` 每个条件的命令数、`{done}` 已完成数、`{n}` 当前第几次、`{condition}` 条件名、`{participant}` 被试编号、`{order}` 本轮执行顺序、`{progress}` Debug 菜单上的进度、`{task}` 本次指令（没有则用 Any Task）、`{next}` 下一次的指令（另起一行，没有则为空）、`{ray}` / `{hold}` 按 Show Pointing Ray / Show Pointing Target 选的那句话。开头预览全部条件时不显示具体任务。改条件显示名不影响日志中的条件名。
- 条件从第 1 次开始时，所有玩具复位到 Play 开始时的位置（`resetToysForEachCondition`）。
- 可选：`voiceTasks` / `gestureTasks` / `voiceAndGestureTasks` 每一项对应一次命令：`instruction` 是显示给参与者的指令（如 "Put the pink bear into box 2"），`toy` / `box` 从场景里拖入"应该选的"玩具和箱子。填了 toy / box 后，每次用指向选错就记一次 `pointing_error`，完成时记录搬的是否正确。都留空则由参与者自选。
- **指向显示**（`UserStudy` 的 Pointing 设置）：`showPointingRay` 关闭后不显示指尖射线，判定范围自动放宽到 `SceneVision.guessToleranceDegrees`（15°），取离手指方向最近的玩具或箱子，所以指得不准也能猜到，但也可能猜错，猜错可以纠正；`showPointingTarget` 关闭后，选中前不显示 "?" / "↓" 和进度条，只有选中后才显示 "√"，由无人机说出它选了什么。教程和提示文字会跟着设置变化。
- 日志默认写在项目根目录（`UserStudy.logFolder: .`；Editor），播放器构建写在 `Application.persistentDataPath`。每次同时生成原始 CSV 和 `_中文注释.csv` 副本；原始字段名保持英文，中文副本表头写成“中文含义（原始字段名）”，数据行相同。UTF-8 带 BOM，Excel 可直接打开。事件表含时间、位姿、目标、指向、选区、模型输出及纠正定位核对；另每 0.1 秒记录玩具位姿 JSON。试次表记录最终 `toy_correct` / `box_correct`，并在原列末尾追加 `initial_source_name`、`initial_destination_name`、`initial_toy_correct`、`initial_box_correct`、`initial_selection_error`，区分初始误选与最后纠正结果；预期目标未配置时，相应正确性字段为空。预期配置只用于指标记录，不参与选择。字段读法见 [实验日志字段中文说明.md](实验日志字段中文说明.md)。
- 实验员按键：入口 1 / 2 选择 Debug / Experiment；仅 Debug 条件菜单支持 1 / 2 / 3 / 4 选条件。F6 前进介绍 / 开始任务 / 确认 Right；F7 取消退出确认或使用当前面板的第二按钮。任务中 F9 按两次退出，Experiment 会结束当前实验。按住 F8 = 按住扳机说话。被试编号在 Inspector 的 `UserStudy.participantId` 修改。

**旧输入条件中的停下与纠正 / Legacy stopping and correcting**：旧的 Voice / Gesture / Voice + Gesture 输入条件可以按住扳机说 "stop"（也认 "wait"、"hold on"、"停"、"停下"）、掌心朝无人机举手，或凝视无人机来停下并问 "What's wrong?"。三个默认纠正实验条件不使用这套交互：事后纠正条件在任务完成后确认；过程中无反馈条件不停、不转向、不回答；过程中有反馈条件由按下扳机触发停止。实验条件细节见上文和 [2026-11-04 修改记录](修改记录/修改记录_2026-11-04.md)。

**按住扳机说话 / Hold to talk**（`VoiceManager.holdToTalk`，默认开）：按住左手或右手手柄的扳机（键盘按住 F8）说话，松开就结束；按下时手柄短震，松开时轻震。只有按住期间的话会被听到和转写，不需要说 "Leon"，旁边的人说话、自言自语都不会干扰。命令、回答无人机的提问、说 "stop" 都一样要按住扳机。按下时如果这个手柄的射线正指着面板上的按钮，这一下只按按钮，不开麦克风。日志记 `push_to_talk`（哪个手柄）和 `talk_released`（按了几秒）。关闭 `holdToTalk` 恢复旧方式：麦克风一直听，命令以 "Leon" 开头，按一下右手扳机后 `triggerListenSeconds`（8 s）内的话不需要 "Leon"。

**手柄 + 手同时识别 / Hands with controllers**（`HandGestureInput.handsWithControllers`，默认开）：目标操作是一只手拿手柄按住扳机说话，另一只空手同时指向或做手势，左右可互换。`1.unity` 的 OVRManager 同时开启构建声明 `SimultaneousHandsAndControllersEnabled` 和启动开关 `launchSimultaneousHandsControllersOnStartup`。组件会在重新启用、戴回头显、恢复焦点或 XR 会话改变后重新申请并行输入；失败先每 2 秒重试，十次后改为每 10 秒继续尝试，不再永久放弃。Console 的 "Mixed input enable request accepted" 只表示原生请求被接受；实际左右手追踪状态在按下 / 松开说话键时写入 `mixed_input_state`，恢复请求写入 `mixed_input_status`。更换源码或启动配置后应退出当前 Play 再运行。实现、日志证据和验证范围见 [并行输入恢复记录](修改记录/2026-11-09_手柄按键与手势并用恢复.md)。

**射线按面板 / Rays on the panels**（`PanelPointers`，物体 VoiceManager）：和 Quest 系统菜单一样，拿在手里的手柄发出 Meta 的射线（`OVRRayHelper` 预制体），指着面板按钮扣扳机就按下；空手用系统的手部射线，拇指和食指捏合就按下。指着按钮时按钮变亮，射线末端有光标。手柄射线一直显示（`controllerRayAlways`，可关成只在面板上显示）；手的射线只在指到面板时显示，而且手在做指向、举掌、竖拇指时没有射线，所以手势条件里指玩具时看起来和以前一样。防误触延迟同样适用。手柄模型（Meta 的 `OVRControllerPrefab`）已放在 Camera Rig 的 LeftControllerInHandAnchor / RightControllerInHandAnchor 下。射线、光标和手柄模型都在 UI 层，不进 VLM 截图。

`VoiceManager.commandInput` defaults to **Ask At Start**. Play begins with Debug / Experiment. Debug offers free condition selection with diagnostics. Experiment presents an overview and all condition instructions, starts the first configured condition and switches to the next condition's operating instructions automatically. Its trial status stays hidden while End experiment, result confirmation and the drone dialogue remain visible. The default order is post-hoc correction, correction while working without feedback, then stop and correct; older input conditions can be added to `conditionOrder`. Each condition has `commandsPerCondition` (5) trials. Individual trials advance with Continue; all conditions end on Experiment complete. End experiment requires confirmation and retains completed logs; choosing Experiment again starts a fresh sequence. Event and command logs go to the project root in the Editor and `Application.persistentDataPath` in a build, with a second CSV copy using Chinese headers. Keys: 1 / 2 at startup, 1 / 2 / 3 / 4 for Debug conditions, F6 / F7 for panel buttons, F9 twice to exit. Hold a controller trigger or F8 while speaking. With **Point With Ray Only** and the selection region active, a green floor ring replaces the visible pointing ray; the model chooses a matching source inside it. See the [flow change record](修改记录/2026-11-09_Experiment顺序引导流程.md), [Chinese log field guide](实验日志字段中文说明.md) and [VLM strategy note](识图策略_VLM.md).

VLM 调试截图面板使用场景锚点 `Vision Panel Anchor`：当前位于 KidsRoom 左内墙前约 13 cm（世界坐标 `(-4.38, 2.9, -1.86)`，朝向房间），头显和桌面模拟器都固定在此处。/ The VLM diagnostic preview is pinned to `Vision Panel Anchor`, about 13 cm inside the KidsRoom left wall at world position `(-4.38, 2.9, -1.86)`, facing into the room, in both headset and desktop modes.

## 手势指令：只用指向 / Gesture Commands: Pointing Only

> 以下为旧的 Gesture 输入条件说明（代码保留，默认不在菜单中）；当前默认实验使用上文所述的三个纠正条件。

手势条件不开麦克风、不启动 Whisper；`HandGestureInput`（运行时加到 VoiceManager 上）读取手部追踪 Building Block 的 `OVRHand` + `OVRSkeleton`，`SceneVisionGestures.cs` 走与语音相同的任务入口（`TryStartRobotTask` → `DroneMove`），执行、完成反馈和凝视纠正都不变。目标直接由手指射线确定，不向 VLM 发截图。滑动手势已删除。

| 步骤 | 手势 | 无人机 |
| --- | --- | --- |
| 提问 | 不需要手势：空闲时无人机自己转向用户 | "Which one do you want?" |
| 选玩具 | 食指伸直、其余三指弯曲；射线从指尖沿食指射出。玩具上方出现 "?" 和进度条，手指保持不动 `pointDwellSeconds`（场景中 0.8 s）填满即选中，变成 "√" | "Where should I put the duck?" |
| 选箱子 | 指向箱子，出现 "↓" 和进度条，填满即开始任务 | 立即执行，之后与语音任务相同 |
| 改选 | 选箱子前指向另一个玩具 = 换玩具；倒大拇指 = 取消重来 | |
| 回答 / 停下 | 竖大拇指 = continue / yes；倒大拇指 = cancel / no。任务中凝视 2 s 或掌心朝无人机举手（`palmStopsTask`）会停下，然后指向另一个玩具或箱子 = 改任务 | 与说出这些词相同 |

- 射线：只要手在指向，就显示从指尖沿食指的光束，指到可选目标时变黄，碰到东西的地方有一个光点。`pointingRay` 默认 `IndexFinger`（`EyeThroughFingertip` 更跟随视线，不建议使用）。容差（只在指向辅助 NearMiss 时用）：玩具 `pointToleranceDegrees`（5°），箱子 `boxSnapDegrees`（10°）。
- 稳定性（2026-11-04）：指向手势"进入严、保持松"（开始：食指 < 35°、其余三指 > 50°；保持：食指 < 50°、其余 > 35°）；手部追踪短暂不确定时保持指向 0.5 s；射线经 One Euro 自适应滤波（`HandGestureInput.pointerSteadiness`，静止时 0.2 s）；射线从目标上滑出不到 `SceneVision.pointGraceSeconds`（0.25 s）仍算停在上面；只有指向手的射线以 > 120°/s 转动才算"扫过"。手指能下命令的条件里，手柄射线只在指到面板时显示。
- 高亮（2026-11-04，`TargetHighlight`）：手指停在的玩具或箱子本身变黄并轻闪（进度越满越亮），选中的玩具变绿并亮闪一下，作为目的地的箱子也闪一下；截图给视觉模型时自动去掉高亮。
- 防误选：提问后 0.5 s 才开始计时；选中玩具后手指仍停在它上面时，不会选中它旁边或后面的箱子；被拒绝的箱子要等手指移开才能再选；手快速移动时不计时；练习完成后要等手放下，才开始下一轮练习；无人机停下等纠正时，指向一律改任务（不当作回答）；无人机还在思考时不接受指向选择。
- 不显示射线时：取离手指方向最近（`guessToleranceDegrees`，15°）的目标，日志里记 "nearest, N deg off"；射线穿过目标时记 "hit"。选错的玩具在选箱子前改指即可，语音模式下也可以说 "no"；箱子选错时，说 stop、举手或凝视，然后指向正确的箱子。
- 无手部追踪时（如 XR Simulator）用键盘测试（`simulateWithKeys`）：F2（按住）指向，射线沿已追踪手的食指，否则从手柄发出，平面 Game 视图中跟随鼠标，最后才用头部朝向；F1 举掌、F4 竖拇指、F5 倒拇指。面板按钮也可以用手柄前端触碰。自动测试可设 `HandGestureInput.ScriptedPointing`。
- 编辑器里经 Link 看不到手时，确认头显已开启手部追踪，并在 Meta Quest Link 电脑端 设置 → Beta 中打开 Developer Runtime Features。

**语音 + 手势**：两种方式都可以用，也可以组合：
- 说话时手指停留（≥ 0.3 s）的玩具或箱子，代替话里的 "this / it" 和 "here / there"（例如按住扳机说 "put this there"、"put this into box 3"、"put the bear there"）。玩具和箱子都指了就不调用 VLM，直接执行；只指了一样就把它固定，另一样交给 VLM。话里说了具体名字（没有 this / there）时不采用手指，以免手随意停在别处造成误操作。
- 用指向选中玩具后，无人机问 "Where should I put…? or tell me"，这时按住扳机说 "box 2" 即可。
- 无人机用语言提问（包括候选巡游）时，指向一个玩具或箱子并保持 `pointDwellSeconds`（0.8 s），即作为回答。
- 说话期间手指的选择会暂停（最多 8 s），等话说完，再按话的意思处理。
- **语音 + 手势 / Point With Ray Only**：不靠手指停留来选玩具。当前启用 Pointing Selection Region 时，参与者看不到射线，而会在射线与地板的交点看到水平绿圈；默认半角 **15°**、可调 **1–30°**，圈线宽 4 cm。初始模糊描述可选择圈内最可能匹配的玩具；纠正继续使用同一大圈，累计描述并优先核对多处可见表面的实际命中。`Execute Best Region Candidate On Miss` 默认开启：有效搬运请求的目的地已明确、圈内有实际可搬候选时，模型漏定位也会估计一个候选并执行；类别作为优先依据，再按候选到圈心的 XZ 距离选择，估计可能错误并单独记录。该逻辑不读取实验预期答案，也不通过缩圈提高准确率。用户已确认的候选以实际物体及其候选截图检查圈内归属；原始指令中明确的目的箱保持固定，空白上下文中的单独 yes 不会生成新任务。关闭选区后才按 Show Pointing Ray 显示射线。详见 [当前修改记录](修改记录/2026-11-09_Teddy4确认修复与用户站位恢复.md)。
- **发给视觉模型的截图显示手和指向提示**（`UserStudy.handAndRayInView`，默认开）：启用指向选区时，截图和参与者视野都显示地板落点绿圈、不显示射线；选区关闭时截图才显示细洋红射线。说话时手指停稳就截图；模型根据绿圈或射线提示理解“这个 / 那里”，必要时参考图中射线命中坐标（`rayEndInWords`）。日志记 `pointing_in_view`。/ The capture shows the hand and, when enabled, a bright 4 cm horizontal ring centred at the ray's floor intersection without the ray; otherwise it shows the thin magenta ray.
- 用指向选中玩具后说 "no"（或 "not that one"）= 放弃这个玩具，无人机重新问 "Which one?"。

Gesture conditions open no microphone. Pointing only: when free, the drone asks "Which one do you want?"; point at a toy and hold still until the bar over it fills (`pointDwellSeconds`, 0.8 s in the scene), then point at a box the same way to start the task; pointing at another toy first changes the choice; thumbs up / down answer questions. The beam runs from the fingertip along the index finger whenever a hand points. Guards: the dwell starts 0.5 s after a question; no box is chosen while the finger still rests on the chosen toy; a refused box needs the finger to leave it first. Without tracked hands, F2 points from a tracked hand's index finger, else a controller, else the mouse, else the head. With voice as well, what the finger rests on while speaking stands for "this / it" and "here / there" (both shown: no VLM call); pointing also answers the drone's spoken questions, and after a toy is chosen by pointing, "box 2" without "Leon" answers "Where should I put it?".

- 已验证（2026-10-27，XR Simulator，用脚本模拟指向和语音输入）：三个条件的菜单、教程、计数与 Continue、Menu 退出后继续、玩具复位、面板期间拒绝命令、手势选玩具和箱子并执行、倒拇指取消、"put this there" 直接执行、"put this into box 6"（固定玩具，VLM 找箱子）、用指向回答候选巡游、指向后用语音回答箱子、被拒绝的箱子不重复尝试、两个日志文件。之后又验证：不显示射线时偏 9° 仍猜中最近的玩具并记 pointing_error、改指后记 pointing_changed 与 toy_correct / box_correct；没有 "Leon" 的命令被忽略、按扳机后被接受；任务中说 "Stop." 停下并用指向改箱子（不再触发多余的视觉请求）；思考中说 "Stop." 取消；指向选中后说 "no" 重新提问。尚未在头显中用真手、真扳机和真麦克风测试。
- 按住扳机说话、手柄 + 手同时识别、射线按面板（2026-10-27）：编辑模式测试通过（按住才录、按住时停顿不切句、松开 0.25 s 后结束、超长分段、旧模式不变；按住时命令不需要 "Leon"、只说 "Leon" 被忽略；面板射线命中按钮 / 背景 / 背面 / 两块面板取近的；射线长度、光标、材质、UI 层）。Play 模式和头显里还没测试（扳机、捏合、Multimodal 只能在真机上试）。

## 无人机后端 / Drone Backend

> **只使用无人机。** 旧的地面机器人与人形角色（`RobotMove`、`MobileManipulator`、`AvatarMove`、`AvatarReachPose` 及其编辑器工具，原本已整体编译关闭）以及场景里停用的 `MobileManipulator`、`AvatarRoot` 对象已于 2026-10-27 删除；需要时可从 git 提交 `b2d131c` 找回。`SceneVision` 在引用为空或失效时自动找到场景中的无人机。
> **Drone only.** The legacy ground robot and humanoid (code and parked scene objects) were removed on 2026-10-27; restore them from commit `b2d131c` if needed. SceneVision finds the drone automatically.

`SceneVision.robotMove` 的类型是任务基类 `RobotTaskRunner`，目前由抓钩无人机 `DroneMove` 实现。
`SceneVision.robotMove` is a `RobotTaskRunner`, implemented by the claw drone's `DroneMove`.

```text
VoiceManager → SceneVision → DroneMove (任务状态机 / task) → ClawDrone (飞行·绞盘·三指爪 / flight, winch, claw)
```

| 项目 / Item | 行为 / Behavior |
| --- | --- |
| 生成与接入 / Setup | `Tools/Generate Claw Drone Robot` 生成无人机并自动加 `ClawDrone` + `DroneMove`；`Tools/Robots/Connect Drone to Voice Tasks` 把 SceneVision 指向无人机。已有旧版无人机也可直接 Connect，会自动补组件。保存场景后生效。 |
| 飞行 / Flight | 无需 NavMesh。只倾斜 `DroneBody`（视觉），根节点保持竖直，绳索始终垂直。路径：直线 → 升到巡航高度（地面上 `cruiseHeight`，受天花板限制）再平飞后下降 → 巡航高度绕行。机身用 BoxCast、吊爪与所持玩具用 CapsuleCast 检测障碍；飞行中遇到新障碍会悬停重规划。 |
| 抓取 / Pick | 飞到玩具正上方（机身底部离玩具顶 `hoverClearance`，被家具挡住时就悬得更高、用更长的绳）；先检查绳索下放路径无遮挡（如玩具在桌下或书架格里会报错），张开三指、绞盘下放、合爪。至少两根可见指尖碰到玩具网格（`fingerContactTolerance`）连续两帧才抓住；小玩具被完全合拢的爪子包住也算。失败会重新对准，最多 `maxGraspAttempts` 次。 |
| 放置 / Place | 收绳、规划到目的地上方，物体离表面 `carryClearance` 时悬停，检查下放路径后用绞盘把玩具放到 VLM 选中的表面点，开爪释放（恢复重力），收绳；随后在原地升到至少巡航高度并转向用户，报告 `Task completed` 后悬停、持续面向用户等待下一条指令（勾选 `returnHomeAfterTask` 则改为飞回起点）。物体放下后若再被打断，仍按完成处理。 / After placing, rise to cruise height in place, turn to the user and hover facing them until the next command (`returnHomeAfterTask` restores flying back to the start). |
| 提问时 / Clarification | 整机原地转向用户相机。 |
| 手动飞行 / Manual | 空闲时：I/K 前后、J/L 转向、U/O 升降、R/F 放绳/收绳、G 抓取/释放爪下的刚体。 |
| 限制 / Limits | 绳长 `minCableLength`–`maxCableLength`（默认 0.12–1.6 m）；只能垂直下放，不能伸进有顶板的格子；任务取消时把已抓玩具复位到原位置。 |

## 场景与物理规则 / Scene and Physics Rules

- 实验场景是 `Assets/Scenes/1.unity`。Build Settings 以 `1.unity` 为首场景，`SampleScene` 仍保留。
- 头显视点根节点当前位于 `(0, 1.382, -1.86)`，朝向 `+Z`；该位置根据房间横向中心布置。
- 可搬运的玩具：根节点一个 Rigidbody，`Is Kinematic` 关、`Use Gravity` 开；各部件只放 Collider，不再加 Rigidbody。抓取时暂时变为 Kinematic、关重力，放下后恢复。
- 固定家具与墙：根节点 Rigidbody（可选）设为 Kinematic、关重力、`Freeze` 所有轴；各部件用贴合的子 Collider。不要给家具或房间容器加动态 Rigidbody，否则会带动整组物体。
- `Toys` 容器上的 Kinematic Rigidbody 必须保留，射线识别"整个玩具"依赖它。
- 箱子是名字以 `Grid_Unit_` 开头的根物体（`SceneVision.boxNamePrefix`）；射线打到箱子的任何部件（号码牌、侧板、边沿），都放到箱子内底。
- `Tools > Kids Room > Generate Scene` 会重新生成 `Assets/Scenes/KidsRoom.unity` 和 `Assets/KidsRoom/KidsRoom.prefab`，不是修复 `1.unity` 的按钮。

The study scene is `Assets/Scenes/1.unity` (first in Build Settings; `SampleScene` retained). The headset view root is at `(0, 1.382, -1.86)`, facing `+Z`. Toys have one dynamic Rigidbody at the root; fixed furniture is kinematic and frozen; keep the kinematic Rigidbody on the `Toys` container; boxes are root objects named `Grid_Unit_*`.

## 可调参数一览 / Tunable Values

下面是 Inspector 里可以调的值，"当前值"按 2026-11-07 的场景文件或代码默认值注明。打开 `Assets/Scenes/1.unity`，在 Hierarchy 里选中对应物体，在 Inspector 中修改。**退出 Play 后再改**（Play 中的改动会丢失），改完保存场景（Ctrl+S）。★ 是做实验时最可能要调的。

All values below are set in the Inspector of the named object in `1.unity`; change them outside Play mode and save the scene. ★ marks the ones most likely to matter for the study.

### 实验流程：`UserStudy`（物体 VoiceManager）

| 参数 | 当前值 | 作用 |
| --- | --- | --- |
| ★ Participant Id | P01 | 被试编号，写进日志文件名；Condition Order 留空时编号决定条件顺序 |
| ★ Condition Order | Post Hoc → During No Feedback → During With Feedback | Experiment 开始时固定的自动执行顺序；去重并支持全部六种条件。Debug 菜单最多显示前 4 项。留空 = 按被试编号轮换 6 种顺序；可加入旧输入条件 |
| ★ Commands Per Condition | 5 | 每个条件的 trial 数 |
| Break Seconds | 0 | 条件之间至少休息几秒（Continue 变暗）；0 = 随时继续 |
| Reset Toys For Each Condition | 开 | 条件从第 1 次开始时，玩具复位到 Play 开始时的位置 |
| ★ Post Hoc Tasks / During No Feedback Tasks / During With Feedback Tasks | 空 | 三个纠正条件每个 trial 一项：指令、应该选的玩具和箱子，以及可选的计划错误 Wrong Toy / Wrong Box（该 trial 第一个任务无人机改拿这个玩具 / 放进这个箱子） |
| Voice Tasks / Gesture Tasks / Voice And Gesture Tasks | 空 | 旧的三个输入条件，同上 |
| ★ Show Pointing Ray | 开 | 常规指向条件是否显示指尖射线；启用“射线单独指向 + 指向选区”时，参与者视野里改为落点绿圈、不画射线 |
| ★ Show Pointing Target | 开 | 选中前显示 ? / ↓ 标签和进度条；关掉后只在选中后显示 √ |
| ★ Point With Ray Only（Strategies） | 开 | 语音 + 手势时手指只表达指向，不靠停留选中。启用指向选区后，隐藏射线并在真实落点画绿圈；VLM 只可选圈内匹配的玩具。 |
| Pointing Selection Region | 开，半角 15°（可调 1–30°），圈线宽 4 cm | `UserStudy.usePointingSelectionRegion`、`selectionRegionHalfAngleDegrees`、`selectionFloorHeight`；需同时启用 Point With Ray Only 与 Hand And Ray In View。绿圈在地板上，以射线与地板平面的交点为中心，半径随视点到中心的距离增大；初始和纠正使用相同半角，纠正不会自动缩圈。KidsRoom 地板高度为 0.03 m；若射线没有向下交点，不显示圈或射线 |
| Allow Initial Region Guess | 开 | `UserStudy.allowInitialRegionGuess`；只在大圈内的初始请求允许从多个匹配玩具中选最可能的一项，前提是动作和目的地明确；关闭后保留原有歧义追问规则。该开关不注入错误，也不读取任务预期目标来代替模型选择 |
| Execute Best Region Candidate On Miss | 开 | `UserStudy.executeBestRegionCandidateOnMiss`；有效搬运请求有明确目的地和大圈内实际候选时，来源定位失败改为估计执行。优先名称类别，再选到圈心 XZ 距离最近的可搬玩具；纠正估计会排除被否定或当前待更换来源。估计可能错误，事件与已验证命中分开记录 |
| Hide Trial Status Text | 开（代码默认） | Experiment 任务期间清空 HUD 标题 / 状态文字，保留 End experiment 和结果确认按钮；Debug 显示状态文字 |
| ★ Hand And Ray In View（Strategies） | 开 | 语音 + 手势时，发给视觉模型的截图里显示手；选区开启时截图也显示落点绿圈、不显示射线。说话时手指停稳就截图；关 = 截图只有房间 |
| Ray End In Words（Strategies） | 开 | 另外用文字告诉模型射线末端在图中的坐标 |
| Ray Agrees Degrees（SceneVision） | 5 | 仅在关闭指向选区时，旧的射线一致性规则会参考此角度；开启选区时，模型在圈内选玩具，射线不覆盖模型结果 |
| Reopen Microphone When Put On（Strategies） | 开 | 戴上头显 1.5 s 后重新打开麦克风（经 Link 头显休眠后麦克风可能只传静音）；关 = 只在按键没声音后重开 |
| Panel Placement | (0, -0.1, 0.5) | 主面板出现的位置，相对眼睛的右、上、前（米） |
| Menu Button Placement | (-0.3, -0.13, 0.45) | Menu 按钮出现的位置 |
| Log Folder | `.` | Editor 输出到项目根目录；构建版输出到 `Application.persistentDataPath` |
| Ui Settings | Study UI Settings | 面板文字和按钮延迟所在的物体 |

### 实验面板文字和延迟：`StudyUISettings`（物体 Study UI Settings）

| 参数 | 当前值 | 作用 |
| --- | --- | --- |
| ★ Button Delay Seconds | 0.6 s | 面板换上新按钮后多少秒内按钮变暗、按不了，防止连按到下一个面板 |
| ★ Texts | 英文默认文字 | 面板上的所有文字；Guided experiment 管理新实验流程，其他分组管理条件说明、教程和任务面板。占位符见上文“面板文字” |

### 语音：`VoiceManager`（物体 VoiceManager）

| 参数 | 当前值 | 作用 |
| --- | --- | --- |
| Command Input | Ask At Start | Ask At Start = 实验菜单；Voice / Gesture / Voice And Gesture = 直接进入该模式（不计数，调试用） |
| Speech Engine | Whisper | 本地 Whisper，或云端 Wit.ai |
| Whisper Join Delay | 0.4 s | 一句话结束后再等多久，以接上被长停顿切开的下半句 |
| ★ Hold To Talk | 开 | 按住任一手柄扳机（F8）说话、松开结束，只听按住期间的话，不需要 "Leon"；关 = 一直听 + 唤醒词 "Leon" |
| Trigger Listen Seconds | 8 s | 只在 Hold To Talk 关闭时有用：按右手扳机（F8）后，多少秒内开始说的话不需要 "Leon" |
| Show Voice UI | 关（`1.unity`） | 墙上的语音状态面板（麦克风、听到的话、任务状态） |
| Headset Anchor | Voice Panel Anchor | 状态面板钉在哪个物体上 |
| Wit.ai dictation 一组 | 1 / 1.2 / 15 / 30 / 5 / 5 s | 只在 Speech Engine = Wit Ai 时有用；其中 Request Timeout Seconds 也用于 Whisper：话说了一半 30 s 没有下文就放弃 |

### 语音识别：`WhisperSpeechInput`（物体 VoiceManager，默认禁用，VoiceManager 需要时自动打开）

| 参数 | 当前值 | 作用 |
| --- | --- | --- |
| Model | small.en | 识别模型：small.en 约 1.5 s/句、0.4 GB；medium.en 约 3.9 s、0.9 GB |
| Vocabulary Prompt | Leon, put the pink teddy bear … | 提示词：列出 Leon、颜色、玩具名能提高识别率；场景里有新玩具名时加进去 |
| ★ Microphone Name | 空 | 麦克风名称的一部分；空 = 头显里用头显麦克风，否则用系统默认 |
| Headset Microphone | Oculus | Link 时头显麦克风名称包含的字 |
| ★ End Silence | 1.0 s | 静音多久算一句话说完；太短会把一句话切成两半。按住扳机说话时不用：松开扳机就结束 |
| Min Speech | 0.3 s | 更短的声音（咳嗽、点击）忽略 |
| Max Utterance | 15 s | 一句话的最长时间 |
| ★ Sensitivity | 3 | 声音要比背景噪声大几倍才算说话；环境吵就调大 |
| Min Level | 0.01 | 算作说话的最低音量 |
| Server Url / Start Server If Needed / Python Command | 127.0.0.1:8970 / 开 / py | 本地 Whisper 服务器设置 |

### 手的识别：`HandGestureInput`（物体 VoiceManager）

| 参数 | 当前值 | 作用 |
| --- | --- | --- |
| Pointing Ray | Index Finger | 射线方向：沿食指；Eye Through Fingertip = 从眼睛穿过指尖 |
| ★ Pointer Steadiness | 0.2 s | 手指静止时的射线平滑（One Euro 自适应滤波，手指移动时自动跟得更快）：太抖调大，太"粘"调小；替代原来的 Pointer Smoothing（0.08 s） |
| Show Pointer | 开 | 射线显示；实验中由 UserStudy 的 Show Pointing Ray 覆盖 |
| Palm Facing Degrees | 45° | 举掌时手心朝向无人机的允许偏差 |
| Raised Below Eyes | 0.35 m | 手掌低于眼睛多少以内仍算举起 |
| Hold Seconds | 0.4 s | 举掌、竖 / 倒拇指要保持多久 |
| Simulate With Keys | 开 | 键盘模拟：F1 举掌、F2 指向、F4 / F5 竖 / 倒拇指 |
| ★ Hands With Controllers | 开 | 一只手拿手柄时另一只空手也被识别（Meta Multimodal）；关 = 手和手柄整体切换 |

### 射线按面板：`PanelPointers`（物体 VoiceManager）

| 参数 | 当前值 | 作用 |
| --- | --- | --- |
| Ray Prefab | OVRRayHelper | Meta 的射线和光标（Meta XR Core SDK 的 Prefabs/OVRRayHelper） |
| Controller Ray Always | 开 | 手柄射线一直显示，像系统菜单；关 = 只在指到面板时显示。手的射线总是只在面板上显示。手指能下命令的条件（含三个纠正条件）里，手柄射线不论此项都只在面板上显示，免得和选玩具的手指光束混淆 |
| Hands | HandGestureInput | 用来判断哪只手在做手势（做手势的手没有射线） |

### 指向选择与视觉模型：`SceneVision`（物体 VisionManager）

| 参数 | 当前值 | 作用 |
| --- | --- | --- |
| ★ Point Dwell Seconds | 0.8 s | 手指停在目标上多久算选中 |
| Point Grace Seconds | 0.25 s | 射线从目标上滑出不到这么久仍算停在上面，进度条继续涨（只会选中射线碰到过的目标） |
| ★ Point Tolerance Degrees | 5° | 显示射线时，射线从玩具旁多少度内经过算指到 |
| Box Snap Degrees | 10° | 显示射线时，箱子旁多少度内算指到 |
| ★ Guess Tolerance Degrees | 15° | 不显示射线时，取多少度内离手指方向最近的玩具或箱子 |
| Point To Boxes Only | 开 | 只能指向编号箱子作为目的地 |
| Palm Stops Task | 开（基础场景值） | 任务中掌心朝无人机举手可让它停下；三个默认纠正实验条件运行时会关闭此行为 |
| Show Candidates With Drone | 开 | 目标不明确时，无人机飞过去逐个问 `Is this the "…"?` / "Is this the destination?" |
| Max Candidates | 3 | 最多展示几个候选 |
| Vision Backend | Ollama | `Assets/Scenes/1.unity` 保存值；代码新组件默认是 Gemini |
| Ollama Server / Model | `http://100.95.127.29:11434` / `qwen3.5:9b-q8_0` | `1.unity` 当前配置；Study UI Settings 可切换 |
| Gemini Model / Fallback Models | `gemma-4-26b-a4b-it` / 空 | `1.unity` 保存的备选配置；选 Ollama 时不使用 |
| Gemini Thinking Level | low | low 最快 |
| Gemini Timeout Seconds | 25 | 请求超时（秒） |
| Refine Points With Short Questions | 开 | 再问一次精确位置：更准，稍慢。目的地是编号箱子（"box 3"、"box three"、"the third box"、"box number 3"）时不问：直接放进 `Grid_Unit_03` 的箱底，每条命令省一次请求 |
| Show Vision Debug | 关（`1.unity`） | 调试叠加层（截图、模型选的点）；需要排查时再打开 |
| Box Name Prefix | Grid_Unit_ | 箱子物体名的前缀 |

### 无人机任务：`DroneMove`（物体 ClawDroneRobot）

| 参数 | 当前值 | 作用 |
| --- | --- | --- |
| ★ Gaze Dwell Seconds | 3 s | 盯着无人机多久让它停下；0 = 关闭凝视停下 |
| ★ Gaze Tolerance Degrees | 2° | 头部方向偏离无人机轮廓多少度以内仍算在看 |
| Show Gaze Meter | 开 | 盯着时在无人机上方显示 "Stop?" 进度条 |
| Cruise Height | 1.8 m | 巡航高度 |
| Climb Margin / Ceiling Margin | 0.4 / 0.15 m | 平飞前至少爬升多少 / 与天花板保持的距离 |
| Hover Clearance / Carry Clearance | 0.3 / 0.2 m | 下放抓爪时机身离玩具顶 / 携带的玩具离目的地 |
| Finger Contact Tolerance | 0.012 m | 指尖离玩具多近算接触 |
| Placement Clearance | 0.01 m | 放下时离表面的余量 |
| Max Grasp Attempts | 3 | 抓取失败最多重试几次 |
| State Timeout / Task Timeout | 25 / 150 s | 单个步骤 / 整个任务的超时 |
| Return Home After Task | 关 | 关：完成后原地升高等待；开：飞回起点 |
| Show Clearance | 0.6 m | 展示候选时机身离物体顶的距离 |
| Manual Control | 开 | 空闲时用键盘手动飞（I/K/J/L/U/O/R/F/G） |

### 无人机飞行：`ClawDrone`（物体 ClawDroneRobot）

| 参数 | 当前值 | 作用 |
| --- | --- | --- |
| Max Speed / Vertical Speed | 1.2 / 0.8 m/s | 水平 / 垂直速度，越快每次命令越快完成 |
| Acceleration | 2.5 m/s² | 加速度 |
| Yaw Speed | 120 °/s | 转向速度 |
| Max Tilt / Hover Bob / Rotor Speed | 12° / 0.012 m / 1800 | 只影响外观：飞行倾斜、悬停浮动、旋翼转速 |
| Min / Max Cable Length | 0.12 / 1.6 m | 绳长范围，决定能伸多深去抓 |
| Winch Speed | 0.45 m/s | 绞盘收放速度 |
| Finger Open / Closed Angle, Finger Speed | -30° / 20°, 90 °/s | 爪子张开 / 合拢角度和速度 |
| Body Center / Body Half Extents / Claw Radius / Obstacle Layers | — | 避障用的碰撞体积，一般不动 |
| Look At User | 开 | 提问时转向用户 |

### 无人机对话气泡：`DroneDialogUI`（物体 ClawDroneRobot）

| 参数 | 当前值 | 作用 |
| --- | --- | --- |
| Title Degrees | 1.5° | 气泡标题文字的视角大小，越大字越大 |

### 只能在代码里改的常量（不常用）

| 位置 | 值 | 作用 |
| --- | --- | --- |
| `SceneVisionGestures.cs` `SteadyPointSeconds` | 0.3 s | 说话时手指停多久算"指着"（this / there） |
| `SceneVisionGestures.cs` `PointBeforeSpeech` | 2 s | 开口前多久以内的指向仍算数 |
| `SceneVisionGestures.cs` `AskAfterIdle` / `AskAfterFailure` | 1 / 3 s | 无人机空闲 / 失败后多久重新问 "Which one?" |
| `SceneVisionGestures.cs` `FreshQuestionSeconds` | 0.5 s | 提问后多久才开始计停留时间 |
| `SceneVisionGestures.cs` `MaxSpeechHold` | 8 s | 说话时暂停指向选择的上限 |
| `DroneMove.cs` `GazeGrace` / `GazeRearm` / `GazeMeterDelay` | 0.3 / 0.5 / 0.5 s | 凝视：短暂移开不中断 / 下达命令后需先移开多久才计时 / 进度条多久后出现 |
| `UserStudy.cs` `ConfirmSeconds` | 6 s | Menu 按钮二次确认的等待时间 |
| `UserStudy.cs` `EnsurePanels` 中的宽度 | 420 / 320 | 主面板 / Menu 按钮宽度（像素 = 头显里的毫米） |
| `StudyPanel.cs` `TouchFront` / `TouchBehind` | 0.02 / 0.05 m | 指尖离按钮多近算按下 |
| `StudyPanel.cs` `PressShowSeconds` | 0.3 s | 按下的按钮先变黄多久才生效（之后才换下一个面板） |
| `WhisperSpeechInput.cs` `ReleaseTailSeconds` | 0.25 s | 松开扳机后再录多久，免得最后一个字被切掉 |
| `HandGestureInput.cs` `MultimodalRetrySeconds` / `MultimodalTries` | 2 s / 10 次 | Play 后多久重试一次打开手柄 + 手同时识别、最多试几次 |
| `PanelPointers.cs` `CursorLift` | 0.005 m | 射线光标浮在面板前多远 |
| `PanelPointers.cs` `CursorFullSizeAt` | 2 m | Meta 的光标（13 cm 宽）按 2 m 外的菜单设计；更近时按距离缩小，0.5 m 处约 3 cm，不挡按钮文字 |
| `HandGestureInput.cs` `PointStraight` / `PointCurled` / `KeepStraight` / `KeepCurled` | 35° / 50° / 50° / 35° | 开始指向 / 保持指向的食指和其余三指弯曲角度 |
| `HandGestureInput.cs` `UnsureSeconds` / `SweepSpeed` | 0.5 s / 120 °/s | 追踪不确定时保持指向多久 / 射线转多快算"扫过" |
| `HandGestureInput.cs` `PointerReach` / `CursorDegrees` | 10 m / 0.45° | 光束最长多远 / 命中光点的视角半径 |
| `SceneVisionCorrections.cs` `ListenWaitSeconds` | 10 s | 条件 3：松开扳机后若一直没识别出话，多久后继续原任务 |

## 清理记录 / Cleanup (2026-10-27)

- 删除：旧的地面机器人与人形角色代码（`AvatarMove`、`AvatarReachPose`、`MobileManipulator`、`RobotMove` 和编辑器工具 `RobotSceneIntegration`、`RobotIntegrationVerification`、`RobotReachDiagnostics`，原本已整体编译关闭），`RobotGraspGeometry` 里对应的旧代码段，`ClawDrone` 两个没有用到的属性；场景里停用的 `MobileManipulator`、`AvatarRoot` 对象、空的 `ObjectRegistry` 物体，以及 VoiceManager 上失效的 `LLMCommandParser` 组件。
- 加进场景（以便在 Play 前调参数）：VoiceManager 物体上的 `WhisperSpeechInput`（禁用，由 VoiceManager 打开）和 `HandGestureInput`，无人机上的 `DroneDialogUI`。
- 没有删：`Assets/TutorialInfo` 和 `Assets/Readme.asset`（Unity 模板自带的说明）、`Assets/_Recovery`（崩溃恢复场景，约 24 MB）、`Assets/Scenes/SampleScene.unity`、`Assets/Scenes/KidsRoom.unity`。都不被实验场景使用，可以手动删除。
- 找回删掉的文件：`git checkout b2d131c -- <文件路径>`。

Removed the compiled-out legacy ground robot and humanoid code and their parked scene objects, plus leftover missing-script components; added WhisperSpeechInput, HandGestureInput and DroneDialogUI to the scene so their settings are editable before Play. Restore anything with `git checkout b2d131c -- <path>`.
