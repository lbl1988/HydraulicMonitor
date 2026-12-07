using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HydraulicMonitor.Application.Archiving;
using HydraulicMonitor.Application.Thresholds;
using HydraulicMonitor.Contracts.Auth;
using HydraulicMonitor.Contracts.Plc;

namespace HydraulicMonitor.App.ViewModels;

/// <summary>阈值设置页（工程师及以上）：读当前值、编辑、校验、下发；按月归档入口。</summary>
public sealed partial class SettingsViewModel : ViewModelBase
{
    private readonly ThresholdWriteService _writeService;
    private readonly ArchiveService _archiveService;
    private readonly IPlcDriver _driver;
    private readonly MainViewModel _main;

    [ObservableProperty] private double _pressureHi;
    [ObservableProperty] private double _pressureHiClear;
    [ObservableProperty] private double _temperatureHi;
    [ObservableProperty] private double _temperatureHiClear;
    [ObservableProperty] private int _levelLo;
    [ObservableProperty] private int _levelLoClear;
    [ObservableProperty] private short _configVersion;
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private bool _canEdit;
    [ObservableProperty] private string _archiveMonth = DateTime.Now.AddMonths(-1).ToString("yyyy-MM");
    [ObservableProperty] private string _archiveStatus = "";

    public SettingsViewModel(
        ThresholdWriteService writeService,
        ArchiveService archiveService,
        IPlcDriver driver,
        MainViewModel main)
    {
        _writeService = writeService;
        _archiveService = archiveService;
        _driver = driver;
        _main = main;
        CanEdit = main.Session?.HasPermission(Permission.WriteThresholds) == true;
        _ = LoadAsync();
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            var t = await _driver.ReadThresholdsAsync();
            PressureHi = t.PressureHi;
            PressureHiClear = t.PressureHiClear;
            TemperatureHi = t.TemperatureHi;
            TemperatureHiClear = t.TemperatureHiClear;
            LevelLo = t.LevelLo;
            LevelLoClear = t.LevelLoClear;
            ConfigVersion = t.ConfigVersion;
            StatusText = "已加载 PLC 当前阈值";
        }
        catch (Exception ex)
        {
            StatusText = $"读取阈值失败：{ex.Message}";
        }
    }

    [RelayCommand]
    private async Task SubmitAsync(string? force)
    {
        // CommandParameter 从 XAML 传入的是字符串（"True"/"False"），不能用 bool 形参直接接收
        var doForce = string.Equals(force, "True", StringComparison.OrdinalIgnoreCase);

        if (_main.Session is null)
        {
            StatusText = "未登录";
            return;
        }

        try
        {
            var desired = new PlcThresholds(
                PressureHi, PressureHiClear, TemperatureHi, TemperatureHiClear,
                (short)LevelLo, (short)LevelLoClear, ConfigVersion);

            var actual = await _writeService.WriteAsync(
                desired, _main.Session.UserName, forceIgnoreWarnings: doForce);

            ConfigVersion = actual.ConfigVersion;
            StatusText = $"下发成功，ConfigVersion={actual.ConfigVersion}";
        }
        catch (ThresholdValidationException ex) when (ex.NeedsConfirmation)
        {
            StatusText = "警告（可用强制下发覆盖）：" + string.Join("；", ex.Warnings);
        }
        catch (ThresholdValidationException ex)
        {
            StatusText = "校验失败：" + string.Join("；", ex.Errors);
        }
        catch (Exception ex)
        {
            StatusText = $"下发失败：{ex.Message}";
        }
    }

    [RelayCommand]
    private async Task ArchiveAsync()
    {
        if (_main.Session is null) { ArchiveStatus = "未登录"; return; }
        if (_main.Session.HasPermission(Permission.Archive) == false)
        {
            ArchiveStatus = "需要工程师及以上权限";
            return;
        }

        // 格式 yyyy-MM（UTC 自然月）
        var parts = ArchiveMonth.Split('-');
        if (parts.Length != 2
            || !int.TryParse(parts[0], out var year)
            || !int.TryParse(parts[1], out var month)
            || month is < 1 or > 12)
        {
            ArchiveStatus = "月份格式应为 yyyy-MM，例如 2026-10";
            return;
        }

        try
        {
            ArchiveStatus = $"正在归档 {year:D4}-{month:D2}…";
            var archiveDir = System.IO.Path.Combine(AppContext.BaseDirectory, "Data", "Archive");
            var result = await _archiveService.ArchiveMonthAsync(
                year, month, archiveDir, _main.Session.UserName);
            ArchiveStatus = $"归档完成：实时 {result.RealTimeRows} 行 / 报警 {result.AlarmRows} 行 → {result.ArchiveFilePath}";
        }
        catch (Exception ex)
        {
            ArchiveStatus = $"归档失败：{ex.Message}";
        }
    }
}
