# Operation and Control

[![Build and test](https://github.com/river0722/Operation-and-Control/actions/workflows/build.yml/badge.svg?branch=main)](https://github.com/river0722/Operation-and-Control/actions/workflows/build.yml) [![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)

**Turbo PMAC 上位机** · C# WinForms · .NET Framework 3.5 / x86

面向 Turbo PMAC 运动控制器的 Windows 上位机。支持 DXF 图形导入、轨迹规划、鼠标实时随动、手动控制、程序编辑与下载、运行反馈、轨迹分析、设备诊断和日志导出，并可在无硬件的模拟模式下运行。

## 功能特性

- **图形与轨迹规划**：导入 ASCII DXF（LINE、ARC、CIRCLE、LWPOLYLINE、二维 POLYLINE、非周期 SPLINE），也可添加直线、圆、圆弧、五角星或自由绘图。支持 PVT、Spline、直线插补和圆弧插补；PVT/Spline 按 0.01 mm 几何误差自适应离散为 PMAC `LINEAR` 短线段。
- **鼠标实时随动**：使用基于后向差分切线的因果分段三次 Hermite 曲线，按可配置周期采样并通过 PVT / SPLINE1 流下发；松开鼠标、失焦或移出画布即停止。
- **手动控制与保护**：每轴使能 / 去使能 / 复位，点动、定位和回零；提供到位与停稳确认、速度与加速度限制、行程和限位保护及异常停止。
- **分析、诊断与导出**：轨迹偏差、滞后与采样统计，跟随误差趋势、报警与恢复、诊断录制、设备配置和 I/O 查询；支持导出原始采样、规划段、反馈、误差 CSV、报告和程序。
- **程序与运行**：查看、编辑、保存、下载 PMAC 程序，发送单条命令，实时显示坐标与运行状态。
- **NX 数据转发**：将实机位置反馈转发到 Python，供 NX 使用。
- **模拟模式**：内置模拟传输与模拟标定（X/Y 电机 1/2、100 ct/mm、行程 ±10 mm），无需 PMAC 硬件即可演示和检查。

## 快速开始

### 环境要求

- Windows
- .NET Framework 3.5
- Visual Studio 的 .NET 桌面开发工具或 MSBuild
- 实机通信需要 32 位 PcommServer / PMAC 驱动；模拟模式不需要

### 编译与运行

```powershell
# Release 编译（默认配置）
.\scripts\build.ps1

# 编译并运行模拟检查
.\scripts\build.ps1 -Configuration Release -Test

# 启动程序
& '.\src\Operations Control\bin\Release\Operations Control.exe'
```

也可以在 Visual Studio 中打开 `src/Operations Control/Operations Control.slnx` 或 `src/Operations Control/Operations Control.csproj`。

### 首次使用

1. 启动程序，选择“模拟模式”，点击“连接”。
2. 在“绘图与运行”页导入 [examples/course-shapes.dxf](examples/course-shapes.dxf)，或使用界面工具绘制图形。
3. 选择插补方式并设置参数，点击“生成规划”，然后点击“运行”。
4. 在“分析”页查看轨迹偏差与滞后，并导出数据。

详细操作见 [工艺工作台使用与验收](docs/software/工艺工作台使用与验收.md)。

> [!NOTE]
> 软件与模拟检查覆盖主要流程；实机通信、标定、机械回零和精度仍需按现场设备验收。软件停止通过通信队列发送，不能替代硬件急停。

## 项目结构

```text
.
├── .github/                    # Issue / PR 模板、CODEOWNERS、Dependabot、CI 工作流
├── docs/
│   ├── README.md               # 文档索引
│   └── software/               # 使用、验收和实现说明；diagrams/ 为时序图
├── examples/course-shapes.dxf  # DXF 样例
├── scripts/build.ps1           # 编译与测试入口
├── src/Operations Control/     # WinForms 上位机
│   ├── Application/            # 业务流程、手动运动、反馈与诊断
│   ├── Communication/          # PMAC 会话、Pcomm / 模拟传输与 STA 调度
│   ├── Controls/               # 画布与通用控件
│   ├── Files/                  # DXF、程序文件与数据导出
│   ├── Models/                 # 数据模型
│   ├── Motion/                 # 几何、轨迹规划与误差分析
│   ├── Views/                  # 页面与交互
│   └── NxLink/                 # NX 数据转发
└── tests/                      # 模拟、工作流、模块与电机调试测试
```

## 文档

完整文档索引见 [docs/README.md](docs/README.md)。

- **使用与验收**：[工艺工作台使用与验收](docs/software/工艺工作台使用与验收.md)、[电机调试与保护说明](docs/software/电机调试与保护说明.md)、[上位机任务完成情况](docs/software/上位机任务完成情况.md)、[NX 脚本数据转发](docs/software/NX脚本数据转发.md)
- **实现与维护**：[代码功能说明](docs/software/代码功能说明.md)、[模块化架构与维护说明](docs/software/模块化架构与维护说明.md)、[代码结构与视觉检测多线程设计说明](docs/software/代码结构与视觉检测多线程设计说明.md)、[因果 Hermite 鼠标随动](docs/software/因果Hermite鼠标随动.md)、[实时随动 ERR005 修复说明](docs/software/实时随动ERR005修复说明.md)、[软件开发问题与解决记录](docs/software/软件开发问题与解决记录.md)
- **图表与变更**：[时序图与架构图](docs/software/diagrams/README.md)、[CHANGELOG.md](CHANGELOG.md)

## 参与贡献

欢迎提交 Issue 和 Pull Request。参与开发前请阅读 [CONTRIBUTING.md](CONTRIBUTING.md)、[CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md) 和 [SECURITY.md](SECURITY.md)。

## 许可证

本项目采用 [MIT License](LICENSE)。
