# Operation and Control

Turbo PMAC C# WinForms 上位机，面向 .NET Framework 3.5 / x86，支持模拟运行与 PcommServer 实机通信。

程序提供 DXF 导入与绘图、直线 / 圆弧 / PVT / SPLINE1 轨迹规划、手动控制、程序编辑与下载、运行反馈、轨迹分析、设备诊断和日志导出。

PVT 与 Spline 曲线在上位机完成规划，再按几何误差自适应离散为 PMAC `LINEAR` 指令下发；直线段保留起终点，弯曲处按误差增加节点。

鼠标实时随动的 Spline1 选项使用基于后向差分切线的因果分段三次 Hermite 曲线，共享弧长与速度状态连续跨段采样，通过现有 SPLINE1 流下发；普通段间不设停起约束。算法、接入位置及下位机近似边界见 [因果 Hermite 鼠标随动](docs/software/因果Hermite鼠标随动.md)。

## 编译与运行

需要 Windows、.NET Framework 3.5，以及 Visual Studio 的 .NET 桌面开发工具或 MSBuild。模拟模式无需安装 PMAC 驱动。

```powershell
# Release 编译
.\scripts\build.ps1

# 编译并运行模拟检查
.\scripts\build.ps1 -Configuration Release -Test

# 启动程序
& '.\src\Operations Control\bin\Release\Operations Control.exe'
```

也可在 Visual Studio 中打开 `src/Operations Control/Operations Control.csproj`。测试样例位于 [examples/course-shapes.dxf](examples/course-shapes.dxf)。

## 项目内容

- `src/Operations Control/`：上位机源码和 Visual Studio 工程。
- `tests/`：模拟、工作流、模块与电机调试测试。
- `scripts/build.ps1`：编译和测试入口。
- `docs/software/`：上位机操作、验收和实现说明。

运行环境、实机配置和安全限制见 [上位机使用与验收说明](docs/software/工艺工作台使用与验收.md)。

实机连接后可自动复制位置反馈给 Python 并转发到 NX，首次运行需安装桥接依赖，见 [NX 脚本数据转发](docs/software/NX脚本数据转发.md)。

项目采用 [MIT License](LICENSE)。
