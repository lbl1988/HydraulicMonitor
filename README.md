# HydraulicMonitor · 工业液压监控 & 管片养护双系统

本仓库包含两套独立运行、共享底层库的工业监控系统：

| 系统 | 解决方案 | 默认端口 | 说明 |
|---|---|---|---|
| **液压站监控系统** | `HydraulicMonitor.sln` | 8080 | S7-1200/1500 PLC 实时采集、报警、趋势、阈值下发、WPF + Blazor Server 双前端 |
| **管片养护监控系统** | `SegmentCuring.sln` | 8090 | 四阶段蒸养状态机、多窑模拟/S7 驱动、AI 质检流程、成熟度强度推定 |

两套系统共享底层库（Domain / Contracts / Application / Infrastructure），各自拥有独立的业务域、数据库和配置。

---

## 快速开始

### 前置条件
- [.NET 8 SDK](https://dotnet.microsoft.com/download) 或更高版本
- Windows / Linux / macOS（Blazor Server 跨平台）

### 液压站监控（8080）

```bash
# 进入解决方案后启动 Web 端
cd src/HydraulicMonitor.Web
dotnet run --no-launch-profile
# 浏览器访问 http://localhost:8080

# 首次启动会自动创建默认管理员：admin / Admin@123
```

连接真实 S7 PLC 时，修改 `src/HydraulicMonitor.Web/appsettings.json`：

```json
{
  "Plc": {
    "UseFake": false,
    "IpAddress": "192.168.0.1",
    "Rack": 0,
    "Slot": 1
  }
}
```

### 管片养护监控（8090）

```bash
cd src/SegmentCuring.Web
dotnet run --no-launch-profile
# 浏览器访问 http://localhost:8090

# 首次启动会自动创建默认管理员：admin / Admin@123
```

连接真实 S7 养护窑 DB 块时，修改 `src/SegmentCuring.Web/appsettings.json`：

```json
{
  "Curing": {
    "UseFake": false,
    "IpAddress": "192.168.0.2",
    "ChamberCount": 5,
    "DbPath": "Data/curing.db"
  }
}
```

### WPF 桌面端（仅液压）

```bash
cd src/HydraulicMonitor.App
dotnet run
```

---

## 项目结构

```
HydraulicMonitor.sln           # 液压站监控解决方案
SegmentCuring.sln              # 管片养护监控解决方案

src/
├─ HydraulicMonitor.Domain          # 领域模型：报警引擎、规则集、状态机
├─ HydraulicMonitor.Contracts       # 接口与数据契约
├─ HydraulicMonitor.Application     # 业务服务：监控、阈值、归档、导出、认证
├─ HydraulicMonitor.Infrastructure  # SQLite 仓储、Dapper、Serilog
├─ HydraulicMonitor.Driver.S7       # S7 PLC 驱动（SimulationPlcDriver + S7PlcDriver）
├─ HydraulicMonitor.App             # WPF 桌面客户端（LiveChartsCore + CommunityToolkit.Mvvm）
├─ HydraulicMonitor.Web             # 液压站 Web 端（Blazor Server，端口 8080）
├─ HydraulicMonitor.Curing          # 管片养护业务域（状态机、模拟驱动、S7 驱动、强度推定）
└─ SegmentCuring.Web                # 养护 Web 端（Blazor Server，端口 8090）

tests/
├─ HydraulicMonitor.UnitTests       # 领域层单元测试（xUnit）
└─ HydraulicMonitor.IntegrationTests# SQLite 集成测试（xUnit）
```

---

## 技术栈

| 类别 | 组件 |
|---|---|
| 运行时 | .NET 8 (net8.0) |
| 前端 | Blazor Server · Bootstrap |
| 桌面端 | WPF · LiveChartsCore.SkiaSharpView · CommunityToolkit.Mvvm |
| PLC 通信 | S7netplus 0.20.0（S7-1200 / S7-1500） |
| 数据存储 | SQLite · Dapper |
| 日志 | Serilog（控制台 + 文件滚动） |
| 导入导出 | ClosedXML（Excel） |
| 测试 | xUnit 2.5.3 · Microsoft.NET.Test.Sdk 17.8.0 |
| 包管理 | [Directory.Packages.props](Directory.Packages.props)（集中版本管理） |

---

## 功能清单

### 液压站监控（HydraulicMonitor）

- **实时采集**：压力、温度、液位、泵运行状态、心跳等 14 字节 DB1 周期读取
- **PLC 连接状态机**：Disconnected → Connecting → Connected / Faulted / Disconnected
- **四态报警状态机**：Raised → Acknowledged → Cleared，支持 Hold 保持
- **阈值下发**：配置版本号自动管理 + 回读校验，防止多写
- **趋势图**：Blazor Server SignalR 实时刷新，压力（蓝）/温度（橙）双折线
- **历史归档**：滚动窗口 SQLite + 定期过期清理
- **Excel 导出**：实时快照、报警、历史三种导表
- **用户与权限**：管理员 / 工程师 / 操作员三级，登录失败锁定 5 分钟
- **WPF 与 Web 双前端**：共享同一套 Application/Domain，桌面 + 浏览器

### 管片养护监控（SegmentCuring）

- **四阶段养护状态机**：静停（PreStop）→ 升温（Heating）→ 恒温（Holding）→ 降温（Cooling）→ 完成
- **多窑模拟驱动**：时间加速 x300（1 真实秒 = 5 工艺分钟），5 窑 18% 错峰投料
- **真实 S7 养护驱动**：BaseDB 100+i，每窑 32 字节整块读，BinaryPrimitives 大端解析
- **智能养护大屏**：9 块工业深色大屏（KPI / 窑状态灯阵 / 成熟度进度环 / SVG 车间布局 / 温湿度曲线 / 甘特条 / AI 质检流水线 / 实时报警）
- **成熟度强度推定**：Nurse-Saul 等效龄期公式 `f = 8.5 · ln(te) + 2.0`，设计强度 60MPa
- **AI 质检流程**：出窑 → 视觉检测 → AI 判定 → 人工复核 → 放行/返工，真实模型通过 `POST /api/curing/quality` 上报
- **一片一码追溯**：管片编号 + 批次 + 入/出窑时间 + 峰值温度 + 推定强度
- **合规度指示**：按配方当前阶段目标温度自动计算偏差等级（合规 / 偏离 / 超限）

---

## REST API

### 液压站（8080）

```
GET  /health                        # 健康检查
GET  /exports/{file}                # 导出文件下载
```

### 管片养护（8090）

```
GET  /health                        # {"status":"ok","system":"segment-curing"}
GET  /api/curing/kpi                # 看板 KPI
GET  /api/curing/chambers           # 所有养护窑实时状态
GET  /api/curing/alarms             # 当前活动报警
GET  /api/curing/segments?limit=100 # 管片追溯列表
GET  /api/curing/quality            # AI 质检记录
POST /api/curing/quality            # AI 模型上报检测结果
    body: { segmentNo, result, defectType?, confidence? }
GET  /exports/{file}                # 导出文件下载
```

---

## Docker / Render 部署

### Docker（液压站）

```bash
# 构建
docker build -t hydraulic-monitor .
# 运行（本地 8080）
docker run -d -p 8080:8080 -v hydraulic-data:/app/Data hydraulic-monitor
```

`Dockerfile` 发布 `HydraulicMonitor.Web`，环境变量 `PORT` / `Plc__UseFake` / `Database__Path` 可覆盖。

### Docker（管片养护）

```bash
cd _tmp_publish_curing  # 或独立仓库
docker build -t segment-curing .
docker run -d -p 8090:8090 -v curing-data:/app/Data segment-curing
```

独立仓库 `segmentCuringSystem` 自带养护专用 `Dockerfile`（发布 `SegmentCuring.Web`，默认端口 8090）。

### Render

在 Render 控制台 **New → Blueprint**，选择仓库后自动读取 `render.yaml`。

| 系统 | 仓库 | render.yaml |
|---|---|---|
| 液压站 | `HydraulicMonitor`（主仓库） | 根目录 `render.yaml` |
| 管片养护 | [segmentCuringSystem](https://github.com/lbl1988/segmentCuringSystem) | 独立仓库根目录 |

免费层为临时文件系统，重新部署后 SQLite 数据会重置；需要持久化时升级付费实例并挂载 Persistent Disk 到 `/app/Data`。

---

## 配置说明

### 液压站（HydraulicMonitor.Web/appsettings.json）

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

### 管片养护（SegmentCuring.Web/appsettings.json）

```json
{
  "Database": { "Path": "Data/curing-system.db" },
  "Curing": {
    "UseFake": true,
    "IpAddress": "192.168.0.2",
    "ChamberCount": 5,
    "TimeScale": 300.0,
    "DbPath": "Data/curing.db"
  }
}
```

环境变量优先级高于 `appsettings.json`，Render 可在控制台直接注入 `PORT` / `Plc__UseFake` / `Curing__UseFake` 等覆盖。

---

## 默认账号

| 系统 | 用户名 | 密码 |
|---|---|---|
| 液压站监控 | `admin` | `Admin@123` |
| 管片养护监控 | `admin` | `Admin@123` |

首次启动自动创建。请在生产环境尽快修改或禁用。

---

## 运行测试

```bash
# 运行所有测试
dotnet test

# 仅液压站单元测试
dotnet test tests/HydraulicMonitor.UnitTests

# 仅液压站集成测试
dotnet test tests/HydraulicMonitor.IntegrationTests
```

当前测试覆盖：领域层 34 + 集成层 36 = **70/70 通过，0 失败**。

---

## 仓库拆分说明

液压监控与管片养护原本在同一解决方案开发，为独立部署需要拆分为两个仓库：

| 仓库 | 内容 | 用途 |
|---|---|---|
| **HydraulicMonitor**（本仓库） | `HydraulicMonitor.sln` + `SegmentCuring.sln` + 共享底层库 | 完整开发环境，两个系统同时维护 |
| **segmentCuringSystem** | 仅养护相关文件，精简的 6 个项目 | 生产独立部署，Render / Docker 专用 |

独立养护仓库 URL：[https://github.com/lbl1988/segmentCuringSystem](https://github.com/lbl1988/segmentCuringSystem)

---

## 规格书

| 文件 | 版本 |
|---|---|
| [液压站监控系统_规格书_v1.2.md](液压站监控系统_规格书_v1.2.md) | 最新，含阈值下发、WPF 适配 |
| [液压站监控系统_规格书_v1.1.md](液压站监控系统_规格书_v1.1.md) | 历史版本 |
| [管片养护车间数据看板_方案_v1.0.md](管片养护车间数据看板_方案_v1.0.md) | 养护系统方案设计 |
