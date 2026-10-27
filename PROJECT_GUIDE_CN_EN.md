# Unity VR/MR 语音视觉交互项目说明

## 语音识别：本地 Whisper / Speech Recognition: Local Whisper

`VoiceManager.speechEngine` 默认为 **Whisper**（可切回 Wit.ai）。`WhisperSpeechInput` 录麦克风、在约 1 秒停顿处切句，发给本地服务 `WhisperServer/whisper_server.py`（faster-whisper，CPU int8）；转写结果照常经过唤醒词、澄清和命令流程。进入 Play 时若服务未运行会自动启动（日志在 `WhisperServer/server.log`），退出 Unity 时自动关闭；也可用 `Tools/Voice/Stop Whisper Server`、`start_whisper_server.bat`。

`VoiceManager.speechEngine` defaults to **Whisper** (Wit.ai remains selectable). `WhisperSpeechInput` records the microphone, cuts utterances at ~1 s pauses and sends them to the local server; results go through the same wake-word, clarification and command flow. The server starts with Play mode and stops when the Editor quits.

| 模型 / Model (int8, CPU) | 每句耗时 / per sentence | 内存 / RAM | 说明 / Note |
| --- | --- | --- | --- |
| `small.en`（默认 / default） | ~1.5 s | ~0.4 GB | 合成语音测试中关键词 0 错 / 0 key-word errors on synthetic tests |
| `medium.en` | ~3.9 s | ~0.9 GB | 真人识别不够准时再换 / switch if real speech needs it |
| `large-v3-turbo` | ~4.7 s | ~0.9 GB | 在本机 CPU 上太慢 / too slow on this CPU |

`vocabularyPrompt`（Leon、颜色、玩具名、box number …）显著减少唤醒词和物体名的误识别。`microphoneName` 留空时：在 Quest（Link / Air Link）中自动使用头显麦克风 "Headset Microphone (Oculus Virtual Audio Device)"（`headsetMicrophone`），在 XR Simulator 或平面窗口中用 Windows 默认麦克风；填写后按名称匹配。Windows 默认录音设备通常是笔记本麦克风，Link 不会改它，戴头显说话时离笔记本太远听不到。语音面板状态行显示当前麦克风和音量条（达到识别阈值时半满），说话时音量条不动就是麦克风选错了。依赖：Python 3.14 + `faster-whisper`（已安装）。

## 视觉模型：Gemini / Vision Model: Gemini

`SceneVision.visionBackend` 默认为 **Gemini**（`geminiModel = gemini-3.8-flash`，`geminiThinkingLevel = low`），可切回本地 **Ollama**（`qwen3.5:4b`）。所有请求经 `SceneVisionModel.cs` 的 `AskModel`：主决策、精确定位、候选列表共用。API key 在 <https://aistudio.google.com/apikey> 创建，保存到 `UserSettings/GeminiApiKey.txt`（已被 git 忽略，改完无需重启），或设环境变量 `GEMINI_API_KEY`。精确定位和候选使用 Gemini 原生坐标（点 `[y, x]`，框 `[ymin, xmin, ymax, xmax]`，0–1000）。遇到 429 限流会按服务器给的等待时间自动重试一次；免费层的内容会被 Google 用于改进产品，正式实验前请对照伦理审批，必要时在 AI Studio 开通计费（付费层不用于训练、限额更高）。

`SceneVision.visionBackend` defaults to **Gemini** (`gemini-3.8-flash`, thinking `low`); **Ollama** (`qwen3.5:4b`) stays selectable. Create a key at AI Studio and save it in `UserSettings/GeminiApiKey.txt` (git-ignored) or `GEMINI_API_KEY`. Location questions use Gemini's native `[y, x]` points and `[ymin, xmin, ymax, xmax]` boxes. A 429 is retried once after the server's retry delay. Free-tier content may be used by Google to improve its products; check this against the study's ethics approval, or enable billing.

## 无人机的提问与纠正 / Drone Questions and Corrections

- **无人机显示 / Drone display**：`DroneDialogUI`（运行时自动加到无人机上）在无人机侧面显示对话气泡，在 UI 层上，不进 VLM 截图也不挡射线，按距离保持固定视角大小。任务进行中不显示文字，避免"读字"被当成凝视。
- **候选巡游 / Candidate tour**：目标不明确时，`SceneVisionShowing.cs` 让模型列出最多 `maxCandidates`（3）个候选包围框，每个框 9 条射线投票确定物体（或盒子），无人机按可能性依次飞到候选上方、放下爪子指着它、转向用户，问 "Is it this one?"。回答 yes / 序号（"number two"）→ 选定并直接执行（复用模型已给出的另一目标，只做一次精确定位）；no / next → 下一个；描述 → 模型带着整段对话重新判断；cancel → 取消。全部否定后改为文字提问。
- **凝视纠正 / Gaze correction**：飞向物体途中（`FlyToSource`、`LowerClaw`），用户头部朝向对准无人机连续 `gazeDwellSeconds`（2 s）即停下、收爪、转向用户，问 "Is this the one you want?"（Quest 3 无眼动追踪，用头部朝向）。下达指令后须先移开视线 0.5 s 才开始计时；看无人机下方的物体不算看无人机；`showGazeMeter` 控制 "Stop?" 进度条。回答 yes / continue → 继续；no 或描述 → 静默取消并按对话重新判断（被否定的物体不再被选）；等待期间不计超时。

## 用户实验 / User Study

`VoiceManager.commandInput` 默认为 **Ask At Start**：进入 Play 后由 `UserStudy`（在 VoiceManager 物体上）接管。参与者面前（约 0.5 m，略低于眼睛）出现主菜单，三个条件：**Voice**（只用语音）、**Gesture**（只用手势指向）、**Voice + Gesture**（两者一起）。按钮用指尖触碰（没有手部追踪时用手柄前端），平面窗口中用鼠标点击，实验员可按 1 / 2 / 3。菜单显示每个条件的进度，以及按被试编号轮换的建议顺序（6 种顺序依次分给 P01、P02、…）。

- 每个条件 `commandsPerCondition`（5）次命令。开始前先看说明：Voice 是一张说明卡；两个手势条件是互动教程（摆出指向手势 → 指一个玩具 → 指一个箱子，每一步检测到做对了才进入下一步，练习时无人机不动，可跳过）。按 Start 开始。
- 无人机报告 "Task completed" 才算完成一次：弹出 "Command n of 5 done √" 和 Continue，按了才开始下一次；第 5 次后回主菜单。失败、取消、被拒绝不计数，继续当前这一次。面板显示期间说的命令不执行（显示 "Not now"）。
- 左下方一直有 **Menu** 按钮（触碰后需再确认一次）回主菜单；已完成的次数保留，再进入时从下一次继续，已做完的条件再进入则从头开始。
- 条件从第 1 次开始时，所有玩具复位到 Play 开始时的位置（`resetToysForEachCondition`）。
- 可选：`voiceTasks` / `gestureTasks` / `voiceAndGestureTasks` 每一项对应一次命令：`instruction` 是显示给参与者的指令（如 "Put the pink bear into box 2"），`toy` / `box` 从场景里拖入"应该选的"玩具和箱子。填了 toy / box 后，每次用指向选错就记一次 `pointing_error`，完成时记录搬的是否正确。都留空则由参与者自选。
- **指向显示**（`UserStudy` 的 Pointing 设置）：`showPointingRay` 关闭后不显示指尖射线，判定范围自动放宽到 `SceneVision.guessToleranceDegrees`（15°），取离手指方向最近的玩具或箱子，所以指得不准也能猜到，但也可能猜错，猜错可以纠正；`showPointingTarget` 关闭后，选中前不显示 "?" / "↓" 和进度条，只有选中后才显示 "√"，由无人机说出它选了什么。教程和提示文字会跟着设置变化。
- 日志在项目根目录 `StudyLogs/`（已加入 .gitignore，UTF-8 带 BOM，Excel 可直接打开）：`<被试>_<时间>_events.csv` 每个事件一行（命令、提问、指向及偏离角度、`pointing_error`、`pointing_changed`、`rejected`、`stopped` 及原因、`busy`、`push_to_talk`、任务开始/完成/失败、退出等，带相对本次命令开始的秒数）；`<被试>_<时间>_commands.csv` 每次命令一行：用时、结果 completed / abandoned、inputs（语音或手势命令次数）、pointings（指向选择次数）、pointing_errors（选的不是应该选的）、mean_pointing_offset_deg（指向平均偏离角度，0 = 射线穿过目标）、changes（改选或说 no 的次数）、clarifications、failures、cancels、stops、instruction、meant、moved（实际搬的玩具 -> 箱子）、toy_correct、box_correct。
- 实验员按键：1 / 2 / 3 选条件，F6 / F7 是面板上的第一 / 第二个按钮，F9 按两次回主菜单，F8 = 右手扳机（开启语音命令）。被试编号在 Inspector 的 `UserStudy.participantId` 修改。

**停下与纠正 / Stopping and correcting**：任务进行中，说 "stop"（也认 "wait"、"hold on"、"停"、"停下"，不需要 "Leon"）、掌心朝无人机举手、或凝视 2 s，无人机都会停下问 "What's wrong?"（"You said stop / You raised your hand / You looked at me, so I stopped."）。之后可以说 continue、竖拇指，或指向另一个玩具或箱子来改任务。无人机还在思考（等视觉模型）时说 "stop" = 取消这条命令；它提问时说 "stop" = 取消。Whisper 转写需要 1–3 s，所以说 stop 比举手和凝视稍慢。

**右手扳机开启语音命令 / Push to talk**：除了说 "Leon"，按一下右手扳机（键盘 F8）后手柄短震，接下来 `triggerListenSeconds`（8 s）内开始说的话（按住扳机时一直有效）直接当作命令，不需要 "Leon"。语音面板显示 "Speak now (no need to say Leon)"。扳机需要右手拿着手柄；手部追踪模式下要用手柄 + 手同时追踪。

`VoiceManager.commandInput` defaults to **Ask At Start**: `UserStudy` (on the VoiceManager object) shows a menu with three conditions (Voice, Gesture with pointing only, Voice + Gesture), pressed by fingertip (or a controller's tip), mouse, or keys 1 / 2 / 3, with each condition's progress and a counterbalanced order suggested per participant. Each condition has `commandsPerCondition` (5) commands; voice starts with an instruction card, the gesture conditions with a hands-on tutorial (point, choose a toy, choose a box; nothing moves). A command counts when the drone reports "Task completed"; "Command n of 5 done" then waits for Continue. The Menu button (confirmed once) leads back at any time and keeps finished commands. A condition started afresh puts every toy back where it was at Play start. Optional per-command instructions: `voiceTasks` / `gestureTasks` / `voiceAndGestureTasks`. Logs: `StudyLogs/*_events.csv` and `*_commands.csv`. Experimenter keys: 1 / 2 / 3, F6 / F7, F9 twice. Each task can name the toy and box meant (dragged in); pointing choices are then checked (`pointing_error`), and the commands log has pointings, pointing errors, mean pointing offset, changes, what was moved and whether it was right. `showPointingRay` off hides the beam and widens the guess to the nearest target within 15° (`guessToleranceDegrees`); `showPointingTarget` off hides the ? / ↓ tags before a choice. Saying "stop" (no name needed) stops a running task like a raised palm or a stare, or drops a command still being worked out; the right trigger (F8) opens a spoken command without "Leon" for 8 s.

## 手势指令：只用指向 / Gesture Commands: Pointing Only

手势条件不开麦克风、不启动 Whisper；`HandGestureInput`（运行时加到 VoiceManager 上）读取手部追踪 Building Block 的 `OVRHand` + `OVRSkeleton`，`SceneVisionGestures.cs` 走与语音相同的任务入口（`TryStartRobotTask` → `DroneMove`），执行、完成反馈和凝视纠正都不变。目标直接由手指射线确定，不向 VLM 发截图。滑动手势已删除。

| 步骤 | 手势 | 无人机 |
| --- | --- | --- |
| 提问 | 不需要手势：空闲时无人机自己转向用户 | "Which one do you want?" |
| 选玩具 | 食指伸直、其余三指弯曲；射线从指尖沿食指射出。玩具上方出现 "?" 和进度条，手指保持不动 `pointDwellSeconds`（1 s）填满即选中，变成 "√" | "Where should I put the duck?" |
| 选箱子 | 指向箱子，出现 "↓" 和进度条，填满即开始任务 | 立即执行，之后与语音任务相同 |
| 改选 | 选箱子前指向另一个玩具 = 换玩具；倒大拇指 = 取消重来 | |
| 回答 / 停下 | 竖大拇指 = continue / yes；倒大拇指 = cancel / no。任务中凝视 2 s 或掌心朝无人机举手（`palmStopsTask`）会停下，然后指向另一个玩具或箱子 = 改任务 | 与说出这些词相同 |

- 射线：只要手在指向，就显示从指尖沿食指的光束，指到可选目标时变黄。`pointingRay` 默认 `IndexFinger`（`EyeThroughFingertip` 更跟随视线，不建议使用）。容差：玩具 `pointToleranceDegrees`（5°），箱子 `boxSnapDegrees`（10°）。
- 防误选：提问后 0.5 s 才开始计时；选中玩具后手指仍停在它上面时，不会选中它旁边或后面的箱子；被拒绝的箱子要等手指移开才能再选；手快速移动时不计时；练习完成后要等手放下，才开始下一轮练习；无人机停下等纠正时，指向一律改任务（不当作回答）；无人机还在思考时不接受指向选择。
- 不显示射线时：取离手指方向最近（`guessToleranceDegrees`，15°）的目标，日志里记 "nearest, N deg off"；射线穿过目标时记 "hit"。选错的玩具在选箱子前改指即可，语音模式下也可以说 "no"；箱子选错时，说 stop、举手或凝视，然后指向正确的箱子。
- 无手部追踪时（如 XR Simulator）用键盘测试（`simulateWithKeys`）：F2（按住）指向，射线沿已追踪手的食指，否则从手柄发出，平面 Game 视图中跟随鼠标，最后才用头部朝向；F1 举掌、F4 竖拇指、F5 倒拇指。面板按钮也可以用手柄前端触碰。自动测试可设 `HandGestureInput.ScriptedPointing`。
- 编辑器里经 Link 看不到手时，确认头显已开启手部追踪，并在 Meta Quest Link 电脑端 设置 → Beta 中打开 Developer Runtime Features。

**语音 + 手势**：两种方式都可以用，也可以组合：
- 说话时手指停留（≥ 0.3 s）的玩具或箱子，代替话里的 "this / it" 和 "here / there"（例如 "Leon, put this there"、"Leon, put this into box 3"、"Leon, put the bear there"）。玩具和箱子都指了就不调用 VLM，直接执行；只指了一样就把它固定，另一样交给 VLM。话里说了具体名字（没有 this / there）时不采用手指，以免手随意停在别处造成误操作。
- 用指向选中玩具后，无人机问 "Where should I put…? or tell me"，这时直接说 "box 2" 即可，不需要 "Leon"。
- 无人机用语言提问（包括候选巡游）时，指向一个玩具或箱子并保持 1 s，即作为回答。
- 说话期间手指的选择会暂停（最多 8 s），等话说完，再按话的意思处理。
- 用指向选中玩具后说 "no"（或 "not that one"）= 放弃这个玩具，无人机重新问 "Which one?"。

Gesture conditions open no microphone. Pointing only: when free, the drone asks "Which one do you want?"; point at a toy and hold still until the bar over it fills (`pointDwellSeconds`, 1 s), then point at a box the same way to start the task; pointing at another toy first changes the choice; thumbs up / down answer questions. The beam runs from the fingertip along the index finger whenever a hand points. Guards: the dwell starts 0.5 s after a question; no box is chosen while the finger still rests on the chosen toy; a refused box needs the finger to leave it first. Without tracked hands, F2 points from a tracked hand's index finger, else a controller, else the mouse, else the head. With voice as well, what the finger rests on while speaking stands for "this / it" and "here / there" (both shown: no VLM call); pointing also answers the drone's spoken questions, and after a toy is chosen by pointing, "box 2" without "Leon" answers "Where should I put it?".

- 已验证（2026-10-27，XR Simulator，用脚本模拟指向和语音输入）：三个条件的菜单、教程、计数与 Continue、Menu 退出后继续、玩具复位、面板期间拒绝命令、手势选玩具和箱子并执行、倒拇指取消、"put this there" 直接执行、"put this into box 6"（固定玩具，VLM 找箱子）、用指向回答候选巡游、指向后用语音回答箱子、被拒绝的箱子不重复尝试、两个日志文件。之后又验证：不显示射线时偏 9° 仍猜中最近的玩具并记 pointing_error、改指后记 pointing_changed 与 toy_correct / box_correct；没有 "Leon" 的命令被忽略、按扳机后被接受；任务中说 "Stop." 停下并用指向改箱子（不再触发多余的视觉请求）；思考中说 "Stop." 取消；指向选中后说 "no" 重新提问。尚未在头显中用真手、真扳机和真麦克风测试。

## 无人机后端 / Drone Backend

> **当前只使用无人机。** 地面机器人与人形角色脚本（`RobotMove`、`MobileManipulator`、`AvatarMove`、`AvatarReachPose` 及 `RobotSceneIntegration` / `RobotIntegrationVerification` / `RobotReachDiagnostics`）已用 `#if LEGACY_GROUND_ROBOT` 整体注释掉；在 Scripting Define Symbols 中加入 `LEGACY_GROUND_ROBOT` 可恢复。`SceneVision` 在引用为空或失效时自动找到场景中的无人机，并为未挂组件的旧无人机补上 `ClawDrone` + `DroneMove`。下文关于移动底盘的章节仅作历史参考。
> **Drone only.** Legacy ground-robot and humanoid scripts are compiled out behind `LEGACY_GROUND_ROBOT`. SceneVision finds the drone automatically.

`SceneVision.robotMove` 的类型现在是公共基类 `RobotTaskRunner`，可以绑定地面机器人 `RobotMove` 或抓钩无人机 `DroneMove`。语音（`Leon, ...`）、VLM 选点、射线和澄清提问流程完全不变。
`SceneVision.robotMove` now accepts any `RobotTaskRunner`: the ground robot (`RobotMove`) or the claw drone (`DroneMove`). Voice, VLM, raycast and clarification flow are unchanged.

```text
VoiceManager → SceneVision → DroneMove (任务状态机 / task) → ClawDrone (飞行·绞盘·三指爪 / flight, winch, claw)
```

| 项目 / Item | 行为 / Behavior |
| --- | --- |
| 生成与接入 / Setup | `Tools/Generate Claw Drone Robot` 生成无人机并自动加 `ClawDrone` + `DroneMove`；`Tools/Robots/Connect Drone to Voice Tasks` 把 SceneVision 指向无人机并停用地面机器人（`Connect Robot to Voice Tasks` 可切回）。已有旧版无人机也可直接 Connect，会自动补组件。保存场景后生效。 |
| 飞行 / Flight | 无需 NavMesh。只倾斜 `DroneBody`（视觉），根节点保持竖直，绳索始终垂直。路径：直线 → 升到巡航高度（地面上 `cruiseHeight`，受天花板限制）再平飞后下降 → 巡航高度绕行。机身用 BoxCast、吊爪与所持玩具用 CapsuleCast 检测障碍；飞行中遇到新障碍会悬停重规划。 |
| 抓取 / Pick | 飞到玩具正上方（机身底部离玩具顶 `hoverClearance`，被家具挡住时就悬得更高、用更长的绳）；先检查绳索下放路径无遮挡（如玩具在桌下或书架格里会报错），张开三指、绞盘下放、合爪。至少两根可见指尖碰到玩具网格（`fingerContactTolerance`）连续两帧才抓住；小玩具被完全合拢的爪子包住也算。失败会重新对准，最多 `maxGraspAttempts` 次。 |
| 放置 / Place | 收绳、规划到目的地上方，物体离表面 `carryClearance` 时悬停，检查下放路径后用绞盘把玩具放到 VLM 选中的表面点，开爪释放（恢复重力），收绳；随后在原地升到至少巡航高度并转向用户，报告 `Task completed` 后悬停、持续面向用户等待下一条指令（勾选 `returnHomeAfterTask` 则改为飞回起点）。物体放下后若再被打断，仍按完成处理。 / After placing, rise to cruise height in place, turn to the user and hover facing them until the next command (`returnHomeAfterTask` restores flying back to the start). |
| 提问时 / Clarification | 整机原地转向用户相机。 |
| 手动飞行 / Manual | 空闲时：I/K 前后、J/L 转向、U/O 升降、R/F 放绳/收绳、G 抓取/释放爪下的刚体。 |
| 限制 / Limits | 绳长 `minCableLength`–`maxCableLength`（默认 0.12–1.6 m）；只能垂直下放，不能伸进有顶板的格子；任务取消时与地面机器人一致，把已抓玩具复位到原位置。 |

## 当前版本：移动底盘与原尺寸机械臂 / Current Version: Mobile Base and Original-Size Arm

当前 `Assets/Scenes/1.unity` 使用 `RobotMove` 驱动 `MobileManipulator` v4：底盘导航到合适站位，再使用原尺寸机械臂抓取和放置。`SceneVision.robotMove` 绑定机器人；旧 `AvatarRoot` 保留但未激活，`AvatarMove` / `AvatarReachPose` 不参与当前任务。下文的人形角色流程和配置是旧实现参考；共享的语音、VLM、定位标记和家具物理说明仍然适用。

The active backend is `RobotMove` with `MobileManipulator` v4. The base navigates before the original-size arm reaches for the object or destination. The old humanoid remains inactive. The current workflow also supports clarification questions and visible-mesh finger contact, as described below; debug markers and furniture physics keep their existing behavior.

```text
VoiceManager → SceneVision → RobotMove → MobileManipulator
语音 / voice → 图像选点与射线 / VLM + raycasts → 搬运状态机 / transfer task → 关节运动 / joints
                         ↘ 目标不明确 / unclear targets → 屏幕提问与语音补充 / question + spoken reply → 新截图 / new capture
```

| 项目 / Item | 当前设置与行为 / Current setting and behavior |
| --- | --- |
| 底盘 / Base | NavMeshAgent 开启，底盘按完整 NavMesh 路径移动至抓取或放置站位。`RobotMove` 已删除固定底盘模式和相关半径字段。The base moves; no stationary-mode switch or task-radius field remains. |
| 连杆与可达距离 / Links and reach | 上臂 0.55 m、前臂 0.48 m；肩部 J2 在机器人根坐标中的高度为 0.495 m。`ReachDistance` 根据实际关节与 ToolTip 位置求和，约 1.43 m，表示肩至末端的链长，不是整个场景的任务半径。 |
| 腕端长度 / Wrist offset | `WristToTipDistance` 从实际腕部关节与 ToolTip 的位置计算，不再使用固定腕端长度常量。The wrist offset follows the generated geometry. |
| 导航站位 / Standing positions | `approachDistance` 只是偏好；候选站位范围根据实际可达距离的 95% 和目标高度计算。向下抓取及放置时还扣除腕端长度，并按工具朝向计算腕心位置；站位评分偏向舒适伸长距离。The candidate search uses actual reach, height, and the intended wrist position. |
| 关节范围 / Joint limits | J1：−180°～180°；J2：−100°～110°；J3：−155°～155°；J5：−150°～150°。J4/J6 保持 −180°～180°。 |
| 接近与抓取 / Reaching and grasping | 先在抬起的姿势转动 J1 朝向目标，再以位置优先的 IK 接近；低处物体优先从上方抓取并对朝下姿态使用柔性权重，以避开车轮。抓点来自可见模型三角面，并向实际表面内伸入默认 0.015 m；进入夹口后闭爪。`grabDistance=0.06 m` 仅作 Collider 距离初筛，不能触发吸附。Visible-mesh geometry selects the grasp; coarse Collider proximity alone never attaches the object. |
| 双指接触 / Two-finger contact | `RobotGraspGeometry` 检查左右可见 Finger / RubberTip 模型与来源三角面是否接触，默认容差 `fingerContactTolerance=0.004 m`。首次双侧接触时停止合拢并保留实际开度；须连续两帧成立，并在 Grab 前再次检查，才允许将来源挂到 ToolTip。Both visible fingers must contact the source before attachment. |
| 不确定时提问 / Clarification | 有效搬运命令的物体或目的地不明确时，`SceneVision.IsAwaitingClarification` 等待用户补充；屏幕显示问句，头部临时朝向玩家相机，不自动启动底盘或机械臂搬运。等待没有自动超时。Unclear targets trigger a question and wait for an answer. |
| 碰撞 / Collision guards | 相邻机械臂连杆的连接/轴承代理对排除自碰撞；非相邻部件、头部、底盘和环境检查继续生效。关节速度和运动分步检查保留。Only adjacent arm-link pairs are excluded; other guards remain active. |
| 重试与反馈 / Retry and feedback | 伸手无进展时最多换三个站位重试，随后报告距离、`ArmMotionStatus` 和失败原因；还有伸手及整项任务超时。Up to three alternative standing positions are tried; attempts remain bounded. |
| 放置 / Placement | 最终放置仍要求真实机械臂把物体送到目标位置和朝向后释放；不校验占地、稳定性、平整度或碰撞占用。没有 `SurfacePlacement` 脚本，也不搜索替代落点。Final pose is respected without placement-stability validation. |
| 收臂 / Recovery | 释放后先保持 J1 方向、折叠其余关节，再让 J1 回正，避免伸展的前臂横扫头部。Fold before yawing home. |

退出 Play Mode 后，可使用组件菜单 `Rebuild Robot` 重新生成原尺寸机器人，并通过 `Tools/Robots/Connect Robot to Voice Tasks` 连接当前场景。导航需要启用 NavMeshAgent、配置对应的已烘焙 NavMesh，并确保机器人位于可通行区域。

Use the component's `Rebuild Robot` command and `Tools/Robots/Connect Robot to Voice Tasks` for setup. Navigation requires an enabled agent on a matching baked NavMesh.

### 当前对话流程 / Current Clarification Flow

VLM 的当前 JSON 在原字段上增加 `needsClarification` 和 `question`。当 `canExecute=false` 且 `needsClarification=true` 时，SceneVision 保留原搬运命令与问答历史，显示具体问句并进入等待；旧八字段响应中表达 Ambiguous、目标不明确或缺失的 `reason` 也可进入同一流程。闲聊、噪音和网络错误仍按各自原因处理。等待期间通过临时 `HeadAttentionTarget` 让头部看向 `Capture Camera` 对应的用户位置，搬运任务尚未启动；结束对话时清理该临时关注目标。

平时仍需要说 `Leon, ...`。机器人提问后，可以直接回答颜色或位置，例如 `the brown bear on the left`，不必再次说 Leon。每次补充都会将原命令和累计问答结合，重新截图并请求 VLM；信息仍不足时继续提问。说 `cancel` 或 `取消` 退出等待；等待中说出完整的新搬运指令会替换原任务。澄清等待本身没有超时，不会在无人回答时猜测并执行。

对话通过 Ollama `/api/chat` 的独立 `user` / `assistant` 轮次传递；每次只有最新用户消息携带新截图。最新纠正会覆盖旧语音误听词，未修改的动作和目的地继续保留。例如原命令为 `Put the bear into box number 2`，机器人建议粉色泰迪熊后回答 `Yes pink teddy bear`，应继续处理“把粉色泰迪熊放入 2 号箱子”，不再把旧的 `tattoo cat beer` 当成目标要求。每次只问一个尚未明确的目标；单一候选可以回答 `Yes`，二选一的问题只回答 `Yes` 时由程序继续询问具体选项。若模型把补充回答误判为缺少动作或无效旧词，保留待执行命令继续澄清。

The current VLM JSON adds `needsClarification` and `question`. An unclear transfer request enters `IsAwaitingClarification` rather than immediately failing; legacy eight-field responses with an ambiguity or missing-target reason are also supported. The question appears on screen, and a temporary `HeadAttentionTarget` turns the head toward the user's capture camera while the base and arm wait. Ordinary commands still require `Leon`. After a question, a short answer can omit the wake word. Each answer combines the original command and conversation history with a fresh screenshot; further questions may follow. Say `cancel` or `取消` to stop, or give a complete new transfer command to replace the pending task. Clarification waiting has no automatic timeout.

Ollama receives actual `/api/chat` user/assistant turns, with the fresh screenshot attached only to the latest user turn. Later corrections override superseded recognition errors while preserving the original action and unchanged destination. A single proposed candidate can be confirmed with `Yes`; a bare confirmation of an A/B question is intercepted locally and prompts for a specific choice. Recoverable model rejections of a continuing reply retain the pending task.

本次上下文修复已通过编译及 42 项程序回归。本地 `qwen3.5:4b` 使用测试图重放多轮误听后确认、单候选 `Yes`、最初物体歧义和后续改成棕熊的情形，均保持正确的动作与目的地；二选一的 `Yes` 由本地规则保持等待。这些是对话与测试图验证，不代表实际房间的整段语音搬运已重新验收。结果见 `Temp/DialogueChecks/results.json` 和 `Temp/DialogueChecks/semantic-results.json`。

模型回复解析支持完整外围的 Markdown JSON 代码围栏（`json`、`JSON` 或不标语言）和 BOM。纯自然语言确认/澄清问题只会进入等待，不生成坐标或执行搬运；其他无效回复最多重试一次，仍失败时保留原命令及问答继续等待。`reason` 和 `question` 超过建议长度时保留内部全文，仅缩短 UI 显示；标签、必填字段、布尔类型和有限且位于 0–1000 的坐标继续严格检查。对应真实日志格式样本和程序回归见 `Temp/DialogueChecks/model-format-fixtures.json`；目前共 88 项程序回归通过。

### 可见模型抓取几何 / Visible-Mesh Grasp Geometry

`RobotGraspGeometry` 只读取来源刚体所属、启用且可见的子模型：使用 `MeshRenderer` / `MeshFilter` 的实际顶点与三角形，并通过 `BakeMesh` 支持 `SkinnedMeshRenderer`。它不新增物理 Collider，不缩小或改写玩具根节点的大 BoxCollider。抓取射线命中可见三角面，双指接触使用左右可见 Finger / RubberTip 模型对应的局部几何体积与来源三角面的相交检测；根 BoxCollider 的空白区域不能当作已经夹住物体。

可见 `MeshFilter` 模型需要启用导入设置中的 **Read/Write**。缺少可读取的可见 mesh 时会明确报告失败；不会退回根节点的大 BoxCollider 来确认抓取。`graspInset` 默认 15 mm，双指接触容差默认 4 mm；来源仍须有非 Kinematic Rigidbody，实际挂接前还会重新验证资格和接触。首次双指接触后保持当时的夹爪开度，避免继续闭合穿过玩具。

已定位的例子是 `Car (2)`：根 BoxCollider 顶部约为 0.20 m，而可见车顶约为 0.15 m。旧逻辑再加 0.06 m 的接近容差，可能在距离可见车顶约 0.11 m 时就认为可以抓取。当前确认抓取以可见模型和双指接触为准；该例是问题分析，不代表本轮完整搬运测试已经通过。

`RobotGraspGeometry` reads the selected Rigidbody's visible child meshes, using actual `MeshFilter` vertices and triangles or a baked `SkinnedMeshRenderer`. It creates no physics Colliders and leaves the toy's coarse root Collider unchanged. Grasp rays hit the visible triangles. Both visible Finger / RubberTip model volumes must intersect the source triangles within the default 4 mm tolerance for two consecutive frames, and contact is checked again immediately before attachment. Closing stops at the first two-sided contact, preserving the actual gripper opening. The default 15 mm inset brings the selected surface into the jaws. A 0.06 m Collider distance is only a coarse preliminary check.

Enable **Read/Write** on visible imported `MeshFilter` meshes. An unreadable or missing visible mesh produces an explicit failure, without falling back to the oversized root BoxCollider. For `Car (2)`, the root box top is about 0.20 m while the visible roof is about 0.15 m; the former additional 0.06 m tolerance could allow attachment about 0.11 m above the roof. The new geometry checks address that mismatch; their current test results are not yet recorded here.

### 当前版本测试 / Current-Version Checks

以下是引入本轮澄清对话与可见模型双指校验之前的移动底盘版本结果，不代表这两项新功能已通过验收。上一轮运行时与 Editor 脚本编译通过，只有原有 `KidsRoomBuilder (2).cs` 的不可达代码警告。隔离 Unity Play Mode 搬运测试完成：玩具初始距底盘 4.5 m，实测原尺寸肩至末端链长约 1.43 m；底盘移动至抓取点和目的地，最大距初始位置约 4.716 m，完成接近、闭爪、抬起、携带、放置、分步收臂及任务结束，物体最终位置误差约 0.00270 m。测试保留自碰撞和地面碰撞保护，结果位于 `Temp/RobotTaskSmoke.results.json`，日志位于 `Temp/RobotTaskSmokeFold.log`。本轮可见模型接触及澄清流程的验证结果待补充。

The previous mobile-base version passed Runtime and Editor compilation and an isolated Unity Play Mode transfer: the toy started 4.5 m away, the base moved to the source and destination, and final object position error was approximately 0.00270 m. Collision guards remained enabled. This open-floor test predates the current clarification and visible-mesh contact checks; it does not validate those additions, the furnished room, or the voice/VLM pipeline. Results for the new checks remain to be added.

实际房间与语音链路的后续验收 / Remaining furnished-room and voice checks:

1. 打开主场景，确认 `SceneVision.robotMove`、`RobotMove.robot` 和 ToolTip 引用有效，模型版本为 4；上臂 0.55 m、前臂 0.48 m，NavMeshAgent 开启且位于已烘焙 NavMesh 上。Check the robot dimensions, references, and navigation setup.
2. 将动态玩具放在初始机械臂范围之外，确认底盘先移动到可达站位再伸手；分别测试低处玩具、较高目的地和需要不同最终朝向的放置。Test navigation before reaching at different heights and placement orientations.
3. 通过空格测试入口或 `Leon, ...` 语音启动任务，核对三角形 VLM 选点和十字形射线命中点；定位错误仍需分别诊断。Check both the model's triangle and the raycast cross.
4. 观察左右可见指尖均接触模型后才挂接，首次双侧接触停止闭爪，连续两帧验证后再抬起与携带；用大根 BoxCollider 的小车复测空白区域不会触发吸附。遇到墙体或家具阻挡时检查换站位重试、`ArmMotionStatus` 和失败反馈。Verify visible two-finger contact, preserved gripper opening, the oversized-box regression case, and bounded failure handling.
5. 检查物体到达最终位置和朝向后才松爪，固定家具不因碰撞移动；不稳定表面不会触发放置稳定性拒绝。Verify the release pose and furniture physics separately from stability.
6. 让画面中同时出现多个相似玩具或目的地，发出含糊的搬运指令，确认屏幕提问、头部朝向玩家且底盘不启动；直接短答、连续多轮补充、`cancel` / `取消` 和完整新指令替换都需验收，等待期间不会自动选择目标。Test clarification, fresh-image follow-ups, cancellation, replacement, and waiting without automatic execution.
7. 关闭某个可见 MeshFilter 模型的 Read/Write 后启动抓取，确认明确失败且不会使用根 BoxCollider 代替双指接触验证；恢复导入设置后再测试。Verify an explicit unreadable-mesh failure and no coarse-Collider fallback.

导航可达不代表机械臂一定可达：目标高度、最终放置朝向、关节范围和环境碰撞仍可能使任务失败。Navigation success does not guarantee a feasible arm pose or collision-free reach.

## 中文说明（旧 Avatar 实现参考）

### 1. 项目简介

这是一个 Unity VR/MR 交互原型。机器人的名字是 **Leon**。用户可以通过语音发出类似 `Leon, put the bear on the bed` 的命令，系统会识别命令、截取玩家当前看到的画面、使用本地视觉语言模型寻找物体和目的地，然后控制角色走到物体旁边，将其抓起并放到目标位置。

当前主要场景是 `Assets/Scenes/1.unity`，主要逻辑位于 `Assets/script`。

### 2. 整体工作流程

```text
用户语音或空格测试命令
          ↓
VoiceManager：持续听写、Leon 唤醒词筛选、合并语句、显示 UI
          ↓
SceneVision：截取相机画面并发送给本地 Ollama
          ↓
视觉模型判断能否执行，并返回物体和目的地的二维坐标
          ↓
SceneVision：从截图对应的视角发射两条射线
          ↓
AvatarMove：导航、伸手、抓取、搬运并放置物体
```

为了避免重复任务，视觉请求或角色任务正在执行时，新命令会被拒绝，直到当前任务结束。

### 3. 主要脚本

#### `VoiceManager.cs`

负责语音输入、测试输入和屏幕提示。

主要功能：

- 场景开始后初始化 Meta `AppDictationExperience` 并自动开始听写。
- 使用 `multiPhrase` 保持连续听写，不在每句话后重新打开麦克风。
- 避免听写已经活动时重复调用 `Activate()`。
- 显示运行时语音 UI，包括 `Listening...`、处理中、超时重试和识别到的文字。任务状态单独显示物体、目的地以及启动、失败或完成的情况。
- 在控制台定期输出 `[VoiceManager] Listening... (microphone active)`。
- 每条语音命令需要以完整的名字 `Leon` 开头，不区分大小写，也支持 `Hey Leon`、`Hi Leon` 和 `Okay Leon`。普通背景谈话不会直接发送给视觉模型。
- 将连续返回的语音片段临时合并；在约 **0.6 秒**没有新的识别文字后提交命令。间隔内的新片段继续拼接，累计返回的重复文字会合并，尚未结束的临时识别会等待最终转写结果。
- 提交时移除唤醒词，再将命令内容发送给 `SceneVision.FindObject(text)`。每条新语音命令都需要重新说 `Leon`。
- 听写请求超时后延迟重试；其他连续错误达到限制后暂停语音，避免无限重复调用。
- 按空格时发送固定测试命令：`put the brown bear on the bed`。这是手动测试入口，不需要唤醒词，也不会操作麦克风。

重要 Inspector 字段：

- `Dictation`：场景中的 `AppDictationExperience`。
- `Scene Vision`：接收识别文字的 `SceneVision`。
- `Restart Delay`：重新开始听写前的等待时间。
- `Command Silence Delay`：合并语音片段时等待下一段识别文字的时间，默认 0.6 秒。
- `Request Timeout Seconds`：Wit 听写请求的超时时间。
- `Timeout Retry Delay`：请求超时后的自动重试等待时间。
- `Show Voice UI`：是否显示语音状态面板。
- `Listening Log Interval`：控制台输出监听状态的间隔。

组件右键菜单中的 `Send Simulated Command` 可以发送测试命令，`Resume Voice (no audio reset)` 可以在修复配置或网络问题后恢复听写。

这里的筛选基于识别文字、唤醒词和命令意图，不是声纹识别或麦克风降噪。如果其他人也说出以 `Leon` 开头的有效命令，系统仍可能接收。0.6 秒按听写返回的文字计时，不包含语音服务和视觉模型本身的响应时间。

#### `SceneVision.cs`

负责截取场景画面、调用本地视觉模型，并把二维图像坐标转换成 Unity 场景中的物体。

主要功能：

- 使用 `Capture Camera` 生成 640 × 480 的 JPG 截图。
- 将截图转换为 Base64，并通过 HTTP 发送给 Ollama。
- 当前接口地址为 `http://localhost:11434/api/generate`。
- 当前模型为 `qwen3.5:4b`。
- 提示词要求模型结合画面理解搬运命令，纠正常见的同音词、拼写错误和断句问题。例如转写中的 `beer` 可以在画面明确存在玩具熊时理解为 `bear`。
- 要求模型同时找到可搬运物体和目的地。画面与命令不足以确定两者、内容只是闲聊或噪音时，返回 `canExecute: false` 和原因，不启动角色。
- 要求模型返回是否执行、物体和目的地标签，以及四个归一化坐标：

```json
{
  "canExecute": true,
  "reason": "Move the visible bear onto the bed.",
  "objectLabel": "bear",
  "destinationLabel": "bed",
  "objectX": 350,
  "objectY": 450,
  "destinationX": 700,
  "destinationY": 600
}
```

坐标范围是 0 到 1000，原点位于截图左上角。标签用于说明模型选择了什么，场景物体仍通过截图坐标和射线定位。脚本会检查返回的 JSON；格式错误时会使用同一张图片重试一次。

模型响应可能需要一些时间，因此脚本会保存截图时的相机视角。即使用户随后转动头部，射线仍然对应原始截图。

脚本分别向物体坐标和目的地坐标发射射线。来源必须关联非 Kinematic 的 `Rigidbody`，使用该刚体 Transform 作为物理根节点。目的地有刚体时也解析到刚体根节点，没有刚体时保留命中的 Transform；目的地不需要可搬运。两个射线都成功后，脚本调用：

```csharp
avatarMove.TryStartTask(source, destination, destinationHitPoint);
```

识别、射线命中、角色启动以及后续执行结果会反馈到 UI。无法启动时会显示原因和当前识别到的 `object` / `destination`，方便看出是视觉选择、射线命中还是角色执行环节出了问题。

重要 Inspector 字段：

- `Capture Camera`：用于截图和生成射线的玩家相机。
- `Avatar Move`：负责执行搬运任务的角色。
- `Show Vision Debug`：是否显示视觉定位面板和场景命中标记，默认开启。

#### `VisionDebugOverlay.cs`

由 `SceneVision` 自动创建视觉定位显示，无需为调试界面手动添加组件或配置相机、Canvas。

- 右下角预览显示发送给模型的同一张 640 × 480 截图。橙色 `O` 是模型选择的物体坐标，青色 `D` 是目的地坐标，使用左上角为原点的 0–1000 坐标。
- 场景中的 `OBJECT HIT` / `DESTINATION HIT` 标记显示实际射线命中的 `hit.point`，保留在命中时的世界位置。状态文字显示命中物体名称，以及物体射线是否找到了 `Rigidbody`（`YES` / `NO`）。
- 物体和目的地的射线结果都会显示，即使物体无法抓取，也能观察目的地命中了哪里。未命中时显示文字说明；模型拒绝命令时显示拒绝原因，不生成虚构的定位点。
- 截图预览保持冻结，方便头显在推理期间移动后继续比较模型选择。模型二维坐标对应这张截图；实际世界命中位置通过场景标记观察。
- 显示元素位于 UI 层，没有 Collider，也不阻挡界面点击或场景射线；发送给模型的截图会排除这些显示元素。任务启动条件沿用原有逻辑。

#### `AvatarMove.cs`

负责角色导航、身体与手臂 IK、接触抓取、抬起、搬运和放置。

任务过程如下：

1. 检查角色、目标物体、目的地、IK 和 NavMesh，按传入的真实目的地命中点和物体 Collider 底部计算放置位置。
2. 使用 `NavMeshAgent` 走到物体附近的可行走位置。
3. 停步并转向物体，等待约 0.25 秒，让行走动画过渡到站立。
4. 身体配合弯腰、屈膝，右手 IK 平滑伸向物体。默认至少伸手 0.55 秒，并根据真实手骨到 Collider 表面的距离判断接触。
5. 接触后保持物体当前的世界姿势和握持偏移，将其挂到右手下；暂时关闭重力并设为 Kinematic。
6. 用约 0.8 秒平滑抬起物体，恢复身体姿态，再走向目的地。
7. 在目的地附近停步，移动手部位置和旋转，将持有的物体带到计算出的放置姿势。
8. 保持物体原本的旋转，右手 IK 带动物体接近放置姿势；若手部无法到达，按原有可达性和超时规则取消任务。
9. 物体位置和旋转到达允许误差后，按计算出的姿势释放，不再复查放置稳定性。默认位置误差为 0.025 米，旋转误差为 3 度。
10. 恢复物体的原父节点、世界尺寸和 Rigidbody 设置，平滑恢复站立姿态后显示任务完成。

如果路径不完整、手部无法接触或到达放置姿势、必要 Collider 或引用失效、或任务超时，脚本会取消任务并向 UI 报告具体原因。占地范围、表面高差、斜率、碰撞占用或释放后的稳定性不会阻止放置。放置前取消的已抓取物体会恢复原位置、父节点、尺寸和物理状态。放置后先显示恢复站立的状态，再显示任务完成。

`GetPlacementPosition` 直接使用 `destinationHit.point`，合并来源自身的实体 Collider bounds，用底部偏移把物体放到该点上方，并保留原本旋转。不会向下射线寻找目的地上表面，也不会搜索更近的替代落点。两参数 `StartTask(source, destination)` 没有命中点时，`GetDefaultDestinationPoint` 以目的地自身实体 Collider 的合并 bounds 中心 X/Z 和最高 Y 作为默认点；找不到实体 Collider 时使用目的地 Transform 的位置。

物体 Collider 应与可见外形相符。如果 Collider 底部低于可见模型底部，按碰撞体放置后模型会显得悬空。主场景中 Teddy 的 BoxCollider 已将底部对齐可见脚底，并保留原来的顶部和横向尺寸，避免原有约 7.65 厘米的底部偏差造成悬空。释放后玩具恢复动态刚体和重力；落点不足以承托玩具时，它仍可能倾倒或掉落。

重要 Inspector 字段：

- `Agent`：角色的 `NavMeshAgent`。
- `Animator`：角色动画控制器，需要包含 `Speed` 参数。
- `Right Arm IK`：右手 `TwoBoneIKConstraint`。
- `Right Hand Target`：右手 IK 目标。
- `Right Hand`：实际右手骨骼或 IK Tip。
- `Player`：需要把物体带回玩家时使用的玩家 Transform。
- `Interact Distance`：原有带回玩家模式的交互距离，默认 1.5 米。
- `Grab Distance`：真实手骨到物体 Collider 表面的接触阈值，默认 0.08 米，运行时限制在 0.02–0.12 米。旧场景中保存的较大数值也会限制到这个范围。
- `Pickup Approach Distance`：走到物体附近的接近距离，默认 0.35 米。需要靠近物体时调节这一项。
- `Placement Approach Distance`：走到放置位置附近的接近距离，默认 0.4 米。
- `Hand Move Speed`：手部目标移动速度，默认 0.8 米/秒。
- `Minimum Reach Time`：抓取或放置前的最短伸手时间，默认 0.55 秒。
- `Lift Duration`：平滑抬起物体的时间，默认 0.8 秒。
- `Placement Tolerance`：物体达到放置姿势时允许的位置误差，默认 0.025 米。
- `Reach Timeout` / `Task Timeout`：伸手和整个任务的超时限制。
- `Placement Clearance`：物体 Collider 底部与目的地命中点之间的微小间隔，默认 0.002 米。

角色的走路接近距离和手部接触距离分别设置。手够不到物体时，应检查 NavMesh 接近位置、物体高度和身体 IK；`Grab Distance` 用于接触容差。

#### `AvatarReachPose.cs`

由 `AvatarMove` 自动创建，使用现有 Animation Rigging 在手臂 Rig 之前计算身体姿势。根据实际骨骼长度和目标位置动态弯曲腰部、降低髋部，并在腿部骨骼完整时用脚部 IK 配合屈膝。默认最大弯腰角度为 85 度，地面目标可使用按腿长计算的下蹲范围。

当前 Animator 保留 Idle/Walk，抓取和放置姿势由脚本生成，无需新增动画片段。完整身体动作需要有效的 Humanoid Animator、髋部/脊柱骨骼和启用的 RigBuilder；Generic 模型保留手臂 IK 流程。

### 4. 场景配置要求

要让完整流程正常工作，场景需要满足以下条件：

- `VoiceManager` 已关联 `AppDictationExperience` 和 `SceneVision`。
- `SceneVision` 已关联玩家相机和 `AvatarMove`。
- `AvatarMove` 已关联 NavMeshAgent、Animator、右手 IK、右手目标和右手骨骼。
- 地面已经烘焙 NavMesh，并且角色开始时位于 NavMesh 上。
- 可识别物体和目的地都具有非 Trigger 的 Collider。
- 可搬运玩具必须在根节点上有一个非 Kinematic Rigidbody，并开启重力；网格子节点只放 Collider，不添加额外 Rigidbody。
- 床、桌子、墙体等固定结构使用静态 Collider，或根节点的 Kinematic Rigidbody（关闭重力、冻结所有位置和旋转轴）配合贴合形状的子 Collider；其父级也不能有会带动它们的动态 Rigidbody。
- 角色能沿 NavMesh 接近物体和目的地。视觉命中点可以位于桌面、床面等高处，但附近仍需有角色可以站立的位置。
- Meta Wit 配置有效，并已授予麦克风权限。
- 本机已运行 Ollama，并已安装 `qwen3.5:4b`。

当前 Ollama 地址使用 `localhost`。在 Unity 编辑器或 PC VR 中，它表示运行 Unity 的电脑；如果项目直接运行在独立头显上，`localhost` 会指向头显本身，需要将地址改成运行 Ollama 的电脑局域网地址，并保证网络可以访问。

### 5. 使用方法

1. 启动 Ollama，确认 `qwen3.5:4b` 模型可用。
2. 在 Unity 中打开 `Assets/Scenes/1.unity`。
3. 确认 Inspector 引用、Collider、Rigidbody 和 NavMesh 设置完整。
4. 进入 Play Mode。
5. 等待屏幕左上角显示绿色 `Listening...`。
6. 说出完整命令，例如 `Leon, put the bear on the bed`。连续片段之间的停顿尽量不要超过 0.6 秒。
7. 观察 UI 中的 `object`、`destination` 和任务状态，等待角色完成搬运。
8. 也可以点击 Game 窗口后按空格，发送不需要唤醒词的模拟命令。

视觉定位显示默认开启。收到模型结果后，可以对照右下角冻结截图上的橙色 `O` / 青色 `D` 和场景中的实际命中标记，判断问题出在模型选点还是射线命中。需要隐藏时，取消勾选 `SceneVision` 的 `Show Vision Debug`。

语音 UI 中：

- `Listening...` 表示听写服务正在监听。
- `Hearing: ...` 表示正在接收语音片段。
- `Voice: ...` 表示完整语音命令已发送。
- `Space simulation: ...` 表示命令来自空格测试。
- `Processing speech...` 表示当前语音请求正在处理。
- `Speech timeout - retrying...` 表示请求超时，稍后会自动恢复。
- `Voice paused: ...` 表示连续出现了非超时错误，需要检查配置后手动恢复。
- 任务反馈区域显示物体、目的地及任务启动、无法启动、取消或完成的情况；没有找到对象时会说明哪一项尚未确定。

### 6. 主要依赖

- Unity 6000.3.8f1
- Meta XR SDK / Meta Voice SDK
- Unity Input System
- Unity AI Navigation
- Unity Animation Rigging
- Universal Render Pipeline
- Newtonsoft JSON
- 本地 Ollama 与 `qwen3.5:4b`

---

## English Guide (Legacy Avatar Reference)

### 1. Project Overview

This is a Unity VR/MR interaction prototype. The robot is named **Leon**. A user can speak a command such as `Leon, put the bear on the bed`. The application transcribes the command, captures the user's current view, uses a local vision-language model to locate the source object and destination, and controls an avatar that picks up the object and places it at the selected location.

The main scene is `Assets/Scenes/1.unity`, and the main runtime code is located in `Assets/script`.

### 2. Runtime Flow

```text
Voice input or Space-key test command
          ↓
VoiceManager: continuous dictation, Leon wake-word filtering, phrase merging, and UI
          ↓
SceneVision: camera capture and local Ollama request
          ↓
The vision model decides whether to execute and returns image coordinates
          ↓
SceneVision: two raycasts from the saved capture view
          ↓
AvatarMove: navigation, reach, pickup, carry, and placement
```

While a vision request or avatar task is active, new commands are rejected so that they cannot overwrite the running task.

### 3. Main Scripts

#### `VoiceManager.cs`

This script manages voice input, the keyboard test command, and on-screen voice feedback.

Main responsibilities:

- Initializes Meta `AppDictationExperience` and begins listening when the scene starts.
- Uses `multiPhrase` dictation so the microphone does not need to be reopened after every phrase.
- Prevents duplicate `Activate()` calls while dictation is already active.
- Creates a runtime UI that shows listening, processing, retry, and transcription information. Separate task feedback shows the object, destination, and whether the task started, failed, or completed.
- Periodically logs `[VoiceManager] Listening... (microphone active)` to the Console.
- Requires each spoken command to begin with the complete name `Leon`, ignoring case. `Hey Leon`, `Hi Leon`, and `Okay Leon` are also supported. Ordinary background conversation is not sent directly to the vision model.
- Combines consecutive transcription fragments and submits after about **0.6 seconds** without new recognized text. New fragments within that interval are joined, repeated cumulative text is merged, and an unfinished partial transcription waits for its final result.
- Removes the wake phrase before passing the command to `SceneVision.FindObject(text)`. Each new spoken command requires `Leon` again.
- Retries timed-out dictation requests after a delay. Other repeated errors pause dictation to prevent an endless activation loop.
- Sends the fixed command `put the brown bear on the bed` when Space is pressed. This manual test bypasses the voice wake requirement and does not modify the microphone state.

Important Inspector fields:

- `Dictation`: the scene's `AppDictationExperience`.
- `Scene Vision`: the `SceneVision` component that receives completed commands.
- `Restart Delay`: delay before requesting another dictation activation.
- `Command Silence Delay`: time to wait for the next transcription fragment, defaulting to 0.6 seconds.
- `Request Timeout Seconds`: timeout used for Wit dictation requests.
- `Timeout Retry Delay`: delay before automatically retrying a timed-out request.
- `Show Voice UI`: enables or disables the runtime voice panel.
- `Listening Log Interval`: interval between listening messages in the Console.

The component context menu also provides `Send Simulated Command` and `Resume Voice (no audio reset)`.

Filtering uses the recognized text, wake word, and command intent. It does not identify speakers or remove microphone noise. Another person speaking a valid command addressed to `Leon` may still trigger a task. The 0.6-second interval measures transcription updates and does not include speech-service or vision-model response time.

#### `SceneVision.cs`

This script captures the scene, calls the local vision model, and converts 2D image coordinates into Unity scene objects.

Main responsibilities:

- Captures a 640 × 480 JPG from `Capture Camera`.
- Converts the image to Base64 and sends it to Ollama over HTTP.
- Uses `http://localhost:11434/api/generate`.
- Uses the `qwen3.5:4b` model.
- Uses a prompt that interprets the movement command alongside the image and corrects likely sound-alike words, spelling errors, and fragmented speech. For example, a transcription of `beer` can mean `bear` when the image clearly supports a toy bear.
- Requires both a movable source object and a destination. Ambiguous or missing targets, conversation, and noise return `canExecute: false` with a reason and do not start the avatar.
- Requires an execution decision, object and destination labels, and four normalized coordinates in the following JSON form:

```json
{
  "canExecute": true,
  "reason": "Move the visible bear onto the bed.",
  "objectLabel": "bear",
  "destinationLabel": "bed",
  "objectX": 350,
  "objectY": 450,
  "destinationX": 700,
  "destinationY": 600
}
```

The coordinate range is 0–1000, with the origin at the top-left of the captured image. Labels describe the model's choices; objects are still located through image coordinates and raycasts. The script validates the response and retries once with the same image if the JSON is invalid.

Because model inference can take time, the script stores the camera view used for the screenshot. Raycasts therefore remain aligned with the original image even if the headset moves while waiting for the response.

One raycast selects the source object and another selects the destination surface. The source must belong to a non-kinematic Rigidbody; its transform becomes the movable root. A destination with a Rigidbody resolves to that root; otherwise the hit transform is retained. Destinations do not require a Rigidbody or pickup eligibility. When both raycasts succeed, the script calls:

```csharp
avatarMove.TryStartTask(source, destination, destinationHitPoint);
```

Recognition, raycast results, task startup, and later execution results are reported to the UI. A startup failure includes its reason and the current `object` / `destination`, helping distinguish a visual selection problem from a raycast or avatar execution problem.

Important Inspector fields:

- `Capture Camera`: the player camera used for image capture and ray generation.
- `Avatar Move`: the avatar controller that performs the task.
- `Show Vision Debug`: shows the visual selection panel and world hit markers; enabled by default.

#### `VisionDebugOverlay.cs`

`SceneVision` creates this visual diagnostic display automatically. No manual component, camera, or Canvas setup is needed for the debug display.

- The lower-right preview shows the same 640 × 480 image sent to the model. Orange `O` marks the model's source coordinates and cyan `D` marks its destination coordinates, using the 0–1000 range with a top-left origin.
- The `OBJECT HIT` / `DESTINATION HIT` world markers show the actual raycast `hit.point` and remain at that captured world position. Status text shows the hit object's name and whether the source ray found a `Rigidbody` (`YES` / `NO`).
- Both raycast results are shown even when the source cannot be picked up, so the destination hit remains available to inspect. Misses produce text feedback; model rejection shows its reason without inventing location points.
- The preview stays frozen so it can be compared after the headset moves during inference. The model's 2D coordinates belong to this screenshot; world markers show the actual scene hit locations.
- Display elements use the UI layer, have no Colliders, and do not block interface clicks or scene raycasts. They are excluded from images sent to the model. Existing task startup conditions remain in effect.

#### `AvatarMove.cs`

This script controls navigation, body and arm IK, contact pickup, lifting, carrying, and placement.

Task sequence:

1. Validate the avatar, source, destination, IK, and NavMesh, and calculate placement from the supplied world destination hit and the object's Collider bottom.
2. Walk to a nearby reachable position with `NavMeshAgent`.
3. Stop and face the source, allowing about 0.25 seconds for the walking animation to blend to idle.
4. Bend and crouch as the right-hand IK smoothly reaches toward the source. The default minimum reach time is 0.55 seconds; contact is measured from the actual hand bone to the Collider surface.
5. Parent the contacted object to the hand while preserving its world pose and grip offset. Temporarily disable gravity and make its Rigidbody kinematic.
6. Lift the object smoothly over about 0.8 seconds, restore the body pose, and walk toward the destination.
7. Stop nearby and move the hand's position and rotation to bring the held object to its calculated placement pose.
8. Keep the object's original rotation while right-hand IK brings it toward the placement pose. An unreachable hand goal follows the existing reach and timeout cancellation rules.
9. Release at the calculated pose when the object reaches the allowed pose error: 0.025 metres and 3 degrees by default. Placement stability is not checked again.
10. Restore its original parent, world scale, and Rigidbody settings, then return smoothly to standing before reporting task completion.

An incomplete path, unreachable pickup or placement pose, missing required Collider or reference, or timeout cancels the task and reports its specific reason to the UI. Footprint size, surface height differences, slope, collision occupancy, and stability after release do not prevent placement. A carried object cancelled before placement returns to its original position, parent, scale, and physics state. After placement, the UI reports standing recovery before task completion.

`GetPlacementPosition` uses `destinationHit.point` directly. It combines the source object's own solid Collider bounds and uses the bottom offset to place the object above that point, retaining its original rotation. There is no downward top-surface query or search for a nearer alternative placement point. The two-argument `StartTask(source, destination)` has no raycast hit, so `GetDefaultDestinationPoint` uses the destination's own combined solid Collider bounds: centre X/Z and maximum Y. If no solid Collider is found, it uses the destination Transform position.

The source Collider should match the visible shape. If it extends below the visible model, placement based on that Collider can make the model appear to hover. Teddy's BoxCollider in the main scene aligns its bottom with the visible feet while preserving its previous top and horizontal dimensions, removing the original roughly 7.65-centimetre bottom offset. Toys restore their dynamic Rigidbody and gravity on release, so a poorly supported toy can still topple or fall afterward.

Important Inspector fields:

- `Agent`: the avatar's `NavMeshAgent`.
- `Animator`: the avatar Animator, with a `Speed` parameter.
- `Right Arm IK`: the right-arm `TwoBoneIKConstraint`.
- `Right Hand Target`: the right-hand IK target.
- `Right Hand`: the real right-hand bone or IK tip.
- `Player`: player Transform used by the optional return-to-player behavior.
- `Interact Distance`: interaction distance for the existing return-to-player mode, defaulting to 1.5 metres.
- `Grab Distance`: actual hand-to-Collider-surface contact tolerance, defaulting to 0.08 metres and limited to 0.02–0.12 metres at runtime. Larger values saved in older scenes are also limited to this range.
- `Pickup Approach Distance`: walking approach distance near the source, defaulting to 0.35 metres. Adjust this when the avatar needs to stand closer.
- `Placement Approach Distance`: walking approach distance near the placement point, defaulting to 0.4 metres.
- `Hand Move Speed`: hand target movement speed, defaulting to 0.8 metres/second.
- `Minimum Reach Time`: minimum reach time before pickup or placement, defaulting to 0.55 seconds.
- `Lift Duration`: smooth lift duration, defaulting to 0.8 seconds.
- `Placement Tolerance`: allowed object position error at placement, defaulting to 0.025 metres.
- `Reach Timeout` / `Task Timeout`: reach and full-task time limits.
- `Placement Clearance`: gap between the object's Collider bottom and the destination hit point, defaulting to 0.002 metres.

Walking approach and hand contact use separate distances. If the hand cannot reach, check the NavMesh approach, source height, and body IK. `Grab Distance` controls contact tolerance.

#### `AvatarReachPose.cs`

`AvatarMove` creates this helper automatically. It uses the existing Animation Rigging system to calculate the body pose before the arm Rig. Measured bone lengths and the target position drive waist bending and hip lowering, with foot IK supporting a crouch when the leg bones are complete. The default maximum bend is 85 degrees; ground targets can use a crouch range derived from leg length.

The Animator keeps its Idle/Walk states. Scripts generate pickup and placement poses without new animation clips. Full body motion requires a valid Humanoid Animator, hips/spine bones, and an enabled RigBuilder; Generic models retain the arm IK flow.

### 4. Scene Requirements

The complete pipeline requires the following setup:

- `VoiceManager` references `AppDictationExperience` and `SceneVision`.
- `SceneVision` references the player camera and `AvatarMove`.
- `AvatarMove` references its NavMeshAgent, Animator, right-arm IK, hand target, and hand bone.
- The floor has a baked NavMesh, and the avatar starts on it.
- Recognizable source objects and destinations have non-trigger Colliders.
- Movable toys require one non-kinematic root Rigidbody with gravity enabled. Do not add Rigidbodies to mesh children. Child colliders can then resolve that root through the Rigidbody.
- Fixed beds, desks, walls, and other structures use static Colliders or a kinematic root Rigidbody with gravity disabled, all position and rotation axes frozen, and fitted child Colliders. Their ancestors must not have a dynamic Rigidbody that can move the whole structure.
- The avatar can approach both the source and destination through the NavMesh. A vision hit may be on an elevated table or bed surface, but a reachable standing position must exist nearby.
- The Meta Wit configuration is valid and microphone permission is granted.
- Ollama is running and `qwen3.5:4b` is installed.

The current Ollama URL uses `localhost`. In the Unity Editor or PC VR, this refers to the computer running Unity. In a standalone headset build, `localhost` refers to the headset itself, so the URL must be changed to the LAN address of the computer running Ollama, and that computer must be reachable from the headset.

### 5. How to Use

1. Start Ollama and make sure `qwen3.5:4b` is available.
2. Open `Assets/Scenes/1.unity` in Unity.
3. Check the Inspector references, Colliders, Rigidbodies, and baked NavMesh.
4. Enter Play Mode.
5. Wait for the green `Listening...` message in the top-left voice panel.
6. Speak a full command such as `Leon, put the bear on the bed`. Keep pauses between consecutive fragments below 0.6 seconds where possible.
7. Watch the UI's `object`, `destination`, and task status while the avatar completes the movement.
8. To send a manual command without a wake word, focus the Game window and press Space.

Visual diagnostics are enabled by default. After receiving a model result, compare the orange `O` / cyan `D` on the frozen lower-right preview with the world hit markers to distinguish model point selection from raycast hits. Uncheck `Show Vision Debug` on `SceneVision` to hide the display.

Voice UI messages:

- `Listening...`: the dictation service is listening.
- `Hearing: ...`: partial or combined speech is being received.
- `Voice: ...`: a completed spoken command has been submitted.
- `Space simulation: ...`: the command came from the Space-key test.
- `Processing speech...`: a dictation request is being processed.
- `Speech timeout - retrying...`: the request timed out and will retry automatically.
- `Voice paused: ...`: repeated non-timeout errors paused dictation; fix the configuration and resume it manually.
- The task feedback area shows the object, destination, and task startup, rejection, cancellation, or completion. It identifies which target is unresolved when one cannot be found.

### 6. Main Dependencies

- Unity 6000.3.8f1
- Meta XR SDK / Meta Voice SDK
- Unity Input System
- Unity AI Navigation
- Unity Animation Rigging
- Universal Render Pipeline
- Newtonsoft JSON
- Local Ollama with `qwen3.5:4b`

## 代码与物理补充 / Code and Physics Reference

其中 `AvatarMove` / `AvatarReachPose` 的方法与 Inspector 条目属于保留的人形实现；当前机器人的入口、参数和测试以文首 v4 章节为准。Voice/VLM、标记显示及家具物理条目继续作为共享参考。

Avatar-specific methods and Inspector entries below describe the retained humanoid implementation. Use the v4 section above for the active robot setup and tests.

### Object Hierarchy and Physics / 层级与物理

这是面向 MSc 人机器人交互论文的原型。当前抓取规则是：**来源必须有非 Kinematic Rigidbody**。SceneVision 使用 `RaycastHit.rigidbody`；AvatarMove 对直接传入的子节点使用 `GetComponentInParent<Rigidbody>()` 解析物理根节点，并在接触前再次检查。没有使用物体名称、ObjectRegistry、RoomObjectInfo 或新增标记来判断资格。名称与 VLM 标签只用于日志和 UI。

The pickup rule is a non-kinematic Rigidbody, checked by both SceneVision and AvatarMove and again at contact. An incorrectly configured dynamic furniture body would still qualify. A separate Pickable marker is not currently implemented.

| 对象 | 根节点 Rigidbody | Collider 与行为 |
|---|---|---|
| 可搬运玩具 | 一个；`isKinematic=false`, `useGravity=true` | 根或子节点有实体 Collider；抓取时暂时关闭重力并变为 Kinematic，释放时恢复 |
| 固定家具与墙体 | 可选一个；`isKinematic=true`, `useGravity=false`, `constraints=FreezeAll` | 各部件的贴合 Collider 构成 compound collider，碰撞不会推动固定结构；避免动态父级带动整体 |
| 静态目的地 | 无 | 非 Trigger Collider；可以作为目的地，不能作为来源 |

```text
BedRoot (optional kinematic Rigidbody, gravity off)
  Mattress / Blanket (separate fitted thin BoxColliders)
  Headboard / Footboard (separate fitted BoxColliders)
  Frame / Legs (separate fitted BoxColliders)
TeddyRoot (one dynamic Rigidbody, gravity on)
  Head / Body / Arms (Colliders, no extra Rigidbody)
```

子 Collider 归属于最近的父 Rigidbody。Teddy 自己的刚体会把它与床的 compound collider 分开，即使 Teddy 在床的层级下。不要给 Furniture、Toys 或房间总容器添加动态刚体来代替各物体根节点；动态父节点能带动床、桌子甚至墙体一起移动。不要用覆盖整个床的大 BoxCollider 填满床下或床头旁的空隙。Kinematic 防止物理推动，但其他脚本仍可移动其 Transform。

`destinationHit.point` 是表面的实际世界坐标，家具 Pivot 可能在地面或模型内部，不能代替这个点。它原样传入 `TryStartTask`，AvatarMove 的 `GetPlacementPosition` 直接用来源 Collider bounds 的底部偏移和 `placementClearance` 计算物体位置。没有目的地上表面射线、占地或稳定性校验、替代落点搜索；最终 Pivot 不必等于射线点。没有刚体的目的地保留命中的 Transform，不猜测语义父节点；若需要多个子 Collider 作为一件家具，可以在家具根配置 Kinematic Rigidbody。

`Assets/Scenes/1.unity` 中 Bed、Desk、Bookshelf、ToyChest 的刚体现为 Kinematic、关闭重力并设置 `FreezeAll`。已有贴合部件的子 Collider 未改变。Toys 容器的多余刚体已移除，各玩具自己的刚体保留。墙体及其父级没有动态刚体，现有 Chair/Beanbag 使用静态 Collider。两个房间 prefab 的家具原本为静态 Collider，无需修改。生成器为固定家具生成 Kinematic、关闭重力并冻结所有轴的根刚体，保留各部件 Collider。

The saved `1.unity` scene fixes Bed, Desk, Bookshelf, and ToyChest with kinematic bodies, gravity disabled, and `FreezeAll` constraints. Walls are already static and have no dynamic body or ancestor. The furniture generator applies the same fixed-body settings.

### Main Methods / 主要方法

前面的章节介绍功能与主要 Inspector 字段。以下区分业务流程和验证、清理代码。

| 脚本 | 核心方法 | 职责与通信 |
|---|---|---|
| VoiceManager | `SetupVoice`, `PrepareListening`, `StartListening` | 初始化 Meta 听写；SDK/Wit.ai 把语音转成文字 |
| VoiceManager | `OnPartialTranscription`, `OnFullTranscription`, `MergeTranscription` | 显示临时文字并合并最终转写；临时文字不能启动任务 |
| VoiceManager | `FlushVoiceCommandAfterSilence`, `TryExtractWakeCommand`, `ForwardCommand` | 等待文字间隔，去除 Leon 后调用 SceneVision.FindObject |
| VoiceManager | `SendSimulatedCommand` | 空格/菜单发送当前固定命令 `put the brown bear on the bed` |
| SceneVision | `FindObject`, `CaptureScene`, `TryCaptureImage` | 接收命令，帧结束时截取 JPG 并保存截图对应相机视角；URP 使用 render request |
| SceneVision | `SendToVLM` | 发送命令和 Base64 图片；读取八字段 JSON，先检查 canExecute，再射线定位并调用 AvatarMove.TryStartTask |
| SceneVision | `RaycastFromVLM` | `[0,1000]` 坐标转为 `x/1000`, `1-y/1000`；从截图视角发射射线，忽略 Trigger 和 UI |
| AvatarMove | `StartTask`, `TryStartTask`, `BeginTask` | 解析来源物理根，验证可抓取性，解算放置姿势并保存恢复状态；两参数入口允许带回玩家模式 |
| AvatarMove | `Update`, `MoveToTarget`, `ReachAndGrab`, `GrabItem` | 走近目标，右手 IK 接触 Collider；保留握持偏移并暂时停用动态物理 |
| AvatarMove | `LiftItem`, `MoveToDestination`, `ReturnToPlayer` | 抬起、携带、走向目的地；带回玩家模式会继续持有，不自动放下 |
| AvatarMove | `GetPlacementPosition` | 按真实命中点与来源 Collider bounds 底部偏移计算位置，保留原本旋转；不寻找上表面或替代落点 |
| AvatarMove | `GetDefaultDestinationPoint` | 两参数入口没有真实命中点时，使用目的地自身实体 Collider bounds 中心 X/Z 与最高 Y；无实体 Collider 时使用目的地位置 |
| AvatarMove | `ReachAndPlace`, `PlaceItem` | 伸手到已算姿势并释放，恢复父节点、尺寸与刚体，不复查稳定性 |
| AvatarMove | `RecoverStandingPose` | 恢复身体与手部，清理任务后报告完成 |
| AvatarReachPose | `Initialize`, `ReachToward`, `ResetPose` | AvatarMove 调用；在手臂 Rig 前生成身体姿势，弯腰、降低髋部，骨骼完整时使用脚部 IK |
| VisionDebugOverlay | `ShowCapture`, `ShowModelPoints`, `ShowRaycastResult`, `ShowMessage`, `SetVisible` | SceneVision 调用；显示截图、模型坐标、实际命中点和状态，不决定资格 |
| KidsRoomBuilder | `Generate`, `BuildFurniture`, `BuildToys`, `AddStationaryBody`, `AddBody` | Editor 生成器；保存房间场景/prefab，固定家具使用 Kinematic、关闭重力并 FreezeAll，玩具使用动态根刚体 |

补充字段：SceneVision 的 `TaskStatusChanged` / `LastTaskStatus` 向 VoiceManager 提供状态；AvatarMove 的 `target` / `destination` 是任务引用，通常由入口赋值，`IsBusy` / `LastTaskError` / `TaskStatusChanged` 供 SceneVision 检查与显示。`ikSpeed` 调节 IK 权重速度，`playerForwardDistance` 调节带回玩家距离，`navMeshSearchDistance` 调节站立位置搜索范围。AvatarReachPose 的 `maximumBendAngle`、`crouchLegFraction`、`poseSpeed` 调节身体姿势。Overlay 无需手动绑定公开字段；Builder 使用代码常量配置生成范围与输出路径。

验证和清理代码：

- VoiceManager 的 `TryPrepareAudio` 检查权限、Wit 配置、音频缓冲；`OnDictationError` 处理超时和连续错误；`ForceReset` 恢复语音；事件注销和 OnDisable 清理自身听写/录音使用。
- SceneVision 的 `CreateCoordinateSchema`、`ParseVisionResult`、`ReadText`、`ReadCoordinate` 检查字段类型、重复/缺失字段、长度和有限数值。Schema 要求 `[0,1000]`，解析器对超范围数值警告并 clamp，非有限值拒绝。无效 JSON 使用同一图片重试一次；网络失败不猜测坐标。`ReleaseRequest` / OnDisable 中止并释放请求，截图 finally 恢复相机状态与释放纹理。
- AvatarMove 的 `ValidateReferences` / `CheckAgent` 检查组件与 NavMesh；`SetWalkingDestination` / `TryFindWalkingPath` 查找完整路径。`RejectTask` 拒绝尚未开始的请求；`AbortTask` 取消已开始任务并恢复已抓物体；`RestoreBody` / `ClearTask` 恢复物理、IK 和任务状态。没有公共取消按钮/API，禁用组件、超时、目标失效、路径或手部可达性失败会取消，支撑稳定性不再是取消条件。
- AvatarMove 合并 Collider bounds 时只计算对象自身的实体 Collider，排除带独立 Rigidbody 的子对象；AvatarReachPose 只移除自己创建的 Rig；overlay 清理自己创建的纹理和显示对象。`Rigidbody: YES` 仅表示存在刚体，不保证可抓取。

### Unity Inspector Setup / 手动检查

1. 退出 Play Mode，打开已保存的 `Assets/Scenes/1.unity`，再重新进入 Play Mode。旧恢复场景 `Assets/_Recovery/0 (2).unity` 仍保留旧动态家具设置，不要用它验证当前修复。检查主场景的 prefab overrides：Bed、Desk、Bookshelf、ToyChest 根 Rigidbody 勾选 **Is Kinematic**，取消 **Use Gravity**，并在 Constraints 中勾选 **Freeze Position X/Y/Z** 与 **Freeze Rotation X/Y/Z**；子 Collider 非 Trigger，没有子部件 Rigidbody。墙体与已有静态 Chair/Beanbag 不必加刚体。沿父节点检查房间或家具容器，确保没有会带动整组对象的动态 Rigidbody；只勾选物体的 Static 标记不能冻结动态父节点。
2. Teddy 和其他玩具根 Rigidbody：**Is Kinematic 关闭、Use Gravity 开启**。不要给 Toys 容器重新加刚体。动态 MeshCollider 应为 Convex，或改用基本形状 Collider。
3. 展开床层级、显示 Collider，确认 Mattress/Blanket 的 BoxCollider 薄且贴合，Frame、Headboard、Footboard、Legs 分别贴合，床下空隙未被根 BoxCollider 填满。本次没有通过 Unity 画面确认拟合程度，需要人工复查。
4. VoiceManager 绑定启用的 AppDictationExperience 与 SceneVision；Meta 配置有有效 Wit 配置和麦克风权限。SceneVision 绑定实际玩家相机与 AvatarMove。
5. AvatarMove 绑定 Agent、Animator、Right Arm IK、Right Hand Target、Right Hand；IK Root/Mid/Tip/Target 与右臂匹配，Animator 含 Speed。完整身体姿势需要有效 Humanoid、启用的 RigBuilder 与手臂 Rig Layer。Player 仅带回玩家模式需要。
6. 确认地面 NavMesh 已烘焙，角色位于其上，家具附近有可接近的站立位置。
7. `Tools > Kids Room > Generate Scene` 会重建并写入 `Assets/Scenes/KidsRoom.unity` 与 `Assets/KidsRoom/KidsRoom.prefab`，不是修复手工场景的按钮。本次已修复 1.unity，不必重新生成覆盖已有布置。

Exit Play Mode and reopen the saved `Assets/Scenes/1.unity` before testing. The old recovery scene `Assets/_Recovery/0 (2).unity` retains earlier dynamic furniture settings. For the fixed furniture roots, enable Is Kinematic, disable Use Gravity, and freeze Position X/Y/Z and Rotation X/Y/Z.

### Testing / 手动验收（旧 Avatar 回归项 / Legacy Avatar Regression）

以下是待执行的 Play Mode 测试，不代表已验证通过。每次等待上一任务结束。

| 测试 | 操作 | 预期 |
|---|---|---|
| 语音识别 | 等 Listening，说 `Leon, put the brown bear on the bed`；再说不含 Leon 的背景话语 | 显示转写并发送命令；背景话语不进入 SceneVision |
| VLM 识别 | 同时看见熊和空床面，按空格隔离语音环节 | 冻结截图 O 指向熊、D 指向床面；控制台显示 JSON 与坐标 |
| 两条射线 | 对比 O/D 与世界命中标记、Collider 和根名称 | 来源是 Teddy 物理根而非 Head；目的地为床根，真实 hit.point 位于表面 |
| Teddy 抓取 | 观察接触、抬起和携带，检查 Play Mode 刚体值 | 整体移动不散开；抓取时 Kinematic、关闭重力 |
| Teddy 放床 | 让目的地射线命中床面，完成命令并观察释放后数秒 | 熊底部按真实命中点放置并恢复动态/重力，原本旋转保留，床位置和旋转不变，UI 完成；熊释放后的稳定性由物理决定 |
| 玩具放桌 | 让射线命中桌面，说 `Leon, put the toy on the table`；有歧义时用具体描述 | 放到命中的桌面位置，桌子不被碰撞推动 |
| 命中点保留 | 通过带命中点的任务入口指定目的地侧面点，检查释放位置 | 按该点与来源底部偏移计算位置，不向上寻找顶面或换到附近落点 |
| 固定房间 | 在 Play Mode 中让动态玩具碰撞床、桌子和墙体，观察对应根与房间父节点 Transform | 固定结构及其父节点位置、旋转不被碰撞改变 |
| 不稳定落点 | 指定较小、倾斜或高差明显的目的地表面，确保角色能到达放置姿势 | 不因占地、高差、斜率或占用拒绝，UI 完成；玩具释放后可能倾倒或掉落 |
| 家具拒绝 | 说 `Leon, put the bed on the table`；若 VLM 提前拒绝，再用调试器直接调用 TryStartTask，传床根或床子部件 | SceneVision 命中家具时拒绝；直接 AvatarMove 调用返回 false，不导航、不改父节点 |
| 静态目的地 | 临时水平 BoxCollider 不加刚体，通过视觉或直接任务入口传真实表面点 | 可作为目的地，来源规则不错误地应用到目的地 |
| 抓取前变化 | 接近玩具时把来源刚体改为 Kinematic | 接触时取消，不挂到手下 |
| 失败/取消 | 抓取后禁用 AvatarMove；另测没有完整 NavMesh 路径的目的地 | 取消恢复原姿势、父节点和物理；不可达路径仍报告失败 |

检查 Console 和 prefab overrides，确保其他脚本没有覆盖刚体设置。本次命令行编译不是 Unity Play Mode 验证。

### Known Limitations and Future Work / 已知限制与后续研究

已实现连续听写、Leon 文字唤醒、命令与图片请求、本地 Qwen JSON 决策、截图对应射线、非 Kinematic 来源验证、NavMesh 导航、接触抓取、身体/右臂 IK、目的地上方几何放置和错误反馈。一次执行一个搬运任务。

限制：有效 JSON 和动态刚体不证明视觉意图正确；遮挡与模型选点错误仍会失败。截图视角固定，但物体可能在推理等待时移动。家具误配为动态仍满足来源规则。无刚体静态子节点不会自动解析语义父级。放置直接使用目的地命中点，不寻找上表面或替代落点，也不会验证完整支撑、表面平整度、斜率或碰撞占用；命中侧面时也沿用该点的高度。任务完成表示已释放，不能保证玩具随后稳定，玩具可能倾倒、掉落或与其他物体发生碰撞。导航、抓取资格和手部可达性仍有限制。当前不是通用堆叠、插入或容器操作系统。语音/视觉存在网络与推理延迟。没有真实机器人控制接口。

计划而非已实现：眼动/gaze correction、主动协助/proactive behavior、实验记录与评价指标、更多操作任务。以后如需区分动态非玩具物体，可增加轻量 Pickable 标记；本次没有引入。

Gaze correction, proactive assistance, experiment logging/metrics, and additional manipulation tasks are future work, not present capabilities.
