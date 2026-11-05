# 鼠标随动：基于后向差分切线的因果分段三次 Hermite Spline

英文名称：Causal Piecewise Cubic Hermite Spline with Backward-Difference Tangents。

## 上位机使用

在现有轨迹模式中选择 **Spline1**，启用鼠标随动后拖动鼠标。`Form1` 原有入口调用 `CanvasFollower.BeginTimedPath`，现在该入口的 Spline 分支已接入此算法，无需额外开关。

启动位置作为 P0。每个有效鼠标点到达 `SubmitMm` 时立即生成前一点至当前点的空间曲线，保存在队列中。第一段无需等待第三个点。原有 100 ms 窗口只负责估算画速和形成请求时间，不参与曲线切线计算。实时 Spline 使用原始接受点，不再使用旧的加权坐标滤波。

PVT 模式及旧的 `Begin` / `BeginPath` 几何兼容入口保留原有行为；文件绘图的离线 Spline 规划也不使用此在线算法。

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
| `HasStationaryPoint` / `StationaryParameter` | 内部零导数点及其参数，用于提前制动处理折返 |
| `SecondDerivativeS(s)` | 二阶空间导数，用于曲率和速度规划 |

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

上位机保留已有 PMAC `SPLINE1 / TM20` 流。实时入口使用 `ContinuousSplineSampler`，整笔共享累计弧长、当前速度及一份 `UniformSplineStream` 历史。每个 20 ms 周期沿已收到的 Hermite 曲线前进，可以在一个周期内穿过多个输入点；剩余时间继续用于下一段。段间不会重置速度、使用独立停起时间律或补齐重复端点。速度规划可查看已经收到的后续段，几何切线仍在输入时按因果规则固定。

每个 Hermite 段按空间参数分成 32 个规划区间，并额外插入解析检测出的内部零导数点。根据切向、曲率、每轴速度和加速度上限设置局部速度界限，使用已知剩余轨迹反向计算制动速度，再从当前速度正向积分。切向和法向各预留 40% 轴加速度预算；曲率还参与控制点的空间采样速度限制。这些离散规划界限用于生成候选点，实际三次插补的解析检查才是发送前的最终判定。

完全折返可能在段内形成零导数尖点。规划器在该实际折返点将弧速约束为零，避免非零弧速瞬间反向。普通 Hermite 连接点不设零速约束。只有已知轨迹真正耗尽时，才在最终端点减速并补两个控制点，使下位机到达最终位置；新段在耗尽前到达时继续沿用当前速度。如果输入已经中断、已实际停下，恢复输入会从当前状态重新起步。

发送前，用整笔保留的 `UniformSplineStream.Preview` 计算即将执行的实际三次段，解析检查整段 X/Y 峰值速度和加速度。若实际候选插补超过限制，则停止并报告错误，不发送超限点。控制点必须在配置坐标范围内；均匀 B 样条的凸包性质保证其对应插补曲线也在范围内。缓冲忙时保留完全相同的待发送点，成功后才提交弧长、速度和样条历史；取消时清空所有未发送段和切线状态。

控制器会对弧长采样控制点再次做均匀 B 样条插补，因此实际下位机轨迹是上位机 Hermite 曲线的近似，不保证逐个穿过输入点，也不把空间 Hermite 的精确端点导数直接当作下位机的保证。输入点多于控制周期时，调度按连续空间路径采样，不为每个鼠标点设置最小运动段时间。轴约束仍可能导致积压，原有队列和 15 秒积压保护继续生效；松开、取消和故障仍停止运动。

后向切线方法允许转角外凸和折返过冲。例如 `(0,0)→(1,0)→(1,1)` 的第二段会先向右弯出再回到 x=1；这正是给定切线所确定的 Hermite 曲线，不能套用旧折线简化的 0.02 mm 偏差保证。若控制点越界，上位机会停止，不会截断坐标后继续运动。

## 验证

运行：

```powershell
.\scripts\build.ps1 -Configuration Release -Test
```

`tests/CausalHermiteTests.cs` 覆盖端点、Hermite 基函数独立对照、解析/数值导数、不同长度段的 C1 连接、因果前缀不变、重复点、reset、尖点、弧长密集参考对照和跨段距离消费。

`tests/ModuleTests.cs` 通过实际 `CanvasFollower.BeginTimedPath` 测试无需未来点的首段、历史切线产生的弯曲控制点、原始终点、重复点、缓冲重试、坐标越界，以及不同轴比例的实际插补速度/加速度约束。连续调度测试覆盖多段内部没有重复端点控制、实际连接速度非零、样条历史连续、只在耗尽时补尾，以及 100 Hz 的 400 个曲线输入点按 20 ms 控制周期连续跟随且内部没有零速停顿。GUI smoke/workflow 测试覆盖现有启用、停止、模拟运行和选择 Spline 的调用路径；这些均为软件模拟检查。
