# 2026-11-09：Experiment 顺序引导流程

## 用户要求

- Experiment 在开头介绍全部实验条件。
- 参与者不选择条件，直接按既定顺序进行。
- 中间自动切换条件，并介绍新条件的操作方法。
- 运行时 UI 继续使用英文；本文用中文说明。

## 当前流程

1. Play 入口仍为 Debug / Experiment。
2. Debug 保留手动选择条件、语音和 VLM 调试 UI。
3. Experiment 首先显示 Welcome to the experiment，解释实验目标、顺序和自动切换方式；启用指向选区时，同时解释绿色地面圆圈的使用方法。
4. 依次显示每个条件的 How to operate 介绍，按 Continue 翻页，最后按 Begin experiment。
5. 自动进入第一条件的操作说明，按 Start 开始。启用旧的停留选择手势时，第一次需要的手势练习在说明后进行一次。
6. 同一条件内每个试次结束后仍按 Continue 开始下一试次。
7. 每组最后一次完成后，自动应用下一条件的输入 / 纠错方式并显示它的操作说明；不再经过条件选择菜单或独立的休息 Continue 页。`breakSeconds` 仍有效：下一条件的 Start 至少等待这段时间才可按。
8. 全部条件完成后显示 Experiment complete，只提供 Finish。不会自动重开已完成条件。

## 实现与日志

- `Assets/script/UserStudy.cs`：新增总介绍与完成阶段；Experiment 顺序在进入时固定、去重并过滤无效条件，支持全部六种条件，Debug 菜单仍最多四项。
- 总介绍只是预览，不调用 `Choose`，不会误开条件、增加条件轮数或复位玩具。每个条件实际开始时才记录 `condition_start`。
- 组间切换延后到机器人完成事件返回后的下一帧执行，期间不接收任务输入。这样上一条件尚未返回的纠错回调仍使用原有反馈方式，不会因为新条件已生效而误说话或把旧事件记到新条件。
- Experiment 每次从入口开始都清空本轮完成数；Debug 的继续 / 重做操作不作为正式实验进度。CSV 中原有 `run` 仍随同一条件实际开始递增。
- 任务中 End experiment 需要二次确认。确认后当前未完成试次记录 `abandoned`，已完成日志保留；之后再次选择 Experiment 从第一条件开始。
- `BeginCommand` 恢复 HUD 的实际可见状态，保证 End experiment / Menu 和 Post-hoc 的 Right 结果确认按钮可操作；任务中的标题 / 状态文字按 Experiment 设置隐藏。
- 所有介绍页只允许阅读和操作面板，`AcceptsCommands` 仍仅在正式试次中为真。
- 新增事件：`experiment_introduction`、`experiment_condition_introduction`、`experiment_start`、`condition_transition`、`experiment_complete`、`experiment_exit`。总介绍与完成阶段的事件不填充条件 / 试次列；条件说明和实际试次保留对应条件归属。
- `StudyUISettings.Texts` 新增 Guided experiment 分组，集中设置英文总介绍、条件预览标题、组间提示、结束页和退出确认。已有每条件操作说明继续复用。
- 修正预览其他条件时的任务占位符：`Fill(text, about)` 根据 `about` 查找任务；开头的条件预览隐藏 `{next}`，避免混入当前条件的任务。

## 验证范围

- `dotnet build Assembly-CSharp.csproj --no-restore --verbosity quiet` 编译通过，0 个警告、0 个错误。
- 核对了 Experiment 入口、介绍翻页、按顺序切换、全部完成、主动退出、Debug 选择和结果确认路径。
- 已通过当前场景的 Play Mode UI 检查：Experiment 总介绍 → 三个条件各自的英文介绍 → Begin experiment → 自动进入第一条件的 Start 页面。文字与按钮完整显示，过程中没有条件选择菜单。
- 当前文件夹的 `P01_20261109_124947_749_events.csv` 确认了三条条件介绍事件、随后一次 `condition_start=Post-hoc` 和 `command_start`；介绍阶段条件 / 试次列为空。该会话属于本次 UI 检查，没有真实搬运任务，不应作为正式被试数据。
- 点击第一条件的 Start 后，Unity 发生原生崩溃。崩溃前 Meta / OpenXR 日志多次出现 `XR_ERROR_ACTIONSET_NOT_ATTACHED`，最后出现 `xrCreateReferenceSpace: XR_ERROR_LIMIT_REACHED`；调用栈停在 Game View 相机渲染。现有证据不足以断定崩溃与本次代码修改的因果关系。
- 崩溃日志节选保存为 [2026-11-09_Experiment_PlayMode崩溃.log](2026-11-09_Experiment_PlayMode崩溃.log)。完整 Editor 日志和崩溃前的场景备份保存在 `tmp/experiment-recovery-20261109-1250/`，并已重新启动编辑器。
- Unity 恢复机制另外将崩溃前未保存的场景备份保存在 `Assets/_Recovery/0 (17).unity`；保留该文件供恢复编辑状态。
- 已观察到 Unity 重新打开项目和 `1` 场景，编辑器已退出 Play Mode。
- 完整日志表明，读取介绍期间就已累积数千次 `OnAppSpaceChange`，先于第一次任务输入启用；较早调用栈显示 `OVRManager.Update` 经跟踪原点 setter 调用 `XRInputSubsystem.TrySetTrackingOriginMode`。这支持参考空间反复重设这一排查方向，但没有改动 XR 配置或 SDK。
- 未完成真实机器人任务、组间切换、组间等待、退出确认和头显操作的运行验证；这些路径目前经过代码核对与编译检查。
