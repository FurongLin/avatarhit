实验 CSV 保存目录

现有实验记录已集中归档到本目录。以后 Unity Editor 中运行实验，也会自动写入这里。
打包后的程序写入应用 persistentDataPath 下的 ExperimentData 文件夹。

同一次会话只保存两个英文表头的数据文件，参与者编号和时间戳相同：
*_events.csv：事件、语音、状态采样、选物过程及失败原因。
*_commands.csv：每次任务的完成状态、耗时和计数汇总。
不再生成 *_events_中文注释.csv、*_commands_中文注释.csv 数据副本。

header_translation.csv：所有会话共用的一份表头中英文对照表，不包含任何实验数据。
file_type：对应 events 或 commands 文件。
column_index：该字段在对应数据文件中的列号，从 1 开始。
english_title：英文表头；chinese_title：中文含义。
后续运行沿用这一份对照表；字段变化时更新，不按会话重复创建。

本次完整实验的文件前缀：P01_20261110_164626_859。
原始数据内容与文件名保持不变。
