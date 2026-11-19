# Unity VR/MR 语音视觉交互项目说明

> **阅读入口（2026-11-10）：** 面向读者的中英文项目介绍 PDF 见 [项目介绍](项目介绍.md)。本文件是技术与操作指南；其中旧日志目录、中文 CSV 副本和 VLM 左墙位置已有后续更新，请结合 [修改记录目录](修改记录/README.md#2026-11-10) 阅读。

> **文档范围 / Scope:** Current behavior and setup notes. Values read from `Assets/Scenes/1.unity` describe that scene only; code defaults may differ. `ProjectSettings/EditorBuildSettings.asset` now lists `Assets/Scenes/1.unity` first and retains `SampleScene`. 静态文件核对日期：2026-11-09（未进入 Unity Play Mode）。

> **逐次重新定位更新（2026-11-18）：** 候选框、候选列表、巡游确认、编号选候选和旧视觉证据 / 固定目标缓存已删除。每条搬运指令及描述性回答使用本句采集的图像，VLM 根据图像和完整任务语义定位一个最可能的目标；多个匹配物体不再触发候选列表。无法定位仍记录失败，不恢复场景猜选或按箱号查对象。拇指上 / 下的同意、拒绝和取消，以及 F4 / F5 仿真已删除；语音 / 面板控制、指向和掌心停止保留。完成验收 yes、明确继续 / 停止 / 取消仍是控制操作，不重新抓取。旧候选机制的删除过程见[单目标重新捕获记录](修改记录/2026-11-18_FreshTargetPerReply/README.md)。

> **Fresh target search (2026-11-18):** Candidate boxes, lists, tours, numbered candidate choices and cached visual evidence / pinned targets have been removed. The VLM uses the frame captured for each transfer command or descriptive reply and the active task context to locate one target. Failure does not trigger a scene-object estimate or numbered-box lookup. Thumbs-up / thumbs-down commands and F4 / F5 simulation are removed; pointing, palm stop, voice and panel controls remain. Completion acceptance and explicit continue / stop / cancel remain control actions rather than new grasps. See the [candidate-removal record](修改记录/2026-11-18_FreshTargetPerReply/README.md).

> **当前实验更新（2026-11-18）：** 正式实验保留参与者编号驱动的三条件顺序，任务改为 X / Y / Z 三套、每套五个不同类别，每会话共 15 个不同目标。任务套装与条件顺序独立轮换，避免某个条件固定使用某套任务；地图按用户红框并集内收并保留同类近邻。配置、目标名单、布局与验证范围见[本轮记录](修改记录/2026-11-18_StudyLayoutTaskSets/README.md)。预设目标仍只提供英文指令、高亮和结果指标，不强制模型选错。每条件后问卷为 Trust 14 题、Control 5 题及后置 Raw TLX 6 题，共 25 题，复用本机 HTML。第三份条件后问卷保存后，在头显完成四道比较题即可结束 Unity 实验。五道双语开放题可凭参与者编号在独立网页填写。目标玩具同时使用贴合模型的青色发光轮廓和上方青色箭头；目的箱的箱口矩形框和箭头均为黄色。

> **当前选择流程更新（2026-11-18）：** 已删除纠正结果的场景属性重排、模型定位失败后的场景枚举估计，以及口头 / 模型箱号直接映射场景对象的代码与开关。box N 需由 VLM 从图像定位；无反馈仍静默，失败只记录。指向选区、VLM 逐次单目标匹配、语音结果验收和正常像素到实体转换保留；选区现为固定世界半径 0.5 m，不再使用旧 15° 随距离放大的模式。详见[删除范围与验证记录](修改记录/2026-11-18_RemoveSelectionShortcuts/README.md)与下方当前指向设置。

> **重新选择更新（2026-11-18）：** 历史拒绝黑名单及拒绝对象坐标提示已取消；后续明确描述仍可重新选择同一物体。当前又删除了旧候选列表及其 back / 编号 / yes 选择流程，描述性回答统一重新截图定位；没有有效任务上下文的裸 yes 不凭空生成搬运任务。历史拒绝过滤的删除证据见[重新选择记录](修改记录/2026-11-18_RemoveRejectedToyBlacklist/README.md)，最新流程见上方单目标重新捕获记录。

> **Reselection update (2026-11-18):** Historical rejection blacklists and rejected-object coordinates were removed. A later explicit description may select the same toy again. The subsequent fresh-search update also removes candidate lists and their back / number / yes selection path; descriptive replies now reacquire the target from a new image. A bare yes without valid task context does not invent a transfer.

> **任务追溯更新（2026-11-17）：** 新试次日志与同一离线 HTML 保存每次任务原文、用户最终输入、首次选择和后续实际选择轨迹；最后实际选择与准备执行、错物放回及放置成功分别读取。缺失数据保持缺失，Debug reset 的不同尝试分别关联。详见[任务追溯记录](修改记录/2026-11-17_TaskTrace/README.md)与[日志字段说明](实验日志字段中文说明.md)。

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

`vocabularyPrompt`（Leon、颜色、玩具名、box number …）显著减少唤醒词和物体名的误识别。`microphoneName` 留空时：在 Quest（Link / Air Link）中自动使用头显麦克风 "Headset Microphone (Oculus Virtual Audio Device)"（`headsetMicrophone`），在 XR Simulator 或平面窗口中用 Windows 默认麦克风；填写后按名称匹配。Windows 默认录音设备通常是笔记本麦克风，Link 不会改它，戴头显说话时离笔记本太远听不到。语音面板状态行显示当前麦克风和音量条（达到识别阈值时半满）；说话时不动应检查当前输入、静音、佩戴与 Link 连接，不能仅凭低电平断定设备选错或硬件损坏。依赖：Python 3.14 + `faster-whisper`（已安装）。

**正式实验麦克风校验（2026-11-17）：** 每次 Experiment 在参与者登记之后、操作说明和 Trial 之前显示英文 **Microphone check**。页面显示当前设备、实时电平、录音 / 转写状态和本次最终转写；按住任一扳机或 F8，说 **“Microphone check”** 后松开。Continue 需本次实际录音有足够电平、收到本次非空最终转写，且当前没有录音 / 转写进行中；参与者核对显示确为自己所说后点击 Continue。没有跳过校验的入口。键入、Space 模拟、partial、旧请求或仅服务健康不能通过，也不会把校验话语计入任务 `user_input` / `command`、试次输入数组或机器人动作。测试短句与 Ready 提示的最新精简见[箱号反馈与提示记录](修改记录/2026-11-17_BoxFeedbackAndPrompts/README.md)。

无声音时先短暂摘下头显再戴好，检查头显和 Windows 输入静音，点击 **Retry microphone / F7** 并重新按住说话；持续无声时重新连接 Quest Link 或请研究者检查。Retry 使用原配置设备，清除旧校验证据；校验期间摘戴 / 重开输入也需重新测试。Trial 中检测到静音时，即使正式模式隐藏普通任务状态，仍显示重戴提示、当前输入和 Retry microphone；它追加在原 Right / Menu 按钮之后，不确认结果、不暂停 / 取消机器人。具体行为与验证状态见[麦克风校验记录](修改记录/2026-11-17_MicrophoneCheck/README.md)。本轮不改变原语音阈值、默认设备或三种实验条件。

Each formal session now requires a microphone check after participant registration and before the operating instructions. The panel shows the configured input, live level, recording status and fresh final transcription. Hold either trigger or F8, speak, then release; Continue requires recorded signal and a nonempty final response from this check, followed by participant confirmation. Test speech stays outside the robot task pipeline. A silent input shows rewear / mute / retry instructions even when ordinary trial status is hidden. Retry reconnects the configured input without changing robot actions or condition feedback.

按用户要求，**每次调试先在 Edit Mode 编译并确认无错误，再进入 Play Mode**；重开 Editor 后重新核对编译结果。本轮已通过编译、独立校验逻辑和真实 Edit UI 检查，Play 仅验证了未通过时不能进入任务；尚未证明真实佩戴录音或完整成功链路恢复。退出 Play 曾发生 Unity 原生崩溃，原因尚未确定，范围与证据见[本轮验证记录](修改记录/2026-11-17_MicrophoneCheck/README.md)。

## 视觉模型：Ollama 与 Gemini / Vision Models: Ollama and Gemini

**`Assets/Scenes/1.unity` 保存的视觉后端是 Ollama**：服务器 `http://100.95.127.29:11434`，模型 `qwen3.5:9b-q8_0`。该场景同时保存了 Gemini 模型名 `gemma-4-26b-a4b-it` 和空回退列表，但这些设置在选择 Ollama 时不生效。运行时可在 **Study UI Settings** 中切换后端、服务器和模型。

Unity 当前输出的视觉截图为 **2304×1728（4:3）**，JPEG 质量 **80**；该尺寸两边均为 32 倍数，用于增加密集玩具的图像细节。Qwen3.5 的 Ollama 请求显式使用 **16K 上下文**（`options.num_ctx=16384`），为指令和对话留出空间；这是每请求选项，不持久修改服务器设置。/ Unity currently captures **2304×1728 (4:3)** images at **JPEG quality 80**, with both dimensions divisible by 32 to retain more detail among densely placed toys. Qwen3.5 Ollama requests explicitly use a **16K context** (`options.num_ctx=16384`) to leave room for instructions and dialogue; this per-request option does not persistently change the server settings.

主场景的 **Ollama Thinking** 已启用。主决策、单目标重定位、精确点短问和纠正都由 `AskModel` 发送 `think: true`。定位和执行仍使用 `message.content` 中的结构化结果。单次 Ollama 请求超时为 120 秒。其他未设置该字段的场景默认关闭 Thinking。[Ollama Thinking 文档](https://docs.ollama.com/capabilities/thinking)

**Ollama Thinking** is enabled in the main scene for `qwen3.5:9b-q8_0`. Initial decisions, target localization, refinement, and corrections use the shared `AskModel` path with `think: true`. The application reads the structured result from `message.content`. Each Ollama request has a 120-second timeout. Scenes without a saved setting default to Thinking off.

注意区分场景值与代码默认值：`SceneVisionModel.cs` 新组件默认使用 Gemini、`gemini-3.6-flash`，并带有三个回退模型；该默认值不等于 `Assets/Scenes/1.unity` 当前保存的配置。本段参数仅对应 `1.unity`。

Gemini API key 可在 <https://aistudio.google.com/apikey> 创建，保存到 `UserSettings/GeminiApiKey.txt`（已被 git 忽略，修改后无需重启），或设置环境变量 `GEMINI_API_KEY`。主决策和精确定位请求共用 `SceneVisionModel.cs` 的 `AskModel`。Gemini 点坐标采用原生格式 `[y, x]`，取值 0–1000；旧候选框格式与请求已删除；429 限流按服务端等待提示最多重试一次。Gemini 免费层的数据使用和配额以当前 AI Studio 设置为准；正式实验前应核对伦理审批，并固定实验模型配置。

**历史性能备注（2026-10-27 测试，不代表当前场景配置）：** `gemma-4-31b-it` 曾出现 503 和 500 错误；`gemma-4-26b-a4b-it` 在当天测试中较稳定；Gemini Flash 免费层当时触发每日配额；本地 Ollama `qwen3.5:4b` 速度较快，但一次将 "yellow robot" 定位到鸭子。视觉流程和策略详见 [识图策略_VLM.md](识图策略_VLM.md)，模型调整历史见日期修改记录。

## 无人机的提问与纠正 / Drone Questions and Corrections

- **完成后的箱号反馈（2026-11-17）**：Post-hoc 的 Done / “Is it right?”、完成 / review 事件及事后纠正上下文使用真实完成里程碑保存的目的地箱名称，不用残留模型标签代替。例如模型标签写 box 8、实际执行目的地为 `Grid_Unit_02` 时，完成反馈显示 box 2；模型原始识别仍保留供分析。错物放回不形成最终完成快照，新的任务 / 重置清除旧快照。此处表示实际使用的目的地引用，稳定落箱仍另看 `placement_verified`。详见[箱号反馈修复](修改记录/2026-11-17_BoxFeedbackAndPrompts/README.md)。
- **无人机显示 / Drone display**：`DroneDialogUI`（运行时自动加到无人机上）在无人机侧面显示对话气泡，在 UI 层上，不进 VLM 截图也不挡射线，按距离保持固定视角大小。任务进行中不显示文字，避免"读字"被当成凝视。
- **逐次单目标定位 / Fresh single-target search**：每条搬运指令和描述性回答使用本次输入的图像，优先定位符合完整描述的玩具。来源点命中可搬玩具后直接采用该物体，选错物品是实验中可观察的选择错误。只有来源缺少坐标、坐标无效或未命中可搬玩具时，VLM 才在同图补找最符合描述的可搬玩具。目的地沿用当前指令或有效对话中的要求。已删除候选框、列表、巡游展示、框内投票、近邻球形射线及 yes / 编号固定候选。
- **方位 / Spatial relations（2026-11-18）**：`SpatialRelationPolicy` 对全部玩具共用，不按 Car、Teddy、Duck、Robot 或 Flashlight 分设例外。未明确参照视角时，命名参考物与手持玩具的水平方位均从该截图的参与者视角判断：前方为参考物靠近参与者的一侧，后方为远侧，左右沿参与者的水平左右；允许横向错开，斜向描述需同时满足前后和左右。上下按实际竖直关系判断，不能仅用图片 y 坐标代替高度或地面深度。远近与最左 / 最右等最值、中间 / between、邻近及容器内外也需结合完整描述和有效比较范围判断。明确的 `you / your` 指无人机、`me / my` 指参与者；明确要求玩具自身正面、背面或朝向时，采用图中可见证据，不把模型轴当作正面，不凭类别猜测。手持玩具用当前位置及其地面投影作参照；拿起前后不自动更换方向定义。初始指令、补定位、纠正和目的地精化共用此规则，目的地精化同时保留有效对话、同图参照说明和用户指定子区域。规则覆盖不等于真实 VLM 方位准确率已通过验证。
- The VLM first looks for a toy that fits the full description. When the source ray hits a pickable toy, the system uses that toy and retains the requested destination. A wrong hit is an observable selection error in the experiment. A missing or invalid point, or a ray that fails to hit a pickable toy, can trigger a second search for the closest visible match in the same image. One shared spatial policy applies to every toy category. Unqualified horizontal relations around a named or held landmark use the participant's viewpoint in that captured image: front is its nearer side, behind its farther side, and left/right follow the participant's horizontal sides. Diagonal relations retain both components. Height, distance and extrema, between/middle, proximity and inside/outside use their stated physical relation and comparison scope. Explicit user-relative, drone-relative or toy-facing wording takes priority; a toy's own facing needs visible evidence. A held toy uses its current position and ground reference with the same direction rules. Initial searches, localization, corrections and destination refinement share this policy; refinement retains the active dialogue, same-image reference notes and requested subregions. These prompt rules do not establish measured VLM accuracy.
- **凝视纠正 / Gaze correction**：在支持凝视停止的模式中，飞向物体途中（`FlyToSource`、`LowerClaw`），用户头部朝向对准无人机达到 `gazeDwellSeconds` 即停下、收爪、转向用户，问 "Is this the one you want?"（Quest 3 无眼动追踪，用头部朝向）。`Assets/Scenes/1.unity` 保存值为 3 s（`DroneMove.cs` 新组件代码默认值为 2 s）。下达指令后须先移开视线 0.5 s 才开始计时；看无人机下方的物体不算看无人机；`showGazeMeter` 控制 "Stop?" 进度条。回答 yes / continue → 继续；no 或描述 → 按对话重新判断，不建立历史对象黑名单；等待期间不计超时。三个默认纠正实验条件会关闭凝视停下。

## 用户实验 / User Study

### Latin Square 与预定义任务 / Latin Square and predefined tasks（2026-11-18）

每次选择 **Experiment** 都先填写参与者序号，只接受正整数；可用实体键盘，或屏幕数字键盘配合鼠标 / 原有 VR 面板指针。确认前不开始正式会话、不打开该参与者的实验日志。序号规范为 `P01`、`P02` 等匿名 ID，编号和实际顺序在会话开始时固定；重新开始 Experiment 需要重新填写。Debug 保留自由选择条件的菜单。

当前正式入口顺序为 **参与者登记 → Microphone check → 总操作说明 → 首条件说明与练习 → 首条件五任务与问卷 → 下一条件说明与练习**，按冻结顺序完成三个条件。每种情景各一个练习，紧邻该条件的正式任务，不再集中提前做完。校验失败或尚未收到本次有效最终转写时，Continue 不可用；Back 可返回登记，不能绕过校验进入练习或任务。每次重新开始 Experiment 需重新校验，各条件仍须完成其对应练习。校验与练习不改变下表的正式条件顺序，详见[麦克风校验](修改记录/2026-11-17_MicrophoneCheck/README.md)。

本轮 **A = Post-hoc**、**B = During (no feedback)**、**C = During (feedback)**。参与者序号 `n` 采用 `((n - 1) % 3) + 1` 分配行号：

| Latin Square 行 | 参与者序号示例 | 正式实验条件顺序 |
| --- | --- | --- |
| Row 1 | 1、4、7… | A → B → C |
| Row 2 | 2、5、8… | C → A → B |
| Row 3 | 3、6、9… | B → C → A |

正式实验的三条件顺序直接取该表，覆盖主场景中旧的非空 `conditionOrder`；不再使用原来的六排列轮换。Debug 仍可使用 Inspector 条件菜单，自由调试。当前任务分为 X / Y / Z 三套，每套各有一个 Teddy、Car、Flashlight、Robot、Duck 目标；每条件只做分配到的五项，三条件合计 15 个不同目标。套内使用冻结的配置顺序。

任务套装分配与上表的条件先后独立。参与者 1–3 的固定条件 A/B/C 分别使用 X/Y/Z，4–6 使用 Y/Z/X，7–9 使用 Z/X/Y，之后每九人重复。套装行号为 `((n - 1) / 3) % 3` 的整数除法结果；与三个条件顺序交叉成九种安排。编号确认后在会话开始时冻结映射，途中更改源编号不重标当前会话。Debug 的 A/B/C 固定对应 X/Y/Z，切换条件即可检查各套。详见[任务名单与分配](修改记录/2026-11-18_StudyLayoutTaskSets/任务名单与分配.md)。

`UserStudy.usePredefinedTasks` 默认开启；`predefinedTaskSequence` 指定 JSON TextAsset，留空读取 [Assets/Resources/PredefinedTasks.json](Assets/Resources/PredefinedTasks.json)。当前 `schemaVersion: 2` 保留顶层 `trials`，每项为 `trialId`、英文 `instruction`、`targetToyPath`、`destinationBoxPath`，另有 `taskSetId`（X/Y/Z）及 `toyCategory`。预检要求三套各五类各一、共 15 个不同目标；整体校验后冻结引用，不覆盖 Inspector 原 `commandsPerCondition`。旧 `schemaVersion: 1` 继续按共享序列读取，不重写旧数据。路径从场景根开始，以 `/` 分隔并区分大小写；缺失目标、重名歧义、不可搬目标或不可用箱面阻止开始。旧 `wrongToyPath` 仍被忽略，不自动挑错或将预期答案替换成执行目标。

本轮地图使用用户确认的全部红框区域：中央区与前方整宽区域的并集；玩具完整旋转占地须在边界内，箱体夹缝及后方禁放，实际站位和无人机起点保持原位。按用户反馈取消无人机脚下人为设置的空区，以实际碰撞体和高度相交检查为准。位置及朝向错位混排，同类参考圈计数包含被指向目标自身；“至少三个同类候选”等于目标加至少两个其他同类。此前按旧 15° 模式的几何验收为 400/400 件参考圈内同类至少三个，其中 251/400 件同色同类至少三个；这些数量结论不适用于当前固定半径光圈。几何圈内不代表无遮挡、真实指向必然圈入或模型一定误选；布局、最终目标和当时验证范围以[本轮记录](修改记录/2026-11-18_StudyLayoutTaskSets/README.md)为准。

每次 Trial 和 Debug 重试恢复保存的玩具布局与物理状态，机器人沿原取消 / 悬停逻辑留在当前位置，下一任务不返回统一起点。清除前一任务标记后，**贴合模型的青色发光轮廓和上方青色箭头**共同持续标记当前 Target Toy；箭头恢复原有形状与尺寸，随目标模型顶部移动，玩具悬浮圆环保持取消；**黄色箱口矩形框和箭头**继续标记预定义 Destination Box。两者在 Debug 与 Experiment 都显示。目的地标记曾于 2026-11-18 从琥珀色统一改为亮品红色，见[颜色调整记录](修改记录/2026-11-18_DestinationHighlightContrast/README.md)；当前箱口框和箱子箭头均改为黄色。主场景箱框按箱口内部几何绘制，不随编号标牌或箱内物体扩大；不跟随模型临时选择的其它目的地。标记不永久改写原模型材质，也不改变刚体、碰撞体或抓放方式；VLM 截图期间两种标记一同隐藏并在渲染后恢复。完成、失败、重置、切换或退出会清除两种标记。

Ready 与任务 HUD 共同显示 **`Target toy: Car (3)`** 形式的当前目标对象精确名称及原英文任务指令，便于参与者核对发光轮廓对应的玩具；这里的名称读取预定义目标，只用于任务提示和指标，不作为感知输入。Ready 的辅助提示为 **“The glowing outline and arrow mark your target. Put it in the marked box.”** 按 **Start task / F6** 只是开放当前试次的原语音 / 手势交互；参与者仍需按住扳机或 F8 下达指令，系统不自动选 Wrong 或 Target。高亮自动读取既有任务配置，无需新增 Inspector 配置；Destination 的 CSV / HTML 字段继续使用原 schema。目的地箱标记的原始实现见[目的地箱高亮记录](修改记录/2026-11-17_DestinationHighlight/README.md)，其中旧玩具圆环已由青色发光轮廓替代，玩具上方箭头现已恢复并与轮廓同时显示；旧短文案见[箱号反馈与提示记录](修改记录/2026-11-17_BoxFeedbackAndPrompts/README.md)。

预定义 Target / Box 用于指令、视觉提示和正确性指标，不参与模型选择或纠正目标的真值守卫。首次可能自然选对，也可能误选；没有发生纠正也可按原条件完成，不再要求每个 Trial 必须抓错或必须纠正。话语、指向、VLM、自然错误后放回与 follow-up 保留；语言目标选择已改为逐次新图定位，旧候选确认流程删除。Post-hoc 仍在动作完成后检查 / 纠正；During (no feedback) 仍不因纠正停下、转向或回答；During (feedback) 仍由扳机触发暂停、转向与反馈。原松爪及受阻释放行为保持。

Debug 显示 Trial、预期 Target / Box、实际来源与状态，保留 Previous / Reset / Next（Page Up / Home / Page Down）；Experiment 隐藏开发按钮。CSV 保留统一会话时钟、实际里程碑、`trial_attempt`，并追加 `participant_number`、`latin_square_row`、`condition_order`。`placement_s` 表示正常松爪，`placement_verified` 是独立只读落箱核验，不能互相替代。

**当前问卷更新（2026-11-19）：** 保留情境化 Trust 14 题（0–100%，步长 10%）和 Perceived Control 5 题（1–7），在其后追加 NASA-TLX 六个标准维度（0–100，步长 5），共 **25 题**，版本 `TPSHRI14-PC5-RTLX6-Drone-20261119-v1`。A/B/C 每条件五个正式 Trial 后复用现有网页填写，全部回答并实际保存成功后进入下一条件。T9/T11/T14 使用 `100 - 原始分`，PC3 使用 `8 - 原始分`；TLX Performance 的 Perfect = 0、Failure = 100，已为高分高负荷方向，不再反向。Trust、Control 与无权重 Raw TLX 六维均值分别计算，不合总分、不生成原版加权 TLX。第 15 个正式任务及第三份条件后问卷完成后，回答头显内四道比较题。前三道已答时，选择第四道偏好题并成功保存便结束 Unity 实验。五道双语开放题可通过 `Start-StudyQuestionnaire.cmd` 独立填写。头显比较版本为 `Drone-Comparative-Choices-20261119-v2`，网页版本为 `Drone-Comparative-Written-20261119-v2`。完整资料为 5 份 CSV、84 条回答（75 + 4 + 5）。原始答案、计分结果和六维 TLX 原始分保留，旧 19 题 / HDI-12 / SoAS-13 按版本独立读取、不补零。Trust / Control 仍明确是任务情境化改编。完整题目、来源和字段见[问卷说明](实验后问卷_项目定制.md)与[日志说明](实验日志字段中文说明.md)。

**Current update (2026-11-18):** Participant registration assigns condition order ABC, CAB or BCA by `(n - 1) % 3`; A is Post-hoc, B is During without feedback and C is During with feedback. The task configuration now contains three matched sets X/Y/Z, each with one Teddy, Car, Flashlight, Robot and Duck trial. Each condition uses five assigned tasks, so a session has 15 distinct targets. The task-set mapping rotates independently: participants 1–3 use A=X/B=Y/C=Z, 4–6 use A=Y/B=Z/C=X, and 7–9 use A=Z/B=X/C=Y; the nine schedules repeat. Assignment freezes at session start. Debug maps A/B/C to X/Y/Z for inspection. JSON schema 2 adds `taskSetId` and `toyCategory` to each flat trial entry and validates three sets of five unique targets; schema 1 remains supported as a shared sequence. Trial IDs and event details retain the set and frozen assignment without changing the CSV schema. All 400 toys have been staggered within the union of the user-approved central and front areas, outside box gaps and rear areas, and saved in the main scene. The artificial empty circle beneath the drone was removed; actual collider and height overlap checks apply. In the earlier 15-degree layout check, all 400 reference circles contained at least three same-type toys including the target, and 251 contained at least three of the same colour and type. These counts do not apply to the current fixed-radius ring. Unity compilation, 100 Edit Mode task checks and 42 schedule checks passed; these geometric checks do not establish equal difficulty, real VLM error rates or successful grasps. No Play Mode, XR Simulator or Quest test was run for that layout update; those results do not validate the subsequent toy-outline update. Same-type circle counts include the target and are geometric checks rather than guarantees of visibility or VLM errors. See the [layout and allocation record](修改记录/2026-11-18_StudyLayoutTaskSets/README.md) and [task list](修改记录/2026-11-18_StudyLayoutTaskSets/任务名单与分配.md). A cyan glowing outline follows the target toy model together with the restored cyan arrow above it. The arrow keeps its original shape and size and follows the top of the model; the floating toy ring stays removed; the destination box uses a yellow rim frame and arrow. Both cues remain hidden during model capture and restore afterward, without permanently rewriting the original model materials. Ready and the task HUD show the exact target object name, such as `Target toy: Car (3)`, alongside the original English instruction so participants can check the highlighted object. This task cue is not passed into perception. Ready says, "The glowing outline and arrow mark your target. Put it in the marked box." Start enables normal participant input and does not select a scripted wrong object or inject the expected answer into perception. Trial resets, condition differences, release behavior and questionnaire timing remain. The same HTML template now collects Trust / Perceived Control followed by six Raw TLX items after each condition, for 25 required items. After the third condition form, the participant answers four comparison questions in VR. Saving the final preference selection completes the Unity session. The participant answers five bilingual written questions separately using the local questionnaire launcher and the same participant number. The full record has five CSVs and 84 answers. Earlier 19-item, HDI and SoAS records remain separate by version. Earlier dated descriptions below are historical context.

### 每条件前纠正练习 / Correction practice before each condition（2026-11-19）

Experiment 按参与者已经冻结的 Latin Square 条件顺序执行，每个条件均为**英文操作说明 → 对应纠正练习 → 该条件五个正式任务 → 25 题问卷**，保存后进入下一条件说明与练习。三次练习分别紧邻各自条件，不再在全部 15 个正式任务前集中完成；Debug 不强制练习。

三个情景复用同一个独立练习目标 **`Car (1)`**，不占用正式 15 个目标；每次练习及重试前恢复玩具布局。说明会明确告知：机器人将演示把这辆车送往 **box 1**，参与者应将它纠正到标记的 **box 2**。Post-hoc 需等机器人完成后纠正，最终再说 yes 或按 Right；During (no feedback) 需在执行中按住扳机说纠正，机器人继续移动且不转向、不回答；During (feedback) 则由扳机暂停并转向参与者，收到纠正后继续。错过时机或执行失败可重试同一个练习，只有实际发生纠正、最终执行任务指向标记玩具和标记箱时才完成该情景；Post-hoc 还需完成结果确认。

练习的示范启动接口只接收实际演示玩具与初始目的箱，不接收正确目的箱。期望箱只用于参与者说明、视觉标记及练习完成核对，不作为 VLM 的答案或场景快捷定位。练习使用原有语音、指向、图像定位和纠正执行路径；正式任务仍由参与者指令及感知选择目标，不注入预设错误，也不要求必须纠正。正式条件的结束时机和反馈差异保持，没有新增放下后的纠正宽限。

练习不增加正式完成次数或条件轮次，不写入正式 commands CSV，不生成正式 `trial_uid`，也不触发条件问卷。练习事件使用 `practice_*` 标识，正式 trial 列留空，避免混入 15 个任务的指标。仅改变练习时点；正式每条件仍为五项，条件后各填一份 25 题，最后一份比较表。

练习对象和两个箱子由[练习配置](Assets/Resources/CorrectionPractice.json)提供。总介绍及各次练习说明保持简短：只说明目标、何时按住扳机说纠正，以及本情景是否有反馈或需要确认。

After registration, the live microphone check and general controls, Experiment follows the participant's frozen Latin Square order. Each condition runs its English operating instructions, its correction practice, its five formal tasks, and then its 25-item questionnaire. Saving the questionnaire leads to the next condition's instructions and practice; the three practices are no longer grouped before all formal tasks. Debug does not require them. Each practice resets the same independent `Car (1)` demonstration: the robot starts toward box 1 and the participant corrects it to the marked box 2. Post-hoc accepts corrections after completion and requires a final yes / Right confirmation. During without feedback accepts corrections while moving without turning or replying; During with feedback stops and turns when the trigger is pressed, then continues after the correction. Missed or failed attempts can retry the same task. Completion requires an actual correction and a final executed task to the marked toy and box, plus confirmation for Post-hoc. The demonstration API receives only the initial task, never the expected box; corrections use normal speech, pointing and image localization. Practices do not increment formal trial or run counts, write formal commands rows, create formal `trial_uid` values or trigger questionnaires. Their events use `practice_*` names with blank formal trial fields. Formal target selection, correction timing, feedback and completion rules remain unchanged; no post-placement grace period is added.

### 任务、输入与选择轨迹 / Task, input and selection trace（2026-11-17）

每次尝试有独立 `trial_uid`，将同一条试次 CSV、事件和 HTML 时间线对应起来；Debug reset 或重新开始 Trial 不与旧尝试合并。同一 Trial 内的纠正、放回和 follow-up 仍属于同次尝试。`task_instruction` 固定保存该次显示的任务原文；预期 `target_toy` / `destination_box` 与实际 `initial_*` / `final_*` 分开，便于区分首次自然误选和后来改正。

`user_inputs_json` 按发生顺序保存最终语音转写、键入或显式模拟输入，含原文、处理后的命令、来源、唯一输入 ID、时刻和处理状态。同一句话说两次是两次输入；同一输入的处理结果更新不重复增加原话。原文是识别器返回的最终文本，不是录音逐字人工校对稿。被忽略的输入仍带原因，例如未按说话键、无唤醒词、面板期间、机器人忙或 Post-hoc 工作期间不接受纠正。早期 partial-stop 和纯手势另记为 `input_signal`，系统纠正详情和模型解释不充当用户话语。

`selection_history_json` 按顺序保留选择、纠正意图、错物放回和执行状态，并与相关输入 ID、模型 / 指向上下文关联。`final_source_*` / `final_destination_*` 来自最后有实际任务执行证据的目标快照；仅仅准备 follow-up、把错物放回或启动失败不会改成“已执行新目标”。`final_selection_status` 说明该目标的状态，不能替代抓取、释放、Trial 完成或 `placement_verified`。对象抓起后换父节点不改变日志中的原场景身份；已经观察到的来源 / 目的地销毁时，终止记录保留其身份并更新失败状态。首次名称与正确性也在首次执行时冻结。旧 `moved` 摘要仅完成试次填写，未完成尝试的实际选择读取 `final_*` 和轨迹。

同一离线 `ExperimentData/Analysis/condition_dashboard.html` 的任务详情显示任务、输入原文 / 处理状态和选择轨迹；新 CSV 中明确的 `[]` 表示没有记录到输入 / 选择，旧日志缺少追溯字段则标为不可用或有限历史证据。报告按 `trial_uid` 关联新尝试；旧数据只在 UTC 窗口足以区分尝试时显示可恢复事件，不重构未记录的话语或实际执行。任务保存后更新报告，浏览器刷新查看；CSV 始终为数据依据。

这些记录可用于比较误选与话语描述、输入时机、指向、模型定位、用户确认及纠正的关系。历史记录中的候选估计仍按原事件读取；当前已移除场景枚举估计。它们不会直接给出因果结论；缺失标签、未执行意图与自然错误不能互相替代。新字段、事件及验证范围见[日志字段说明](实验日志字段中文说明.md)与[任务追溯记录](修改记录/2026-11-17_TaskTrace/README.md)。

Each new attempt has its own `trial_uid`, task instruction, ordered final input records and selection history in the commands CSV and the same offline report. Raw final transcription is kept separately from the processed command; synthetic partial-stop signals, gestures, model explanations and correction diagnostics are not presented as words spoken by the participant. The last actual task selection is distinct from intended follow-ups, returning a wrong object, grasp success and placement verification. Reset attempts stay separate. Missing legacy evidence remains unavailable rather than being inferred from expected answers. These observations support analysis of associations with errors; they do not establish causation.

**当前无反馈条件（2026-11-18）：** During (no feedback) 从第一条指令到试次结束都保持静默：不问 “which one”、不要求确认、不巡游展示候选，也不因纠正而暂停或转向参与者。语言指令和描述性答复须从本次截图取得可用视觉定位，圈外有效命中也可执行。来源没有有效物理命中时，VLM 可在本次截图中补找最相近的来源。仍无法确认有效命中时，记录失败原因。其它条件保留必要提问和反馈，但也不再生成或巡游确认候选。`get` / `Can you get…` 仍作为搬运动作和新任务识别，否定动作不触发搬运。11 月 11 日的估计执行与两侧墙外移 0.7 m 是[历史修改记录](修改记录/2026-11-11_NoFeedbackGetAndWalls/修改说明.md)，其中估计执行已被[本轮删除](修改记录/2026-11-18_RemoveSelectionShortcuts/README.md)取代。

**Current no-feedback behavior (2026-11-18):** During (no feedback) stays silent throughout each trial: no clarification questions, confirmations, candidate tours, or stopping / turning to hear a correction. Transfer commands and descriptive replies require usable model grounding in the image captured for that input. Valid hits outside the pointing ring can execute. If the source produces no usable physical hit, the VLM can look for a close match in that image, and the system logs a failure if it still cannot validate a hit. Other conditions retain necessary questions and feedback, without candidate generation or tours. The scene-estimate behavior in the November 11 record is historical and has been removed. A numbered-box description must now be located in the image; its number alone does not resolve a scene object. See the [removal record](修改记录/2026-11-18_RemoveSelectionShortcuts/README.md).

**当前项目问卷流程（2026-11-19）：** Experiment 在 A = Post-hoc、B = During (no feedback)、C = During (feedback) 各条件的对应练习和五个正式任务之后，在原本机 HTML 页面填写同一份 25 题，依次为 Trust、Control、NASA-TLX 三个分区；三组分别计分，TLX 采用 Raw TLX 六维均值。Debug 不强制练习或问卷。三个条件后问卷保存后，在 VR 面板回答四道单选。前三道已答时，选择第四道 “Which interaction method would you prefer to use in a real-world situation?” 并保存成功后，Unity 显示 Experiment complete。运行 `Start-StudyQuestionnaire.cmd` 后，在独立网页输入同一参与者编号；若有多次符合条件的会话，从列表选择本次会话。五道中英双语开放题均为必答，每题最多 4,000 字符。这份网页问卷可在 Unity 关闭后填写并保存。每条件后的 25 题在 Unity 运行期间填写。每份完整问卷即时独立保存至 `ExperimentData/Experiment/Questionnaires/`（构建版根目录为 `Application.persistentDataPath`，受 `logFolder` 配置影响），元数据固定。结构版本 2 仍为 26 列，TLX 原始分和六维均值复用现有字段；`condition_id` A/B/C 不等于体验位置 `condition_position`。题目、文献来源及验证步骤见[问卷说明](实验后问卷_项目定制.md)，CSV 字段见[日志说明](实验日志字段中文说明.md)。

**Current questionnaire flow (2026-11-19):** After each condition's practice and five formal tasks, Experiment uses the same 25 required items in the existing local HTML: 14 contextualized Trust items rated 0–100% in 10% steps, five Perceived Control items rated 1–7, and six NASA-TLX items rated 0–100 in steps of 5. T9, T11 and T14 score as 100 minus the raw answer; PC3 scores as 8 minus the raw answer. Performance is anchored Perfect = 0 and Failure = 100 and is not reversed. Trust, Control and the unweighted six-item Raw TLX mean remain separate, with no combined score or pairwise-weighted TLX. Every item must be answered and successfully saved before continuing. Debug keeps its existing flow. After the 15th formal task and the third condition form, the participant answers four multiple-choice comparison questions in VR. Once the first three are answered, selecting an answer to the fourth question (“Which interaction method would you prefer to use in a real-world situation?”) saves the VR comparison and shows Experiment complete. Run `Start-StudyQuestionnaire.cmd` to open the separate questionnaire, enter the same participant number, and select the correct session if several appear. The five bilingual written questions are required and each answer can be up to 4,000 characters. The written questionnaire works after Unity closes. Keep Unity running during each condition’s 25-item questionnaire. The full record has five CSVs and 84 answers. CSV schema 2 retains its 26 columns; all six TLX raw ratings and the Raw TLX mean are preserved. Earlier 19-item, HDI and SoAS forms remain separate by version, with no invented missing TLX data. Trust / Control wording remains identified as contextualized. See the [questionnaire, source references and test steps](实验后问卷_项目定制.md) and [CSV field guide](实验日志字段中文说明.md).

**2026-11-09 历史流程更新：** Play 后首先显示 **Debug / Experiment** 两个选项。Debug 保留条件选择菜单、语音状态面板和 VLM 识图调试层；VLM 截图预览固定在房间左侧墙面。Experiment 先显示实验总介绍，再逐页介绍全部条件的操作方法，随后自动按 `Condition Order` 执行，不出现条件选择菜单。每组完成后自动切换到下一条件的操作说明，按 Start 继续；`breakSeconds` 作为此页 Start 的最短等待时间。任务中隐藏进度 / 状态文字，保留 End experiment / Right 结果按钮与无人机的 `DroneDialogUI` 对话气泡。单次任务完成后仍显示不带次数的 Continue 页面，全部条件结束后显示 Experiment complete。所有运行时 UI 使用英文。项目定制的条件后问卷见 [实验后问卷_项目定制.md](实验后问卷_项目定制.md)，流程修改见 [顺序引导流程记录](修改记录/2026-11-09_Experiment顺序引导流程.md)。

**Historical flow update (2026-11-09):** Play starts with **Debug / Experiment**. Debug keeps free condition selection and voice/VLM diagnostics; the screenshot preview stays on the left wall. Experiment presents an overview and every condition's instructions before the trials, then follows a snapshot of `Condition Order` automatically without a condition menu. At each transition it selects the next condition and repeats its instructions; Start waits at least `breakSeconds`. Trial status text stays hidden while End experiment, result confirmation and the drone dialogue remain available. Individual trials use Continue; the full sequence ends on Experiment complete. Runtime UI is English. See the [flow change record](修改记录/2026-11-09_Experiment顺序引导流程.md) and [project questionnaire](实验后问卷_项目定制.md).

> **2026-11-04 起的默认实验：三个纠正条件**（详见 [2026-11-04 修改记录](修改记录/修改记录_2026-11-04.md)）。研究问题：纠正的时机和助手的反馈方式如何影响用户纠正助手错误时的控制感、效率和偏好。三个条件都用 **语音 + 手势**：
> - **事后纠正**（Post-hoc，菜单名 Correct afterwards）：无人机工作时不听（按扳机无效）；完成后问 "Done! Is it right?"，参与者说 yes / 按 Right √ 确认，或按住扳机说要改什么，无人机重新执行（错的玩具先放回原处）。
> - **过程中纠正、无反馈**（During, no feedback，Correct on the way）：整个试次不提问、不巡游确认候选；初始指令有可执行目标时直接尽力选择并执行。工作时按住扳机说纠正，无人机不停、不转向、不回答，途中直接改目标。
> - **过程中纠正、有反馈**（During, feedback，Stop and correct）：按下扳机无人机立刻停下并转向参与者，松开并识别出话后说 "OK, box 5!"，按新目标继续。
>
> 纠正可以说号码（"no, box five"）、指着说（"there"、"this one"），或逐步补充描述（"the brown bear" → "the one in the middle"）。大圈策略保留前几轮描述，来源纠正的 VLM 每次只给一个主点；模型辅助点字段、提示要求和 2/3 投票均已删除。原主点一旦有效命中可搬玩具并通过本句拒绝检查即可采用；MISS / 地面命中先作下述有限局部微调，微调失败才同图向 VLM 请求新主点，仍最多两问（初次加重试一次）。每次合法主点都实际射线检查并保留 HIT / MISS，失败也保留诊断。当前这句 no / another 的拒绝规则保持，程序不按类别、材质颜色或方向枚举替代玩具，也不使用预设任务答案替代感知。箱号只作为视觉描述；同时改变来源和目的箱时，对同一张图先定位箱子、再定位玩具，全部通过后一次应用，任一步失败保留原任务。晚到纠正仍按原时机处理；三个条件都关闭凝视停下和举掌停下。此前删除范围见[删除记录](修改记录/2026-11-18_RemoveSelectionShortcuts/README.md)。

来源主点只有 MISS 或命中房间 `Floor` / 地面 `Plane` 时，才用同图冻结视角在主点附近 **4px / 8px 两圈、最多 16 根普通细射线**重新发射，采用首个实际命中的可搬玩具；px 指实际截图像素。原主点已命中有效玩具时不微调换物体。微调不读取预设答案、不按标签或类别枚举对象，不投票、不用 SphereCast，失败后才同图重问 VLM。日志保留原始 raw 主点、adjusted 微调点、偏移和实际目标，微调命中不作为原生模型命中；Debug 只显示最终一个落点，并列显示 raw / adjusted 文字，失败诊断保留。地面也不能作为编号箱的有效目的地，需同图重定位。箱内底板仍归属正确箱子并正常执行；可搬 `Airplane` 玩具不按地面 `Plane` 识别。

The VLM returns one primary point per source correction, with no auxiliary points or 2-of-3 vote. A valid raw hit is adopted subject to the current utterance's rejection. Only a MISS or room Floor / ground Plane hit triggers local adjustment: ordinary thin rays at 4px and 8px around the raw point, using the same frozen image view, at most 16 rays and the first actual pickable hit. These are screenshot pixels, not normalized coordinate units. There is no label/category object enumeration, voting, SphereCast or predefined-answer input. If local adjustment fails, the VLM is asked again on the same image, still at most two model questions including the first. Logs retain raw / adjusted points, pixel offset and actual target; an adjusted hit is not recorded as a native model hit. Debug shows one final point with raw / adjusted text, retaining failure diagnostics. Ground is invalid for a numbered-box destination; a box bottom board remains valid, and a movable Airplane is not ground Plane. The three conditions' correction timing remains unchanged.
>
> 麦克风：头显摘下一段时间再戴上后，经 Link 的头显麦克风可能只传静音（11-04 日志），快速摘戴一次即恢复。戴上头显后会自动重开麦克风；按扳机却没声音时，左侧 Menu 面板会提示参与者摘戴一次，日志记 `microphone_silent` / `microphone_reopened` / `microphone_ok`。条件顺序在 `UserStudy.conditionOrder` 手动设置（留空 = 按被试编号轮换 6 种顺序），每个条件 5 个 trial，条件之间有休息面板（`breakSeconds`）。每个 trial 可在 Post Hoc / During No Feedback / During With Feedback Tasks 中设置可选的计划错误（Wrong Toy / Wrong Box）。下面描述的 Voice / Gesture / Voice + Gesture 三个输入条件**代码全部保留**，只是默认不在菜单上，加回 Condition Order 即可恢复。
>
> **Since 2026-11-04 the default study has three correction conditions**, all with voice and pointing: post-hoc (not heard while working; checked and redone afterwards), during without feedback (silent throughout the trial, including initial source selection; no clarification or candidate tour; corrections heard without stopping or turning) and during with feedback (the trigger stops it, it turns to the user, carries on toward the corrected target when let go). Order: `UserStudy.conditionOrder`; Experiment switches automatically to the next instruction page, with a minimum rest set by `breakSeconds`; Debug uses a break panel. Planned errors per trial are optional. The input conditions below remain available when added to the order.

`VoiceManager.commandInput` 默认为 **Ask At Start**：进入 Play 后由 `UserStudy` 接管，在参与者面前显示 Debug / Experiment 选择面板，触碰按钮或按 1 / 2。Debug 进入条件菜单，可自由选择、继续或重做某一条件，最多显示四项；Change mode 返回入口。Experiment 先登记参与者并完成真实麦克风校验，再显示总操作说明，随后按冻结的三条件顺序逐个执行：本条件说明、对应纠正练习、五个正式任务、25 题问卷；问卷保存后进入下一条件说明与练习。按钮支持指尖、手柄前端、面板射线、鼠标和对应键盘按键。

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

`VoiceManager.commandInput` defaults to **Ask At Start**. Play begins with Debug / Experiment. Debug offers free condition selection with diagnostics. Experiment presents an overview and all condition instructions, starts the first configured condition and switches to the next condition's operating instructions automatically. Its trial status stays hidden while End experiment, result confirmation and the drone dialogue remain visible. The default order is post-hoc correction, correction while working without feedback, then stop and correct; older input conditions can be added to `conditionOrder`. Each condition has `commandsPerCondition` (5) trials. Individual trials advance with Continue; all conditions end on Experiment complete. End experiment requires confirmation and retains completed logs; choosing Experiment again starts a fresh sequence. Event and command logs go to the project root in the Editor and `Application.persistentDataPath` in a build, with a second CSV copy using Chinese headers. Keys: 1 / 2 at startup, 1 / 2 / 3 / 4 for Debug conditions, F6 / F7 for panel buttons, F9 twice to exit. Hold a controller trigger or F8 while speaking. With **Point With Ray Only** and the selection region active, a green ring projected onto the floor replaces the visible ray and draws in front of toys. The model prioritizes matches inside the ring and can choose a valid target elsewhere in the view. See the [flow change record](修改记录/2026-11-09_Experiment顺序引导流程.md), [Chinese log field guide](实验日志字段中文说明.md) and [VLM strategy note](识图策略_VLM.md).

VLM 调试截图面板使用场景锚点 `Vision Panel Anchor`：当前位于 KidsRoom 左内墙前约 13 cm（世界坐标 `(-4.38, 2.9, -1.86)`，朝向房间），头显和桌面模拟器都固定在此处。/ The VLM diagnostic preview is pinned to `Vision Panel Anchor`, about 13 cm inside the KidsRoom left wall at world position `(-4.38, 2.9, -1.86)`, facing into the room, in both headset and desktop modes.

## 手势指令：只用指向 / Gesture Commands: Pointing Only

旧的 Gesture-only 输入条件仍保留，默认实验使用语音加指向的三个纠正条件。纯指向模式可依次指玩具和箱子执行；这不属于语言答复缓存。手指追踪、指向稳定性、面板指针以及按配置触发的掌心停止继续使用。

**拇指上 / 下不再是命令。** 已删除识别姿势、事件订阅、yes / no / continue / cancel 映射以及 F4 / F5 键盘仿真。键盘模拟只保留 F2 指向、F1 举掌；手柄扳机 / F8 说话、语音与面板的确认和取消不受影响。

语音 + 指向时，松开扳机当刻拍下本句有效指向圈和视野，转写完成后用该图定位来源。绿圈沿地板投影，在参与者视野和截图中叠绘于玩具前方。初始指令和纠正都优先搜索圈内，圈外命中可搬玩具也可执行。当前绿圈为**固定世界半径 0.5 m、直径 1 m**，由 `UserStudy.selectionRegionRadiusMeters` 调节，下限 **0.015 m**；不随眼睛或手指到落点的距离变化，初始指令、纠正及松手截图使用相同实际半径。线宽固定 **4 cm**，地板高度为 **0.03 m**；仍要求射线向下投影，且落点在射线起点 **10 m** 内，否则不显示圈。旧 `selectionRegionHalfAngleDegrees` 字段隐藏保留，仅兼容旧场景序列化，不再控制大小。没有可用的松手截图时，在开始搜索时现场截图。

日志 `selection_region_radius_m` 表示实际半径；`selection_region_half_angle_deg` 保留原列名，改为捕获 / 松手时按 `atan2(半径, 眼到圈心的三维距离)` 换算的等效半角（度），不参与尺寸控制。旧固定半角模式的角度和圈内同类数量结论不能直接与当前固定半径模式混同比较，详见[日志字段说明](实验日志字段中文说明.md)。

若松手图中无法定位所说的箱子，使用配对的当前视野补找箱子。来源仍在松手图中定位，每端的坐标用输出该坐标的相机图像解析。语音完成验收 yes、明确 continue、stop、cancel 仍按其控制含义处理。

Gesture-only mode still permits live pointing to choose a toy and then a box. For hold-to-talk commands and replies, the frame captured on trigger release supplies the source view and any visible pointing ring. The ring draws in front of toys in both the participant view and the model image. Its fixed world radius defaults to 0.5 m (1 m diameter), configured by `UserStudy.selectionRegionRadiusMeters` with a 0.015 m minimum. Initial commands, corrections and release captures use the same physical radius, independent of eye or fingertip distance; the line stays 4 cm wide on the configured 0.03 m floor plane, within the existing 10 m projection reach. The hidden legacy half-angle field only preserves scene compatibility. The logged half-angle is now `atan2(radius, captured eye-to-centre distance)` in degrees; the radius column records physical size. Earlier 15° layout counts and angle-based logs do not directly describe this fixed-radius mode. The ring indicates where to search first. A valid hit outside the ring can execute on an initial command or a correction. A paired current view can locate a requested box missing from the release view. Coordinates are resolved against the camera for each image. Without a usable release capture, the search captures a current frame. Confirmation of a completed result and explicit continue / stop / cancel commands remain control actions.

以下为 **2026-10-27 历史验证**，其中候选巡游、拇指取消、固定旧实体或旧截图的结论不代表当前已删除功能仍可用，也不替代本轮验证：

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
| ★ Point With Ray Only（Strategies） | 开 | 语音 + 手势时用手指表达指向。启用指向选区后，隐藏射线并在真实落点画绿圈。VLM 优先搜索圈内匹配的玩具，圈外有效命中也可执行。 |
| Pointing Selection Region | 开，固定世界半径 0.5 m / 直径 1 m，圈线宽 4 cm | `UserStudy.usePointingSelectionRegion`、`selectionRegionRadiusMeters`（下限 0.015 m）、`selectionFloorHeight`；需同时启用 Point With Ray Only 与 Hand And Ray In View。绿圈以射线与地板平面的交点为中心，叠绘于玩具前方，大小不随眼睛或手指距离变化。初始、纠正和松手截图共用实际半径。KidsRoom 地板高度为 0.03 m；无向下交点或交点超过射线起点 10 m 时不显示圈或射线。旧半角字段隐藏保留，仅作序列化兼容 |
| Hide Trial Status Text | 开（代码默认） | Experiment 任务期间清空 HUD 标题 / 状态文字，保留 End experiment 和结果确认按钮；Debug 显示状态文字 |
| ★ Hand And Ray In View（Strategies） | 开 | 语音 + 手势时，发给视觉模型的截图里显示手；选区开启时截图也显示落点绿圈、不显示射线。每条有效输入开始搜索时现场截图；关 = 截图只有房间 |
| Ray End In Words（Strategies） | 开 | 另外用文字告诉模型射线末端在图中的坐标 |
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
| Hold Seconds | 0.4 s | 举掌要保持多久；拇指命令已删除 |
| Simulate With Keys | 开 | 键盘模拟：F1 举掌、F2 指向；F4 / F5 已删除 |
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
| Vision Backend | Ollama | `Assets/Scenes/1.unity` 保存值；代码新组件默认是 Gemini |
| Ollama Server / Model | `http://100.95.127.29:11434` / `qwen3.5:9b-q8_0` | `1.unity` 当前配置；Study UI Settings 可切换 |
| Gemini Model / Fallback Models | `gemma-4-26b-a4b-it` / 空 | `1.unity` 保存的备选配置；选 Ollama 时不使用 |
| Gemini Thinking Level | low | low 最快 |
| Gemini Timeout Seconds | 25 | 请求超时（秒） |
| Refine Points With Short Questions | 开 | 在本次图像上追加目的地位置短问。有效的来源命中直接保留，编号箱也通过图像定位。 |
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
