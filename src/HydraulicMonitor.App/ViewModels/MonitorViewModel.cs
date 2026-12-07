using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using HydraulicMonitor.Application.Monitoring;
using HydraulicMonitor.Contracts.Infrastructure;
using HydraulicMonitor.Contracts.Plc;

namespace HydraulicMonitor.App.ViewModels;

/// <summary>
/// 主监控页：实时数值、连接状态、活动报警横幅、10 分钟双轴趋势（自绘 TrendChart）。
/// 采集事件在线程池线程触发，本类负责 Dispatcher 编组。
/// </summary>
public sealed partial class MonitorViewModel : ViewModelBase, IDisposable
{
    private const int TrendCapacity = 600; // 10 min @1Hz

    private readonly MonitorService _monitor;
    private readonly IAlarmRepository _alarmRepo;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _alarmTimer;

    [ObservableProperty] private double _pressure;
    [ObservableProperty] private double _temperature;
    [ObservableProperty] private int _level;
    [ObservableProperty] private bool _pumpRunning;
    [ObservableProperty] private bool _pumpFault;
    [ObservableProperty] private string _connectionText = "未连接";
    [ObservableProperty] private string _connectionColor = "Gray";
    [ObservableProperty] private string _lastUpdateText = "--";
    [ObservableProperty] private string _alarmBanner = "";
    [ObservableProperty] private ObservableCollection<AlarmEventRow> _activeAlarms = new();

    /// <summary>趋势数据（自绘 TrendChart 绑定，集合变化自动重绘）。</summary>
    public ObservableCollection<double> PressurePoints { get; } = new();
    public ObservableCollection<double> TempPoints { get; } = new();

    public MonitorViewModel(MonitorService monitor, IAlarmRepository alarmRepo)
    {
        _monitor = monitor;
        _alarmRepo = alarmRepo;
        _dispatcher = System.Windows.Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;

        _monitor.SnapshotReceived += OnSnapshot;
        _monitor.AlarmTransitioned += OnAlarmTransition;

        _alarmTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _alarmTimer.Tick += async (_, _) => await RefreshAlarmsAsync();
        _alarmTimer.Start();

        _ = RefreshAlarmsAsync();
        RefreshConnection();
    }

    private void OnSnapshot(object? sender, PlcSnapshot snapshot)
    {
        _dispatcher.BeginInvoke(() =>
        {
            Pressure = snapshot.PressureMpa;
            Temperature = snapshot.TemperatureC;
            Level = snapshot.LevelPercent;
            PumpRunning = snapshot.PumpRunning;
            PumpFault = snapshot.PumpFault;
            LastUpdateText = snapshot.TimestampUtc.ToLocalTime().ToString("HH:mm:ss");
            RefreshConnection();

            PressurePoints.Add(snapshot.PressureMpa);
            TempPoints.Add(snapshot.TemperatureC);
            if (PressurePoints.Count > TrendCapacity) PressurePoints.RemoveAt(0);
            if (TempPoints.Count > TrendCapacity) TempPoints.RemoveAt(0);
        });
    }

    private void OnAlarmTransition(object? sender, Domain.Alarms.AlarmTransition t)
    {
        _dispatcher.BeginInvoke(async () => await RefreshAlarmsAsync());
    }

    private void RefreshConnection()
    {
        var state = _monitor.ConnectionState;
        ConnectionText = state switch
        {
            PlcConnectionState.Connected => "PLC 已连接",
            PlcConnectionState.Connecting => "连接中…",
            PlcConnectionState.Faulted => "通信故障",
            _ => "未连接",
        };
        ConnectionColor = state == PlcConnectionState.Connected ? "LimeGreen" : "OrangeRed";
    }

    private async Task RefreshAlarmsAsync()
    {
        try
        {
            var open = await _alarmRepo.QueryOpenAsync();
            await _dispatcher.InvokeAsync(() =>
            {
                ActiveAlarms = new ObservableCollection<AlarmEventRow>(open);
                AlarmBanner = open.Count > 0
                    ? $"⚠ {open.Count} 条活动报警：" + string.Join("；", open.Take(3).Select(a => a.Message))
                    : "";
            });
        }
        catch
        {
            // 刷新失败忽略，下轮再试
        }
    }

    public void Dispose()
    {
        _alarmTimer.Stop();
        _monitor.SnapshotReceived -= OnSnapshot;
        _monitor.AlarmTransitioned -= OnAlarmTransition;
    }
}
