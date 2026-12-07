using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HydraulicMonitor.Contracts.Infrastructure;

namespace HydraulicMonitor.App.ViewModels;

/// <summary>报警页：活动/历史报警列表 + 确认。</summary>
public sealed partial class AlarmsViewModel : ViewModelBase
{
    private readonly IAlarmRepository _alarmRepo;

    [ObservableProperty] private ObservableCollection<AlarmEventRow> _openAlarms = new();
    [ObservableProperty] private ObservableCollection<AlarmEventRow> _historyAlarms = new();
    [ObservableProperty] private AlarmEventRow? _selectedOpen;
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private string _ackUser = "";

    public AlarmsViewModel(IAlarmRepository alarmRepo)
    {
        _alarmRepo = alarmRepo;
        _ = RefreshAsync();
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        try
        {
            var open = await _alarmRepo.QueryOpenAsync();
            var history = await _alarmRepo.QueryHistoryAsync(
                DateTimeOffset.UtcNow.AddDays(-7), DateTimeOffset.UtcNow);
            OpenAlarms = new ObservableCollection<AlarmEventRow>(open);
            HistoryAlarms = new ObservableCollection<AlarmEventRow>(history);
            StatusText = $"活动 {open.Count} 条，近 7 天历史 {history.Count} 条";
        }
        catch (Exception ex)
        {
            StatusText = $"查询失败：{ex.Message}";
        }
    }

    [RelayCommand]
    private async Task AcknowledgeAsync()
    {
        if (SelectedOpen is null)
        {
            StatusText = "请先选择一条活动报警";
            return;
        }
        if (string.IsNullOrWhiteSpace(AckUser))
        {
            StatusText = "请输入确认人用户名";
            return;
        }

        try
        {
            var affected = await _alarmRepo.MarkAckedAsync(
                SelectedOpen.AlarmCode, DateTimeOffset.UtcNow, AckUser.Trim());
            StatusText = affected > 0 ? "已确认" : "该报警已恢复或不存在";
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            StatusText = $"确认失败：{ex.Message}";
        }
    }
}
