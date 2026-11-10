# 条件后问卷、最终比较与网页开放题（2026-11-10）

## 原因与范围

按用户附件实现 Human–Drone Interaction Questionnaire，并按后续要求将最终开放题留在网页填写。条件后问卷使用统一的 1–7 认同程度说明及指定的 12 条英文陈述；没有认知工作负荷题或 NASA-TLX。

保留已有暂存和未暂存修改。本次没有修改主场景、无人机搬运执行、SceneVision 纠正机制、三个纠正条件的停止 / 转向 / 反馈规则或视觉后端配置。

## 实现

- `UserStudy.cs`：Experiment 中每个纠正条件全部试次完成后，下一帧显示条件问卷；12 项答全并成功保存后才转到下一条件。三个条件的问卷全部保存后显示最终比较题。Debug 保留原调试流程。重新开始 Experiment 建立新的日志会话，问卷的参与者和条件元数据固定在打开时。
- `StudyQuestionnaireData.cs`：精确的 T1–F3、Q1–Q5、七级标签、答案完整性及独立 CSV 保存。先写同目录临时文件，再重命名；失败可重试，成功后答案冻结，重复提交不新增完成记录。
- `StudyQuestionnairePanel.cs` / `StudyPanel.cs`：复用现有手柄射线、手指触摸与鼠标输入。条件问卷每页三行、每行七项，共四页；显示进度、选中高亮、前后页和不可跳过的提交按钮。最终四道比较选择题分两页。没有头显键盘。
- `StudyQuestionnaireWeb.cs` / Resources 模板：Q1–Q4 完成后打开同机浏览器的 Q5 页面，非空文本必填，上限 4,000 字符。仅绑定随机本机回环端口；HTTP 工作线程只收取数据，Unity 主线程实际保存。浏览器收到 CSV 成功回执后才显示完成；失败保留文本并可重试。切到浏览器时暂时启用后台运行，关闭时恢复。
- `VoiceManager.cs`：问卷阶段暂停任务录音、异步命令转写、模拟命令与手动键盘输入，保留面板交互；提交后等扳机释放再恢复。不会用 AskAtStart 重开模式菜单。
- 扩展共享 `header_translation.csv` 的问卷字段，并让事件日志追加失败不阻断已保存问卷的后续流程。

## 数据位置

Editor 默认：`ExperimentData/Experiment/Questionnaires/`。构建版根目录为 `Application.persistentDataPath`；沿用 `logFolder` 配置。每份已完成问卷一个 UTF-8 BOM CSV，每题一行。正常三条件会话产生三份 12 行表与一份 5 行比较表，共 41 条回答。最终比较表在网页 Q5 保存成功后生成，不会把缺失文本作为零分或已完成回答。

22 列保存版本、匿名编号、会话、运行模式、问卷唯一编号、条件及体验顺序、题号 / 类别 / 原文、评分 / 选项 / 自由文本与 UTC 时间。没有参与者姓名、录音或密钥。

## 验证范围

- 全项目 C#：Unity 6000.3.8f1 自带 Roslyn，使用现有主项目 Bee response file 的实际 Unity / Meta 引用和编译条件，加入新增源码后编译成功，零错误。输出放在独立 `tmp/questionnaire-20261110/`；这不等于原 Editor 的资源导入完成。
- 数据层：真实当前源码的独立 C# 回归，30 项通过，含完整性、元数据固定、各条件分离、22 列、UTF-8 / 特殊字符、原子保存、失败重试和幂等提交。
- 网页层：真实 HttpListener 与 CSV 源码的本机 HTTP 回归，20 项通过，含必答、并发、保存失败回执、重试、Unicode、重复提交及端口清理。只有 Unity API 外壳使用替身；未据此宣称实际 Link 验证。
- Unity UI：独立临时 Unity 6000.3.8f1 工程的真实 Play Mode 验证，42 项通过、0 失败。合成 Input System 鼠标事件经过实际 StudyPanel.Update 和自然按钮延迟，覆盖选择 / 改选、分页保留、未完成禁交、保存失败解锁、重复提交拦截、最终四道选择题与网页交接。所有题页的文本矩形、按钮尺寸及屏幕边界通过，四张截图已目视检查。仅 HandGestureInput.GetIndexTips 和 OVRManager.instance / isUserPresent 使用替身，没有据此宣称 XR 或主场景集成通过。被测 StudyPanel 与最终版本仅文件首注释不同，运行代码一致。
- 独立验证工程首次启动时遇到测试工程 BOM / 内置 VR 模块配置问题，已在临时工程修正；产品源码没有因此改变。最终运行日志还记录一条 Unity Editor Search 自身启动异常，独立 UI 验证仍完成 42/0 并退出，原始日志保留在 `validation/`。

原工程 Editor 的基础健康接口可达，但主线程状态 / 自动 tick 请求持续超时，当前原生窗口控制管道不可用；没有关闭或重启原 Editor，以保留其状态。本次未完成主场景 Play Mode、XR Simulator、真实 Quest / Link、真实麦克风和手部追踪验收。网页步骤面向 PC Editor / Link 同机浏览器；Quest standalone 未验证。

## 手工验收

详见根目录 `实验后问卷_项目定制.md` 的操作验证步骤。建议使用独立测试编号和临时 logFolder，按三个条件完成任务，检查问卷期间无人机输入被暂停、CSV 逐份保存、四道比较题后打开网页、Q5 非空提交后显示完成，并在实际 Link 环境验证摘下头显后仍可保存。
