# 游戏服暂停诊断

在游戏服所在机器上运行，使用运行游戏服的账号。只采集目标 .NET 进程的运行时事件和网络探针事件。其余 PID 只采集进程 CPU 与工作集。

```powershell
dotnet run -c Release --project tools/ServerPauseMonitor -- $gamePid 120 $newDirectory $loginPid $driverPid $mysqlPid
```

前两个参数是游戏服 PID 和采集秒数。输出目录需要是新目录，后面的进程 PID 都可省略。要提前结束，在输出目录创建名为 `stop` 的文件，等采集器退出再关闭服务器。退出码 1 表示采集不完整或出现错误，检查控制台的丢失事件数及网络探针计数。

各 CSV 的时间戳使用本机 Stopwatch 计数。用两个计数之差乘 1000 再除以频率得到毫秒数。`clock.txt` 依次记录参考计数、近似 UTC 时间、计数频率、逻辑处理器数和游戏服 PID。

| 文件 | 读法 |
| --- | --- |
| collections.csv | 一次回收开始时的编号、代数、触发原因和类型 |
| pauses.csv | 从运行时请求挂起到恢复完成的时间，包含等待线程挂起和恢复的开销。只关联区间内开始的回收，背景回收的后续暂停可能没有编号。区间不完整时中间计数为 0 |
| loops.csv | 非负编号为网络工作线程，记录探针从投递到执行的延迟。编号 -1 为采样回调间隔，正常约 50 ms。整进程暂停时采样器也可能停顿 |
| cpu.csv | 每个 PID 约每 200 ms 采样一次。hostPercent 为进程消耗的 CPU 时间占机器总计算时间的比例，工作集单位为字节 |

先按计数区间对齐请求延迟、运行时暂停和采样回调间隔。多个区间可能重叠，不要将各段最大值相加。网络探针只覆盖 DotNetty 工作线程，不包含内核网络传输或客户端等待。

## 压测客户端

把同目录的 `ClientThreadPoolProbe.cs` 链接到 .NET 8 压测客户端，在入口使用 `using var probe = new ClientThreadPoolProbe();`，让其生命周期覆盖整轮测试。另开采集器，指定独立输出目录，客户端退出前先停止采集。

```powershell
dotnet run -c Release --project tools/ServerPauseMonitor -- --client $driverPid 120 $clientDirectory
```

客户端模式下，`loops.csv` 的 -1 行为独立线程的采样间隔，目标约 20 ms。其他编号为执行探针的托管线程 ID，延迟是投递到线程池至回调执行的时间。它反映线程池整体调度情况，不能直接当成单个套接字回调的排队时间。
