using HydraulicMonitor.Application.Archiving;
using HydraulicMonitor.Application.Auth;
using HydraulicMonitor.Application.Exporting;
using HydraulicMonitor.Application.Monitoring;
using HydraulicMonitor.Application.Thresholds;
using HydraulicMonitor.Contracts.Auth;
using HydraulicMonitor.Contracts.Infrastructure;
using HydraulicMonitor.Contracts.Plc;
using HydraulicMonitor.Curing;
using HydraulicMonitor.Domain.Alarms;
using HydraulicMonitor.Driver.S7;
using HydraulicMonitor.Infrastructure.Database;
using HydraulicMonitor.Infrastructure.Repositories;
using HydraulicMonitor.Web.Components;
using HydraulicMonitor.Web.Services;
using Microsoft.AspNetCore.HttpOverrides;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

// 端口：Render 等云平台注入 PORT 环境变量；本地默认 8080，监听所有网卡
var port = Environment.GetEnvironmentVariable("PORT");
if (!string.IsNullOrWhiteSpace(port))
{
    builder.WebHost.UseUrls($"http://0.0.0.0:{port}");
}
else
{
    builder.WebHost.UseUrls("http://0.0.0.0:8080");
}

// 反向代理（Render/Nginx 在边缘终止 TLS）：信任 X-Forwarded-For/Proto，避免生成错误的重定向地址
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.KnownNetworks.Clear();
    o.KnownProxies.Clear();
});

// 日志：控制台 + 文件（跨平台，目录随应用走）
Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .WriteTo.Console()
    .WriteTo.File(Path.Combine(AppContext.BaseDirectory, "logs", "web-.log"),
        rollingInterval: RollingInterval.Day, retainedFileCountLimit: 14)
    .CreateLogger();

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// 显式注册 Serilog.ILogger（HostedService 在 Host.StartAsync 管线中即解析）
builder.Services.AddSingleton<Serilog.ILogger>(Log.Logger);

// Infrastructure：数据库路径相对工作目录，便于 Windows/Linux 部署
var dbPath = builder.Configuration["Database:Path"] ?? "Data/hydraulic.db";
builder.Services.AddSingleton(new SqliteDatabase(dbPath));
builder.Services.AddSingleton<IRealTimeDataRepository, SqliteRealTimeDataRepository>();
builder.Services.AddSingleton<IAlarmRepository, SqliteAlarmRepository>();
builder.Services.AddSingleton<IAuditLogRepository, SqliteAuditLogRepository>();
builder.Services.AddSingleton<IAppUserRepository, SqliteAppUserRepository>();

// PLC 驱动：配置切换 模拟 / S7 真机
var useFake = builder.Configuration.GetValue("Plc:UseFake", true);
builder.Services.AddSingleton<IPlcDriver>(_ => useFake
    ? new SimulationPlcDriver()
    : new S7PlcDriver(
        builder.Configuration["Plc:IpAddress"] ?? "192.168.0.1",
        rack: builder.Configuration.GetValue("Plc:Rack", 0),
        slot: builder.Configuration.GetValue("Plc:Slot", 1)));

// Domain + Application（与桌面版完全相同的业务服务）
builder.Services.AddSingleton(new AlarmEngine(AlarmRuleSet.CreateDefault()));
builder.Services.AddSingleton<MonitorService>();
builder.Services.AddSingleton<AlarmPersistenceHandler>();
builder.Services.AddSingleton<AuthService>();
builder.Services.AddSingleton<UserManagementService>();
builder.Services.AddSingleton<ThresholdWriteService>();
builder.Services.AddSingleton<IArchiveStoreFactory, SqliteArchiveStoreFactory>();
builder.Services.AddSingleton<ArchiveService>();
builder.Services.AddSingleton<ExportService>();
builder.Services.AddSingleton<RetentionService>();
builder.Services.AddHostedService<RetentionHostedService>();

// 采集托管服务（服务器后台运行）
builder.Services.AddHostedService<PlcPollingService>();

// 管片养护域（P2）：独立 curing.db，按配置切换模拟 / 真实 S7 驱动
var curingDbPath = builder.Configuration["Curing:DbPath"] ?? "Data/curing.db";
builder.Services.AddSingleton(new CuringStore(curingDbPath));

var curingUseFake = builder.Configuration.GetValue("Curing:UseFake", true);
var curingChambers = builder.Configuration.GetValue("Curing:ChamberCount", 5);
builder.Services.AddSingleton<ICuringDriver>(_ => curingUseFake
    ? new CuringSimulationDriver(
        chamberCount: curingChambers,
        timeScale: builder.Configuration.GetValue("Curing:TimeScale", 300.0))
    : new S7CuringDriver(
        builder.Configuration["Curing:IpAddress"] ?? "192.168.0.1",
        chamberCount: curingChambers));

builder.Services.AddSingleton<CuringMonitorService>();
builder.Services.AddSingleton<CuringExportService>();
builder.Services.AddHostedService<CuringHostedService>();

// 每个浏览器连接（Circuit）一个会话
builder.Services.AddScoped<WebSession>();

var app = builder.Build();

// 初始化数据库 + 种子管理员（与桌面版一致）
{
    var dbDir = Path.GetDirectoryName(Path.GetFullPath(dbPath));
    if (!string.IsNullOrEmpty(dbDir)) Directory.CreateDirectory(dbDir);

    var db = app.Services.GetRequiredService<SqliteDatabase>();
    await db.InitializeAsync();
    var userRepo = app.Services.GetRequiredService<IAppUserRepository>();
    if ((await userRepo.ListAllAsync()).Count == 0)
    {
        await userRepo.InsertAsync(new AppUser(
            Id: 0, UserName: "admin", DisplayName: "系统管理员",
            PasswordHash: PasswordHasher.Hash("Admin@123"),
            Role: UserRole.Admin, IsEnabled: true, FailedCount: 0,
            LockedUntil: null, CreatedAt: DateTimeOffset.UtcNow, LastLoginAt: null));
        Log.Information("已创建默认管理员账号 admin（首次部署）");
    }

    // 养护看板初始化（建表 + 建立窑状态）
    await app.Services.GetRequiredService<CuringMonitorService>().InitializeAsync();
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}

app.UseForwardedHeaders();
app.UseStaticFiles();
app.UseAntiforgery();

// 健康检查（Render healthCheckPath 用）
app.MapGet("/health", () => Results.Ok(new { status = "ok", utc = DateTimeOffset.UtcNow }));

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

// 导出文件下载（仅限导出目录内文件，防目录穿越）
app.MapGet("/exports/{file}", (string file) =>
{
    var safeName = Path.GetFileName(file);
    var path = Path.Combine(AppContext.BaseDirectory, "Data", "Exports", safeName);
    return File.Exists(path)
        ? Results.File(path, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", safeName)
        : Results.NotFound();
});

// ===== P3 外部集成：养护只读 REST API（供 MES / 第三方大屏集成） =====
app.MapGet("/api/curing/kpi", async (CuringMonitorService s) => Results.Ok(await s.GetKpiAsync()));

app.MapGet("/api/curing/chambers", (CuringMonitorService s) => Results.Ok(
    s.Chambers.Select(c => new
    {
        c.ChamberNo,
        c.Name,
        Stage = CuringMonitorService.StageName(c.Snapshot.Stage),
        c.Snapshot.TempC,
        c.Snapshot.HumPct,
        c.RemainingMin,
        c.BatchNo,
        AlarmCount = c.ActiveAlarms.Count,
    })));

app.MapGet("/api/curing/alarms", async (CuringStore st) => Results.Ok(await st.QueryOpenAlarmsAsync()));

app.MapGet("/api/curing/segments", async (CuringStore st, int limit) =>
    Results.Ok(await st.QuerySegmentsAsync(limit <= 0 ? 100 : Math.Min(limit, 1000))));

app.MapGet("/api/curing/quality", async (CuringStore st) => Results.Ok(await st.QueryQualityAsync(200)));

// 供真实 AI 视觉模型上报检测结果
app.MapPost("/api/curing/quality", async (CuringStore st, QualityReport report) =>
{
    await st.InsertQualityAsync(
        report.SegmentNo,
        DateTimeOffset.UtcNow,
        report.Result ?? "合格",
        report.DefectType,
        report.Confidence);
    return Results.Ok(new { ok = true });
});

app.Run();

/// <summary>AI 视觉检测上报载荷。</summary>
public sealed record QualityReport(string SegmentNo, string? Result, string? DefectType, double? Confidence);
