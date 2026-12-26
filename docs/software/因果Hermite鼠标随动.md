# 鼠标随动：基于后向差分切线的因果分段三次 Hermite Spline

英文名称：Causal Piecewise Cubic Hermite Spline with Backward-Difference Tangents。

## 上位机使用

在现有轨迹模式中选择 **Spline1**，启用鼠标随动后拖动鼠标。按下左键时锁存起点，随后按“随动采样 ms”设置的周期读取鼠标当前位置；设置保存在设备配置中，范围为 20–2000 ms、步进 20 ms，默认 100 ms。该周期须匹配 PMAC 固定的 `TM20` 输出节拍。

Spline 不再按每个 `MouseMove` 事件提交点，也不估算鼠标速度。每次定时采样读取当时的最新坐标；相邻有效点立即生成一段因果 Hermite 曲线。段的目标速度为该段数值弧长除以采样周期，段内按弧长匀速取样，段间允许速度跳变。近重合坐标会被忽略。松开左键立即取消剩余轨迹；按住但鼠标停住时，平台继续执行已采样轨迹，走到末端后等待新点。

PVT 模式继续使用原有鼠标事件输入和画速估算；旧的 `Begin` / `BeginPath` 几何兼容入口及文件绘图的离线 Spline 规划也不使用此在线算法。

## 几何定义

统一采用“以 Pi 为终点”的编号：

```text
hi = |Pi - P(i-1)|
ui = u(i-1) + hi
Di = (Pi - P(i-1)) / hi
当前段：P(i-1) → Pi，参数长度 hi
```

若改写成 `Pi → P(i+1)`，该段参数长度应写成 `h(i+1)`。`u` 是累计输入弦长，不是 X、采样序号、时间，也不是平滑后曲线的精确弧长。

`CausalHermiteSpline.AddPoint` 只保存上一个接受点、累计参数和历史切线。首次输入返回 null，第二点到达时取 `D0=D1`，因此第一段严格退化为直线。距离小于 epsilon 的点直接忽略，不改变历史状态；独立算法默认 epsilon=1e-6，上位机采用原有 0.0001 mm 接受阈值。

`CausalHermiteSegment` 是不可变空间段，提供：

| 接口 | 含义 |
| --- | --- |
| `At(s)` | s∈[0,1] 的二维位置 |
| `DerivativeS(s)` | 对局部参数 s 求导，端点为 hD0、hD1 |
| `DerivativeU(s)` | 对累计参数 u 求导，端点为 D0、D1 |
| `Sample(sampleCount)` | 均匀 s 采样，数量包括两个端点，至少为 2 |
| `HasStationaryPoint` / `StationaryParameter` | 内部零导数点及其参数，用于追加采样检查点 |
| `SecondDerivativeS(s)` | 二阶空间导数 |

相邻段共享同一个 `Di`，故对共同参数 u 保证位置和一阶导数连续；不同长度段的局部 s 导数不能直接比较。该保证属于空间参数曲线，不等同于按秒计算的伺服速度连续，也不保证加速度连续。

独立调用示例：

```csharp
var spline = new CausalHermiteSpline();
spline.AddPoint(new MotionPoint(0, 0)); // 缓存 P0
var first = spline.AddPoint(new MotionPoint(1, 0));
var second = spline.AddPoint(new MotionPoint(1, 1));
IList<MotionPoint> sampled = second.Sample(21); // 含两个端点
MotionPoint tangent = second.DerivativeU(0);  // (1, 0)
```

要求的函数形式提供为：

```csharp
IList<MotionPoint> samples = CausalHermiteSpline.HermiteSegment(
    p0, p1, d0, d1, h, sampleCount);
```

## 弧长随动

`HermiteArcLengthTable` 默认分成 512 个区间密集采样，累加弦长并用二分查找、线性插值反查 s。可指定更多区间提高精度。这是数值近似，不是解析弧长或严格恒速保证。

`CausalHermiteFollower` 提供独立的按距离消费接口，适用于控制器另行管理速度、加速度的情况：

```csharp
var follower = new CausalHermiteFollower();
follower.AddPoint(new MotionPoint(0, 0));
// 鼠标回调，每次只传当前已收到的点：
follower.AddPoint(new MotionPoint(1, 0));
follower.AddPoint(new MotionPoint(1, 1));
// 控制周期回调，vf=2 mm/s，dt=20 ms：
MotionPoint target = follower.Advance(2.0, 0.020);
```

一次前进跨越段界时，剩余距离继续用于下一段。缓冲用尽时停在最后已收到的端点，不外推，也不累积未消费距离；恢复输入后不会补走停顿期间的距离。`Reset` 开始新笔画。这些接口需在同一线程调用或由调用方同步。

## 实际下发与边界

上位机保留已有 PMAC `SPLINE1 / TM20` 流。实时入口使用 `ContinuousSplineSampler` 和一份 `UniformSplineStream` 历史。每个 20 ms 输出周期按当前 Hermite 段的弧长速度前进；若在一个周期内越过段界，剩余时间按下一段的新速度继续前进。段界不做速度连续化，因此速度指令可跳变。PMAC 的均匀 B 样条会再次平滑离散控制点，实际机械速度不保证在段界瞬时跳变或等于该段目标速度。

每个 Hermite 段的弧长表默认用 512 个区间近似；段曲线另按空间参数分成 32 个检查区间，并插入解析检测出的内部零导数点。Spline 段速不受配置轴速度上限约束，也不会自动降低或延长输入段时长。发送前仍解析检查 PMAC 实际三次插补的峰值轴加速度和坐标范围；加速度超限时随动报错并停止，不发送超限点。配置轴最大速度仍用于 PVT 与手动运动。

当鼠标保持不动时，重复采样点不会生成零长度段。已知 Hermite 轨迹仍按原段速执行，轨迹耗尽后在最后采样位置补尾并等待；后续新点到达后继续追加。左键松开则清空未发送轨迹并立即请求停止。

控制点必须在配置坐标范围内；均匀 B 样条的凸包性质保证其对应插补曲线也在范围内。缓冲忙时保留相同的待发送点，成功后才提交弧长和样条历史；取消时清空所有未发送段和切线状态。

控制器会对弧长采样控制点再次做均匀 B 样条插补，因此实际下位机轨迹是上位机 Hermite 曲线的近似，不保证逐个穿过输入点，也不把空间 Hermite 的精确端点导数直接当作下位机的保证。采样间隔越长，输入点间遗漏的鼠标转折越多。轴约束或通信缓冲仍可能导致停止；原有队列和 15 秒积压保护继续生效。

后向切线方法允许转角外凸和折返过冲。例如 `(0,0)→(1,0)→(1,1)` 的第二段会先向右弯出再回到 x=1；这正是给定切线所确定的 Hermite 曲线，不能套用旧折线简化的 0.02 mm 偏差保证。若控制点越界，上位机会停止，不会截断坐标后继续运动。

## 验证

运行：

```powershell
.\scripts\build.ps1 -Configuration Release -Test
```

`tests/CausalHermiteTests.cs` 覆盖端点、Hermite 基函数独立对照、解析/数值导数、不同长度段的 C1 连接、因果前缀不变、重复点、reset、尖点、弧长密集参考对照和跨段距离消费。

`tests/ModuleTests.cs` 通过实际 `CanvasFollower.BeginTimedPath` 测试定时输入、每段弧长速度、段界速度跳变、静止时消化缓冲、松开取消、缓冲重试、坐标越界和轴速度/加速度校验。连续调度测试以可配置输入周期生成曲线，再以固定 20 ms 周期下发。GUI smoke/workflow 测试覆盖周期设置、启停、模拟运行和选择 Spline 的调用路径；这些均为软件模拟检查。
