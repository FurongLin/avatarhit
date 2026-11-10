实验 CSV 保存目录

本目录按运行模式保存记录：
Debug/：调试记录。
Experiment/：正式实验记录。
Analysis/condition_dashboard.html：固定的交互图表入口。
打包后的程序使用应用 persistentDataPath 下相同的 ExperimentData 目录结构。

选择不同模式时会关闭旧日志，并在对应目录建立新会话，避免一份日志混入两种模式。
历史混合会话已按事件边界拆分；分目录内保留原文件名、session_id 和 event_id。

同一次会话只保存两个英文表头的数据文件，参与者编号和时间戳相同：
*_events.csv：事件、语音、状态采样、选物过程及失败原因。
*_commands.csv：每次任务的完成状态、耗时和计数汇总。
不再生成 *_events_中文注释.csv、*_commands_中文注释.csv 数据副本。

header_translation.csv：所有会话共用的一份表头中英文对照表，不包含任何实验数据。
file_type：对应 events 或 commands 文件。
column_index：该字段在对应数据文件中的列号，从 1 开始。
english_title：英文表头；chinese_title：中文含义。
后续运行沿用这一份对照表；字段变化时更新，不按会话重复创建。

这次完整实验的文件前缀：P01_20261110_164626_859，正式任务在 Experiment/，开头调试任务在 Debug/。
原有数据行内容保持不变。

后续每个任务结束并保存后，Unity 自动更新 Analysis/condition_dashboard.html。
直接打开同一个 HTML，或在浏览器按 F5 刷新，即可查看最新已保存任务，无需手动生成。
正在进行的任务结束后才纳入统计。手动复制 CSV 不会触发 Unity 的自动更新。
Analysis/.cache 只存精简的事件详情缓存；统计数值始终从原始 commands.csv 读取。
