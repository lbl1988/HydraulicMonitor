using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HydraulicMonitor.Application.Exporting;
using HydraulicMonitor.Contracts.Infrastructure;

namespace HydraulicMonitor.App.ViewModels;

/// <summary>历史查询页：时间段查询 + CSV 导出 + Excel 导出（后台 + 进度 + 取消）。</summary>
public sealed partial class HistoryViewModel : ViewModelBase
{
    private readonly IRealTimeDataRepository _rtRepo;
    private readonly ExportService _exportService;
    private readonly MainViewModel _main;
    private CancellationTokenSource? _exportCts;

    [ObservableProperty] private DateTime _from = DateTime.Now.AddHours(-1);
    [ObservableProperty] private DateTime _to = DateTime.Now;
    [ObservableProperty] private ObservableCollection<RealTimeDataRow> _rows = new();
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private double _exportProgress;
    [ObservableProperty] private bool _isExporting;

    public HistoryViewModel(IRealTimeDataRepository rtRepo, ExportService exportService, MainViewModel main)
    {
        _rtRepo = rtRepo;
        _exportService = exportService;
        _main = main;
    }

    [RelayCommand]
    private async Task QueryAsync()
    {
        try
        {
            var rows = await _rtRepo.QueryRangeAsync(
                new DateTimeOffset(From.ToUniversalTime(), TimeSpan.Zero),
                new DateTimeOffset(To.ToUniversalTime(), TimeSpan.Zero));
            Rows = new ObservableCollection<RealTimeDataRow>(rows);
            StatusText = $"查询到 {rows.Count} 条记录";
        }
        catch (Exception ex)
        {
            StatusText = $"查询失败：{ex.Message}";
        }
    }

    [RelayCommand]
    private async Task ExportCsvAsync()
    {
        if (Rows.Count == 0)
        {
            StatusText = "无数据可导出，请先查询";
            return;
        }

        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "HydraulicExports");
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, $"history_{DateTime.Now:yyyyMMdd_HHmmss}.csv");

            var sb = new StringBuilder();
            sb.AppendLine("TsUtc,Pressure,Temperature,Level,PumpRunning,Quality");
            foreach (var r in Rows)
            {
                sb.AppendLine($"{r.TsUtc},{r.Pressure},{r.Temperature},{r.Level},{r.PumpRunning},{r.Quality}");
            }
            await File.WriteAllTextAsync(file, sb.ToString(), Encoding.UTF8);
            StatusText = $"已导出 {Rows.Count} 条到 {file}";
        }
        catch (Exception ex)
        {
            StatusText = $"导出失败：{ex.Message}";
        }
    }

    [RelayCommand]
    private async Task ExportExcelAsync()
    {
        if (IsExporting) return;

        var operatorName = _main.Session?.UserName ?? "Unknown";
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "HydraulicExports");
        var file = Path.Combine(dir, $"history_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx");

        _exportCts = new CancellationTokenSource();
        var progress = new Progress<double>(v => ExportProgress = v);

        try
        {
            IsExporting = true;
            ExportProgress = 0;
            StatusText = "正在导出 Excel…";

            // 后台执行（CPU 密集 + IO），不阻塞 UI
            var count = await Task.Run(() => _exportService.ExportHistoryAsync(
                new DateTimeOffset(From.ToUniversalTime(), TimeSpan.Zero),
                new DateTimeOffset(To.ToUniversalTime(), TimeSpan.Zero),
                file, operatorName, progress, _exportCts.Token));

            StatusText = $"Excel 导出完成：{count} 行 → {file}";
        }
        catch (OperationCanceledException)
        {
            StatusText = "导出已取消";
        }
        catch (Exception ex)
        {
            StatusText = $"Excel 导出失败：{ex.Message}";
        }
        finally
        {
            IsExporting = false;
            _exportCts?.Dispose();
            _exportCts = null;
        }
    }

    [RelayCommand]
    private void CancelExport() => _exportCts?.Cancel();
}
