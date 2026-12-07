using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HydraulicMonitor.Application.Auth;
using HydraulicMonitor.Contracts.Auth;
using Microsoft.Extensions.DependencyInjection;

namespace HydraulicMonitor.App.ViewModels;

/// <summary>
/// 主窗口 ViewModel：登录导航、页面切换、当前用户、活动报警横幅、连接状态、无操作自动锁屏。
/// </summary>
public sealed partial class MainViewModel : ViewModelBase
{
    /// <summary>无操作锁屏时长（规格书 9.2：5 分钟）。</summary>
    public static readonly TimeSpan AutoLockAfter = TimeSpan.FromMinutes(5);

    private readonly IServiceProvider _services;
    private readonly DispatcherTimer _lockTimer;
    private DateTime _lastActivity = DateTime.Now;

    [ObservableProperty]
    private object? _currentPage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoggedIn))]
    private UserSession? _session;

    [ObservableProperty]
    private string _statusText = "未登录";

    [ObservableProperty]
    private int _activeAlarmCount;

    public bool IsLoggedIn => Session is not null;

    public MainViewModel(IServiceProvider services)
    {
        _services = services;

        _lockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        _lockTimer.Tick += (_, _) => CheckAutoLock();
        _lockTimer.Start();

        NavigateToLogin();
    }

    /// <summary>用户输入活动（MainWindow 输入事件调用），刷新锁屏计时。</summary>
    public void NotifyActivity() => _lastActivity = DateTime.Now;

    private void CheckAutoLock()
    {
        if (Session is null) return;
        if (DateTime.Now - _lastActivity > AutoLockAfter)
        {
            Session = null;
            NavigateToLogin();
            StatusText = "无操作超时，已自动锁屏";
        }
    }

    [RelayCommand]
    private void NavigateToLogin()
    {
        var vm = _services.GetRequiredService<LoginViewModel>();
        vm.LoginSucceeded += OnLoginSucceeded;
        CurrentPage = vm;
        StatusText = "请登录";
    }

    private void OnLoginSucceeded(object? sender, UserSession session)
    {
        Session = session;
        _lastActivity = DateTime.Now; // 登录成功重置锁屏计时
        StatusText = $"{session.DisplayName}（{RoleText(session.Role)}）";
        NavigateMonitor();
    }

    [RelayCommand]
    private void NavigateMonitor() => Navigate<MonitorViewModel>();

    [RelayCommand]
    private void NavigateAlarms() => Navigate<AlarmsViewModel>();

    [RelayCommand]
    private void NavigateHistory() => Navigate<HistoryViewModel>();

    [RelayCommand]
    private void NavigateSettings() => Navigate<SettingsViewModel>();

    [RelayCommand]
    private void NavigateUsers() => Navigate<UsersViewModel>();

    [RelayCommand]
    private void Logout()
    {
        Session = null;
        NavigateToLogin();
    }

    private void Navigate<T>() where T : notnull
    {
        if (Session is null)
        {
            NavigateToLogin();
            return;
        }
        CurrentPage = _services.GetRequiredService<T>();
    }

    public static string RoleText(UserRole role) => role switch
    {
        UserRole.Admin => "管理员",
        UserRole.Engineer => "工程师",
        _ => "操作员",
    };
}
