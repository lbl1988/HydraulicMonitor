using System.IO;
using System.Windows;
using HydraulicMonitor.App.ViewModels;
using HydraulicMonitor.App.Views;
using HydraulicMonitor.Application.Archiving;
using HydraulicMonitor.Application.Auth;
using HydraulicMonitor.Application.Exporting;
using HydraulicMonitor.Application.Monitoring;
using HydraulicMonitor.Application.Thresholds;
using HydraulicMonitor.Contracts.Auth;
using HydraulicMonitor.Contracts.Infrastructure;
using HydraulicMonitor.Contracts.Plc;
using HydraulicMonitor.Domain.Alarms;
using HydraulicMonitor.Driver.S7;
using HydraulicMonitor.Infrastructure.Database;
using HydraulicMonitor.Infrastructure.Repositories;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;

namespace HydraulicMonitor.App;

/// <summary>
/// 应用入口：Host + Serilog + DI 组装。
/// 注意：系统命名空间中存在 HydraulicMonitor.Application，故必须完全限定 System.Windows.Application。
/// </summary>
public partial class App : System.Windows.Application
{
    private IHost? _host;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var logPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "HydraulicMonitor", "logs", "app-.log");
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .WriteTo.File(logPath, rollingInterval: RollingInterval.Day, retainedFileCountLimit: 14)
            .CreateLogger();

        try
        {
            _host = Host.CreateDefaultBuilder(e.Args)
                .ConfigureAppConfiguration(cfg =>
                {
                    cfg.SetBasePath(AppContext.BaseDirectory);
                    cfg.AddJsonFile("appsettings.json", optional: true, reloadOnChange: false);
                })
                .UseSerilog()
                .ConfigureServices((ctx, services) =>
                {
                    var cfg = ctx.Configuration;
                    var dbPath = cfg["Database:Path"] ?? "hydraulic.db";

                    // 显式注册 Serilog.ILogger：RetentionHostedService 等 IHostedService
                    // 在 Host.StartAsync 管线中即解析，不能完全依赖 UseSerilog 的隐式注册时机
                    services.AddSingleton<Serilog.ILogger>(Log.Logger);

                    // Infrastructure
                    services.AddSingleton(new SqliteDatabase(dbPath));
                    services.AddSingleton<IRealTimeDataRepository, SqliteRealTimeDataRepository>();
                    services.AddSingleton<IAlarmRepository, SqliteAlarmRepository>();
                    services.AddSingleton<IAuditLogRepository, SqliteAuditLogRepository>();
                    services.AddSingleton<IAppUserRepository, SqliteAppUserRepository>();

                    // PLC 驱动：配置切换 Fake / S7
                    var useFake = cfg.GetValue("Plc:UseFake", true);
                    services.AddSingleton<IPlcDriver>(_ => useFake
                        ? new SimulationPlcDriver()
                        : new S7PlcDriver(
                            cfg["Plc:IpAddress"] ?? "192.168.0.1",
                            rack: cfg.GetValue("Plc:Rack", 0),
                            slot: cfg.GetValue("Plc:Slot", 1)));

                    // Domain + Application
                    services.AddSingleton(new AlarmEngine(AlarmRuleSet.CreateDefault()));
                    services.AddSingleton<MonitorService>();
                    services.AddSingleton<AlarmPersistenceHandler>();
                    services.AddSingleton<AuthService>();
                    services.AddSingleton<UserManagementService>();
                    services.AddSingleton<ThresholdWriteService>();

                    // 归档 / 导出 / 保留期清理
                    services.AddSingleton<IArchiveStoreFactory, SqliteArchiveStoreFactory>();
                    services.AddSingleton<ArchiveService>();
                    services.AddSingleton<ExportService>();
                    services.AddSingleton<RetentionService>();
                    services.AddHostedService<RetentionHostedService>();

                    // 采集托管服务
                    services.AddHostedService<PlcPollingService>();

                    // ViewModels + Views
                    services.AddSingleton<MainViewModel>();
                    services.AddTransient<LoginViewModel>();
                    services.AddTransient<MonitorViewModel>();
                    services.AddTransient<AlarmsViewModel>();
                    services.AddTransient<HistoryViewModel>();
                    services.AddTransient<SettingsViewModel>();
                    services.AddTransient<UsersViewModel>();
                    services.AddSingleton<MainWindow>();
                })
                .Build();

            await _host.StartAsync();

            // 初始化数据库 + 种子管理员
            var db = _host.Services.GetRequiredService<SqliteDatabase>();
            await db.InitializeAsync();
            await SeedAdminAsync(_host.Services);

            var window = _host.Services.GetRequiredService<MainWindow>();
            window.DataContext = _host.Services.GetRequiredService<MainViewModel>();
            window.Show();
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "应用启动失败");
            try
            {
                File.WriteAllText(
                    Path.Combine(AppContext.BaseDirectory, "startup-error.log"),
                    ex.ToString());
            }
            catch { }
            MessageBox.Show($"启动失败：{ex.Message}", "液压站监控系统", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        if (_host is not null)
        {
            try { await _host.StopAsync(TimeSpan.FromSeconds(5)); } catch { }
            _host.Dispose();
        }
        Log.CloseAndFlush();
        base.OnExit(e);
    }

    /// <summary>首次部署：无任何用户时创建默认管理员 admin / Admin@123（登录后应强制改密）。</summary>
    private static async Task SeedAdminAsync(IServiceProvider services)
    {
        var userRepo = services.GetRequiredService<IAppUserRepository>();
        var existing = await userRepo.ListAllAsync();
        if (existing.Count > 0) return;

        await userRepo.InsertAsync(new AppUser(
            Id: 0,
            UserName: "admin",
            DisplayName: "系统管理员",
            PasswordHash: PasswordHasher.Hash("Admin@123"),
            Role: UserRole.Admin,
            IsEnabled: true,
            FailedCount: 0,
            LockedUntil: null,
            CreatedAt: DateTimeOffset.UtcNow,
            LastLoginAt: null));

        Log.Information("已创建默认管理员账号 admin（首次部署）");
    }
}
