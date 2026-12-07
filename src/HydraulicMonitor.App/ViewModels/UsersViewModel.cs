using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HydraulicMonitor.Application.Auth;
using HydraulicMonitor.Contracts.Auth;

namespace HydraulicMonitor.App.ViewModels;

/// <summary>用户管理页（仅管理员）。</summary>
public sealed partial class UsersViewModel : ViewModelBase
{
    private readonly UserManagementService _svc;
    private readonly MainViewModel _main;

    [ObservableProperty] private ObservableCollection<AppUser> _users = new();
    [ObservableProperty] private AppUser? _selected;
    [ObservableProperty] private string _newUserName = "";
    [ObservableProperty] private string _newDisplayName = "";
    [ObservableProperty] private string _newPassword = "";
    [ObservableProperty] private UserRole _newRole = UserRole.Operator;
    [ObservableProperty] private string _statusText = "";

    public IEnumerable<UserRole> Roles { get; } = Enum.GetValues<UserRole>();

    public UsersViewModel(UserManagementService svc, MainViewModel main)
    {
        _svc = svc;
        _main = main;
        _ = RefreshAsync();
    }

    private UserSession? Session => _main.Session;

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (Session is null) { StatusText = "未登录"; return; }
        try
        {
            var list = await _svc.ListUsersAsync(Session);
            Users = new ObservableCollection<AppUser>(list);
            StatusText = $"共 {list.Count} 个用户";
        }
        catch (Exception ex)
        {
            StatusText = $"加载失败：{ex.Message}";
        }
    }

    [RelayCommand]
    private async Task CreateAsync()
    {
        if (Session is null) return;
        try
        {
            await _svc.CreateUserAsync(Session, NewUserName.Trim(), NewDisplayName.Trim(), NewPassword, NewRole);
            StatusText = $"已创建用户 {NewUserName}";
            NewUserName = NewDisplayName = NewPassword = "";
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            StatusText = $"创建失败：{ex.Message}";
        }
    }

    [RelayCommand]
    private async Task ToggleEnabledAsync()
    {
        if (Session is null || Selected is null) return;
        try
        {
            await _svc.UpdateProfileAsync(
                Session, Selected.UserName, Selected.DisplayName, Selected.Role, !Selected.IsEnabled);
            StatusText = $"已{(Selected.IsEnabled ? "禁用" : "启用")} {Selected.UserName}";
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            StatusText = $"操作失败：{ex.Message}";
        }
    }

    [RelayCommand]
    private async Task ResetPasswordAsync()
    {
        if (Session is null || Selected is null) return;
        if (string.IsNullOrWhiteSpace(NewPassword))
        {
            StatusText = "请输入新密码后再重置";
            return;
        }
        try
        {
            await _svc.ResetPasswordAsync(Session, Selected.UserName, NewPassword);
            StatusText = $"已重置 {Selected.UserName} 的密码";
            NewPassword = "";
        }
        catch (Exception ex)
        {
            StatusText = $"重置失败：{ex.Message}";
        }
    }

    [RelayCommand]
    private async Task DeleteAsync()
    {
        if (Session is null || Selected is null) return;
        try
        {
            await _svc.DeleteUserAsync(Session, Selected.UserName);
            StatusText = $"已删除 {Selected.UserName}";
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            StatusText = $"删除失败：{ex.Message}";
        }
    }
}
