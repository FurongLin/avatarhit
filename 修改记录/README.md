# 修改记录目录

[返回项目介绍](../项目介绍.md) · [返回文档索引](../项目文档索引.md)

修改说明、源码快照、补丁和修改过程日志统一放在本目录。以下按日期列出阅读入口；同一天内不代表执行先后顺序。历史内容和验证结论仅对应当时版本，当前行为需结合源码与主场景核对。

## 2026-11-10

| 主题 | 记录 |
| --- | --- |
| 条件后问卷、最终比较与网页开放题 | [修改说明](2026-11-10_Questionnaire/CHANGELOG_CN.md) |
| 文档整理、介绍入口恢复 | [整理说明与移动清单](2026-11-10_文档整理.md) |
| Debug / Experiment 日志分目录、自动更新报告 | [修改说明](2026-11-10_SplitLogsAutoDashboard/修改说明.txt) |
| 英文 CSV 与共享中英文表头对照 | [修改说明](2026-11-10_CsvHeaderOnly/修改说明.txt) |
| 条件比较离线报告 | [修改说明](2026-11-10_ConditionDashboard/修改说明.txt) |
| CSV 归档与失败闪回诊断 | [修改说明](2026-11-10_CsvArchiveAndFailureDiagnosis/CHANGELOG_CN.txt) |
| 下放受阻时直接释放 | [修改说明](2026-11-10_DirectDrop/CHANGELOG_CN.txt) |
| 无人机高位飞行与绳索抓放 | [修改说明](2026-11-10_DroneOverhead/CHANGELOG_CN.txt) |
| 纠正精度与后墙 VLM 面板 | [修改说明](2026-11-10_PrecisionAndRearWallUI/CHANGELOG_CN.txt) |
| 纠正执行与手持玩具空间参照 | [修改说明](2026-11-10_CorrectionExecution_HeldToy/CHANGELOG_CN.txt) |
| 面对面方向提示 | [修改说明](2026-11-10_VLM_FaceToFace/CHANGELOG_CN.txt) |
| 截图时刻的方向提示 | [修改说明](2026-11-10_VLM_DirectionPrompt/CHANGELOG_CN.txt) |

## 2026-11-09

| 主题 | 记录 |
| --- | --- |
| User 自动落地修复 | [修改说明](2026-11-09_UserStationary/CHANGELOG_CN.txt) |
| 站位空区与玩具前移 | [修改说明](2026-11-09_UserStandingArea/CHANGELOG_CN.txt) |
| 自然混排与红线边界 | [修改说明](2026-11-09_NaturalLayout/CHANGELOG_CN.txt) |
| 颜色与大小混排 | [修改说明](2026-11-09_ToyMix/CHANGELOG_CN.txt) |
| 同类玩具分组与 Experiment 介绍 | [修改说明](2026-11-09_ToyClusters_ExperimentIntro/CHANGELOG_CN.txt) |
| Teddy (4) 确认与用户站位恢复 | [修改记录](2026-11-09_Teddy4确认修复与用户站位恢复.md) |
| 手柄按键与手势并用恢复 | [修改记录](2026-11-09_手柄按键与手势并用恢复.md) |
| 大范围指向与精确纠正 | [修改记录](2026-11-09_大范围指向与精确纠正.md) |
| Experiment 顺序引导流程 | [修改记录](2026-11-09_Experiment顺序引导流程.md) |
| 界面模式与指向选区显示 | [修改记录](2026-11-09_界面模式与指向选区显示.md) |

该日另保留 [Experiment Play Mode 崩溃日志](2026-11-09_Experiment_PlayMode崩溃.log)。

## 更早记录

| 日期 | 记录 |
| --- | --- |
| 2026-11-07 | [实验流程与日志调整](2026-11-07_实验流程与日志调整.md) |
| 2026-11-05 | [射线与视觉模型协同策略](修改记录_2026-11-05.md) |
| 2026-11-04 | [三个纠正条件、菜单和日志](修改记录_2026-11-04.md) |
| 2026-10-29 | [交互策略与诊断](修改记录_2026-10-29.md) |

## 归档约定

- 2026-11-10 已将根目录的 3 份历史 Markdown 移至本目录，15 份修改摘要 `.log` 移至各自的日期主题子目录，保留原文件名。
- 旧说明中“根目录日志”指当时的保存位置，现可在该说明所在目录找到同名日志。历史源码和打包脚本保留原样；重新使用脚本前应将日志输出路径改到本目录内。
- 新增记录沿用日期主题命名，并更新此目录。参与者数据继续保存在 `ExperimentData/`，不属于修改记录。
