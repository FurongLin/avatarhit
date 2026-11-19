# Codex 项目说明

本文件适用于整个仓库。与用户默认用中文沟通；代码标识符沿用现有英文命名，参与者运行时界面保持英文。以下项目状态于 2026-11-10 静态核对；用户要求改变行为时，同步更新相关实现和说明。

## 项目与环境

- 这是 Unity VR/MR 语音与视觉交互实验项目：参与者用语音、指向和手势，让夹爪无人机将玩具搬到指定箱子，并比较不同纠正条件。
- Unity 版本为 `6000.3.8f1`，以 `ProjectSettings/ProjectVersion.txt` 为准。使用 URP、Meta XR SDK、OpenXR；依赖版本以 `Packages/manifest.json` 和 `Packages/packages-lock.json` 为准。
- 主实验场景是 `Assets/Scenes/1.unity`，也是 `ProjectSettings/EditorBuildSettings.asset` 中首个启用场景。`SampleScene`、`KidsRoom` 和 `Assets/_Recovery/` 中的文件不能当成主场景。
- 场景序列化值、C# 字段默认值和 Play Mode 运行时覆盖值可能不同。描述参数时说明来源，修改前检查实际使用的配置。

## 文档入口与事实核对

- 先看 [项目文档索引.md](项目文档索引.md)，再按任务阅读 [PROJECT_GUIDE_CN_EN.md](PROJECT_GUIDE_CN_EN.md)、[识图策略_VLM.md](识图策略_VLM.md) 或 [实验日志字段中文说明.md](实验日志字段中文说明.md) 的相关部分。给用户阅读的中英文介绍 PDF 从 [项目介绍.md](项目介绍.md) 进入。
- `修改记录/` 保留按日期组织的修改说明、源码快照、补丁和验证结果，入口为 [修改记录/README.md](修改记录/README.md)。需要单独归档的说明与过程日志放在该目录；重跑历史打包脚本前检查输出路径。只阅读与当前任务有关的记录；历史源码副本不是当前实现。
- 以当前源码、主场景和相关最新修改记录核对实际行为。主指南中的旧日志目录、中文 CSV 副本、VLM 面板位置等描述已有后续变更，不能直接照搬。
- 历史测试结论只对当时版本和测试环境有效，不代表当前改动已经通过验证。

## 代码定位

业务 C# 脚本位于 `Assets/script/`，注意目录名是小写单数。

| 位置 | 职责 |
| --- | --- |
| `Assets/script/VoiceManager.cs`、`WhisperSpeechInput.cs` | 输入模式、语音命令协调、录音、按住说话、本地语音识别请求 |
| `Assets/script/HandGestureInput.cs`、`PanelPointers.cs` | 手部追踪、指向、手柄与手势并行输入、实验面板交互 |
| `Assets/script/SceneVision.cs` | 视觉任务主流程与状态；`SceneVision` 是跨文件的 partial 类 |
| `Assets/script/SceneVisionModel.cs`、`SceneVisionCapture.cs` | Gemini/Ollama 通信、截图、坐标转换与定位 |
| `Assets/script/SceneVisionGestures.cs`、`SceneVisionCorrections.cs`、`SceneVisionShowing.cs` | 手势任务、纠正与暂停、候选展示和确认 |
| `Assets/script/DroneMove.cs`、`RobotTaskRunner.cs`、`ClawDrone.cs` | 无人机任务执行接口、搬运、飞行、夹爪与绳索 |
| `Assets/script/RobotGraspGeometry.cs`、`SelectAsWhole.cs` | 抓取几何与物体整体识别 |
| `Assets/script/UserStudy.cs` | Debug/Experiment、实验条件顺序、试次、指标与 CSV |
| `Assets/script/UserStudyTaskTrace.cs`、`StudyTaskTrace.cs`、`SceneVisionInputTrace.cs` | 每次尝试的任务、规范用户输入、模型上下文与实际执行轨迹；只观察，不向感知提供预设目标 |
| `Assets/script/StudyUISettings.cs`、`StudyPanel.cs`、`DroneDialogUI.cs`、`VisionDebugOverlay.cs` | 实验文本、面板、无人机对话与视觉调试显示 |
| `Assets/script/StudyDashboardReport.cs`、`Assets/Resources/StudyDashboardTemplate.txt` | 根据实验日志生成离线 HTML 报告 |
| `Assets/Editor/` | 无人机接入、场景布局、碰撞体、实验设置及 Whisper 的编辑器工具 |
| `WhisperServer/whisper_server.py` | 本地 Python 语音识别服务 |

修改 `SceneVision` 前检查涉及的 partial 文件，避免只修正初始命令流程而遗漏纠正、手势或候选确认流程。

## 运行与验证

- 使用项目指定的 Unity 版本打开工程，进入 `Assets/Scenes/1.unity`。持久化的场景和 Inspector 修改在退出 Play Mode 后进行并保存。
- 当前主场景使用 Whisper、按住说话和启动时选择输入模式。按住任一手柄扳机或键盘 `F8` 说话，松开结束；面板上的扳机点击与语音录音有各自处理逻辑。
- 默认三个纠正条件为事后纠正、过程中无反馈纠正、过程中有反馈纠正；旧的 Voice、Gesture、Voice + Gesture 条件仍保留。修改实验流程时核对各条件的差异。
- Whisper 按需要自动启动；可用 `Tools/Voice/Whisper Server Status` 查看状态，`Tools/Voice/Stop Whisper Server` 停止。默认健康检查为 `http://127.0.0.1:8970/health`。
- 必须手动启动语音服务时，从项目根目录运行 `py WhisperServer/whisper_server.py --model small.en --port 8970`。依赖包括 `numpy` 和 `faster-whisper`；先检查现有 Python 环境。
- 视觉后端同时支持 Ollama 与 Gemini。检查 `SceneVisionModel.cs`、主场景和运行时 Study UI Settings，确认当前使用的后端、模型和服务器；不要用代码默认模型替换已保存的实验配置。
- C# 或场景改动应检查 Unity 编译错误，再针对受影响路径验证。涉及交互时覆盖必要的初始命令、纠正、确认、取消和条件切换；涉及日志时检查实际输出及报告。
- 每次调试先在 Edit Mode 编译并确认无编译错误，再进入 Play Mode；用户已明确要求先编译。发生崩溃 / 重开后重新确认编译状态，不能把未返回的编译请求视为成功。
- 未发现统一的项目级测试入口。`tmp/` 和修改记录中的独立回归程序可作为线索，使用前确认其是否覆盖当前代码；不要把普通 `dotnet build` 当成 Unity 编译或 XR 验证的替代。
- 报告验证时区分静态检查、Unity 编译、Edit Mode、Play Mode、XR Simulator 和真实 Quest。未运行的检查明确注明，模拟输入不能证明真实麦克风或手部追踪正常。

## 实验语义与数据

- 纠正条件的停止时机、是否转向和是否给反馈是实验变量。修改共享逻辑时，核对是否意外改变其他条件。
- 预设目标用于实验指标，不能泄露给目标选择流程。初始选择错误、最终正确性、模型实际命中与候选估计执行应保持可区分；缺失的正确性标签不能当作错误或零分。
- 新日志按 `trial_uid` 区分每次尝试，以 `user_input` 保存最终转写 / 键入原文，以 `input_id` 关联后续处理；`input_signal` 不冒充用户话语。实际执行看 `selection_trace` / `selection_history_json`，最终看 `final_*`；纠正意图与放回动作不覆盖最后任务选择。旧数据不补造缺失原话或结果，详见 [TaskTrace 修改记录](修改记录/2026-11-17_TaskTrace/README.md)。
- VLM 的方向提示、用户与机器人位姿应对应截图时刻；不能用模型返回时的新姿态解释旧截图。纠正中的描述和明确箱号应以当前用户输入及有效上下文核对。
- 当前默认日志根目录为 `ExperimentData/`，Debug 与 Experiment 分目录保存。Editor 相对项目目录，构建版相对 `Application.persistentDataPath`；`logFolder` 可配置，旧值 `.` 和空值会映射到默认目录。
- 每会话保存英文表头的 `*_events.csv` 和 `*_commands.csv`，CSV 为数据依据；同名 `.xlsx` 阅读版仅按标题设置列宽，正文不参与撑宽。试次表在汇总后后台更新，事件表在会话完成 / 退出 / 关闭时后台导出；Excel 异常不得影响 CSV。表头对照只保留 `events_header_translation.xlsx` / `commands_header_translation.xlsx` 两份横向中英标题表，旧版对照 CSV 不再生成；问卷字段说明见主文档，不生成整份中文数据副本。
- 事件日志以任务、纠正、确认、失败和问卷为核心；普通状态每 2 秒采样且不带全场景玩具 JSON，玩具快照仅在任务起止、失败或布局快照事件记录视锥内可搬玩具根及当前任务目标。视锥内不等于无遮挡。80 MB 后停止状态 / 玩具快照，90 MB 后停止指定可选诊断；关键事件始终保留，100 MB 为常规会话体积目标。历史 events 精简前须完整压缩归档并核对关键事件，不能直接丢弃唯一原件。
- 默认报告位于 `ExperimentData/Analysis/condition_dashboard.html`，同一离线页面顶部提供中文 / English 切换并记住语言偏好；切换保留筛选与展开状态，原始话语和回答不翻译。指标以 commands CSV 为准，事件时间线使用 `Analysis/.cache` 中的精简缓存；问卷读取已提交的 `Questionnaires/*_questionnaire.csv`，保存任务或问卷后更新报告，缺失 / 损坏问卷不能当零分。报告生成异常不能阻止 CSV 保存。
- `ExperimentData/`、`StudyLogs/` 和其他真实实验输出属于本地数据。不要将参与者数据、录音、密钥或临时生成物顺手纳入提交；验证所需的临时结果使用独立目录。
- Gemini 密钥通过已忽略的 `UserSettings/GeminiApiKey.txt` 或 `GEMINI_API_KEY` 提供，不写入源码、场景、文档或日志。

## Unity 修改约定

- 开始前检查 `git status` 和相关 diff，保留现有已暂存与未暂存改动，只修改当前任务需要的文件。
- 保留 `.meta` 文件及 GUID，重命名或移动 Unity 资源时同步处理对应 `.meta`。不要随意改写场景中的 fileID、脚本引用或批量重新序列化场景。
- 保持现有 C# 风格。更改序列化字段名时处理旧场景兼容性；不要只改字段默认值就宣称已有场景配置已更新。
- `Library/`、`Temp/`、`obj/`、`Logs/` 以及 Unity 生成的 `.csproj`、`.slnx` 是缓存或生成物，通常不作为功能修改目标。
- `Assets/_Recovery/`、`tmp/`、`output/` 和 `修改记录/` 可能保存恢复场景、调试证据或历史产物；不因其看起来临时就批量删除。搜索源码时排除缓存和历史副本，避免误改备份。

## Unity / XR 专项技能

实际操作 Unity 或 XR 时，按任务读取 `.codex/skills/` 中相关 `SKILL.md`，无需每次读完所有技能：

- 开发、编译与 Play Mode：`meta-xr-operator-unity-cli-workflow`。
- XR 环境与控制：`meta-xr-operator`；坐标换算：`meta-xr-operator-coordinates`。
- 手部追踪：`meta-xr-operator-hand-tracking`；抓取、按压和持物分别参考对应的 `interaction-grab`、`interaction-poke`、`grabbed-objects` 技能。
- Quest 真机与交互验证：`meta-xr-operator-unity-meta-quest`、`meta-xr-operator-unity-test-mechanics`。

技能文件存在不代表当前会话已连接相应工具；先确认工具可用，再报告实际操作结果。

## 文档维护与交付

- 行为或配置发生实质变化时，更新相关主文档。用户明确要求记录或实验数据确有单独追溯需求时，再在 `修改记录/` 保存日期、原因和验证范围。日常改动在交付说明中概述即可。
- 完成后简要说明改了什么、检查结果及尚未验证的部分。本文件保持精简；模型名、服务器地址、面板坐标等易变细节以当前配置为准。
