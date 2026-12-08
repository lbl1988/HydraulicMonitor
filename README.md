# 液压站监控系统 · HydraulicMonitor

面向工业液压站的实时监控与安全管理平台。S7-1200/1500 PLC 周期采集，四态报警状态机，阈值回读校验，滚动历史归档。WPF 桌面端 + Blazor Server Web 端共享同一套业务服务。

默认端口 **8080**（可通过 `PORT` 环境变量覆盖）。

> 管片养护监控系统已独立拆分到：[segmentCuringSystem](https://github.com/lbl1988/segmentCuringSystem)

---

## 快速开始

### 前置条件
- [.NET 8 SDK](https://dotnet.microsoft.com/download) 或更高版本
- Windows / Linux / macOS（Blazor Server 跨平台；WPF 桌面端仅 Windows）

### Web 端（8080）

```bash
cd src/HydraulicMonitor.Web
dotnet run --no-launch-profile
# 浏览器访问 http://localhost:8080
# 首次启动自动创建默认管理员：admin / Admin@123
```

连接真实 S7 PLC（默认运行模拟驱动）：

```bash
# 修改 src/HydraulicMonitor.Web/appsettings.json
{
  "Plc": {
    "UseFake": false,
    "IpAddress": "192.168.0.1",
    "Rack": 0,
    "Slot": 1
  }
}
```

### WPF 桌面端（仅 Windows）

```bash
cd src/HydraulicMonitor.App
dotnet run
```

---

## 功能清单

| 模块 | 能力 |
|---|---|
| **实时采集** | 压力 / 温度 / 液位 / 泵运行状态 / 心跳，DB1 14 字节周期读取（默认 2 秒） |
| **PLC 连接状态机** | `Disconnected → Connecting → Connected / Faulted`，断线自动重连，Socket 类异常归入 Disconnected |
| **四态报警状态机** | `Raised → Acknowledged → Cleared`，支持 Hold 保持；一级（红色）/二级（橙色）分级 |
| **阈值下发** | DB2 HmiConfig 22 字节配置，ConfigVersion 版本号 + 回读校验防止多写 |
| **趋势图** | Blazor Server SignalR 实时刷新，压力蓝 / 温度橙双折线，滚动 600 点 |
| **历史归档** | SQLite 滚动窗口 + 过期清理（RetentionService），Excel 三种导表（实时快照 / 报警 / 历史） |
| **用户与权限** | 管理员 / 工程师 / 操作员三级角色；登录失败 5 次锁定 5 分钟；Serilog 审计日志 |
| **双前端** | WPF（LiveChartsCore + CommunityToolkit.Mvvm）与 Blazor Server Web 端共享 Domain / Application |

---

## 架构

```
┌─────────────────────────────────────────────────────────────┐
│  HydraulicMonitor.Web (Blazor Server, 8080)                 │
│  HydraulicMonitor.App   (WPF 桌面端, 仅 Windows)             │
└──────────────────────┬──────────────────────────────────────┘
                       │
┌──────────────────────▼──────────────────────────────────────┐
│  HydraulicMonitor.Application                                │
│  ├─ MonitorService      周期轮询编排                         │
│  ├─ ThresholdWriteService 阈值下发 + 回读校验                │
│  ├─ ThresholdValidationService                              │
│  ├─ AlarmPersistenceHandler                                 │
│  ├─ ArchiveService / RetentionService                       │
│  ├─ AuthService / UserManagementService                     │
│  └─ ExportService         Excel 导出                         │
└──────────────────────┬──────────────────────────────────────┘
                       │
┌──────────────────────▼──────────────────────────────────────┐
│  HydraulicMonitor.Domain                                    │
│  AlarmEngine · AlarmRuleSet · AlarmStateMachine · PlcHealth │
│  HydraulicSnapshot · HydraulicThresholds                    │
└──────────────────────┬──────────────────────────────────────┘
                       │
┌──────────────────────▼──────────────────────────────────────┐
│  HydraulicMonitor.Driver.S7                                  │
│  SimulationPlcDriver   演示模式（正弦波形 + 随机报警触发）    │
│  S7PlcDriver           真实 S7-1200/1500                     │
│                        DB1 HydroData (14B) · DB2 HmiConfig (22B) │
│                        SemaphoreSlim 串行 + 连接状态机        │
└──────────────────────┬──────────────────────────────────────┘
                       │
┌──────────────────────▼──────────────────────────────────────┐
│  HydraulicMonitor.Infrastructure · HydraulicMonitor.Contracts│
│  SQLite (Dapper) · Serilog · IPlcDriver / IAlarmRepository  │
│  IRealTimeDataRepository / IAppUserRepository               │
└─────────────────────────────────────────────────────────────┘
```

---

## 项目结构

```
HydraulicMonitor.sln           # 液压站监控解决方案

src/
├─ HydraulicMonitor.Domain          # 报警引擎 · 规则集 · 状态机 · 领域模型
├─ HydraulicMonitor.Contracts       # IPlcDriver / IAlarmRepository / Auth 接口契约
├─ HydraulicMonitor.Application     # 监控 / 阈值 / 归档 / 导出 / 认证 业务服务
├─ HydraulicMonitor.Infrastructure  # SQLite + Dapper 仓储实现 · Serilog
├─ HydraulicMonitor.Driver.S7       # S7netplus PLC 驱动（模拟 + 真机双实现）
├─ HydraulicMonitor.App             # WPF 桌面端（仅 Windows）
└─ HydraulicMonitor.Web             # Blazor Server Web 端（默认端口 8080）

tests/
├─ HydraulicMonitor.UnitTests       # 领域层单元测试 34
└─ HydraulicMonitor.IntegrationTests# SQLite 集成测试 36
```

---

## 技术栈

| 类别 | 组件 |
|---|---|
| 运行时 | .NET 8 (net8.0) |
| 前端 | Blazor Server · Bootstrap |
| 桌面端 | WPF · LiveChartsCore.SkiaSharpView · CommunityToolkit.Mvvm |
| PLC 通信 | S7netplus 0.20.0（S7-1200 / S7-1500）· SemaphoreSlim 串行调用 |
| 数据存储 | SQLite · Dapper |
| 日志 | Serilog（控制台 + 文件滚动，保留 14 天） |
| 导入导出 | ClosedXML（Excel 报表） |
| 测试 | xUnit 2.5.3 · Microsoft.NET.Test.Sdk 17.8.0 |
| 包管理 | [Directory.Packages.props](Directory.Packages.props)（集中版本管理） |

---

## REST API

```
GET  /health                        # {"status":"ok","utc":"..."}
GET  /exports/{file}                # 导出文件下载（仅 Data/Exports 目录内文件，防目录穿越）
```

---

## 配置说明

`src/HydraulicMonitor.Web/appsettings.json`

```json
{
  "Database": { "Path": "Data/hydraulic.db" },
  "Plc": {
    "UseFake": true,
    "IpAddress": "192.168.0.1",
    "Rack": 0,
    "Slot": 1
  }
}
```

| 字段 | 默认 | 说明 |
|---|---|---|
| `Plc.UseFake` | `true` | `true`=模拟驱动（正弦波形 + 随机故障），`false`=真实 S7 PLC |
| `Plc.IpAddress` | `192.168.0.1` | S7 PLC IP（需能连通 102 端口） |
| `Plc.Rack` | `0` | S7 Rack（1200/1500 通常为 0） |
| `Plc.Slot` | `1` | S7 Slot（1200 通常为 1） |
| `Database.Path` | `Data/hydraulic.db` | SQLite 路径（相对工作目录） |

环境变量可覆盖：`PORT` / `Plc__UseFake` / `Plc__IpAddress` / `Plc__Rack` / `Plc__Slot` / `Database__Path`

---

## PLC 数据映射

| DB | 用途 | 字节数 | 解析方式 |
|---|---|---|---|
| DB1 HydroData | 实时快照 | 14 | Pressure(float32 BE), Temp(float32 BE), Level(int16 BE), Door/Steam/Fan/Fault byte, Heartbeat(int16 BE) |
| DB2 HmiConfig | 阈值配置 + ConfigVersion | 22 | ConfigVersion(int32 BE) + Thresholds 结构体大端序列 |

---

## Docker

```bash
docker build -t hydraulic-monitor .
docker run -d -p 8080:8080 -v hydraulic-data:/app/Data hydraulic-monitor
```

环境变量：`PORT`（默认 8080）/ `DOTNET_gcServer=0`（免费层降内存）/ `ASPNETCORE_ENVIRONMENT=Production` / `Plc__UseFake` / `Database__Path`

---

## Render 部署

1. Render 控制台 → **New → Blueprint**
2. 选择本仓库（`lbl1988/HydraulicMonitor`）
3. 自动读取根目录 `render.yaml`：Docker 运行时，healthCheckPath `/health`，autoDeploy
4. 预配环境变量（可调整）：
   - `Plc__UseFake=true`（演示模式）
   - `Database__Path=/app/Data/hydraulic.db`

⚠️ 免费层为临时文件系统，重新部署后 SQLite 数据会重置；持久化请升级付费实例并挂载 Persistent Disk 到 `/app/Data`。

线上地址（演示，使用模拟驱动）：`https://hydraulic-monitor.onrender.com/`

---

## 默认账号

| 用户名 | 密码 | 角色 |
|---|---|---|
| `admin` | `Admin@123` | 管理员 |

首次启动自动创建。生产环境请尽快修改或禁用。

---

## 运行测试

```bash
dotnet test                                    # 70/70 通过
dotnet test tests/HydraulicMonitor.UnitTests       # 34
dotnet test tests/HydraulicMonitor.IntegrationTests# 36
```

---

## 规格书

| 文件 | 版本 |
|---|---|
| [液压站监控系统_规格书_v1.2.md](液压站监控系统_规格书_v1.2.md) | 最新，含阈值下发、WPF 适配 |
| [液压站监控系统_规格书_v1.1.md](液压站监控系统_规格书_v1.1.md) | 历史版本 |
