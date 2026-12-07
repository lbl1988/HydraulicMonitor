using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HydraulicMonitor.Application.Auth;
using HydraulicMonitor.Contracts.Auth;

namespace HydraulicMonitor.App.ViewModels;

/// <summary>登录页 ViewModel。</summary>
public sealed partial class LoginViewModel : ViewModelBase
{
    private readonly AuthService _auth;

    [ObservableProperty]
    private string _userName = "";

    [ObservableProperty]
    private string _password = "";

    [ObservableProperty]
    private string _errorMessage = "";

    [ObservableProperty]
    private bool _isBusy;

    public string VersionText => $"液压站监控系统 v{GetType().Assembly.GetName().Version?.ToString(3) ?? "1.0.0"}";

    public event EventHandler<UserSession>? LoginSucceeded;

    public LoginViewModel(AuthService auth)
    {
        _auth = auth;
    }

    [RelayCommand]
    private async Task LoginAsync()
    {
        if (IsBusy) return;
        ErrorMessage = "";

        if (string.IsNullOrWhiteSpace(UserName))
        {
            ErrorMessage = "请输入用户名";
            return;
        }

        try
        {
            IsBusy = true;
            var result = await _auth.LoginAsync(UserName.Trim(), Password);

            switch (result.Outcome)
            {
                case AuthOutcome.Success:
                    Password = "";
                    LoginSucceeded?.Invoke(this, result.Session!);
                    break;
                case AuthOutcome.LockedOut:
                    ErrorMessage = result.LockedUntil is { } until
                        ? $"账号已锁定，请于 {until.ToLocalTime():HH:mm:ss} 后重试"
                        : "账号已锁定，请稍后重试";
                    break;
                case AuthOutcome.Disabled:
                    ErrorMessage = "账号已被禁用，请联系管理员";
                    break;
                default:
                    ErrorMessage = result.FailedCount > 0
                        ? $"用户名或密码错误（第 {result.FailedCount} 次失败，{AuthService.MaxFailedAttempts} 次后锁定）"
                        : "用户名或密码错误";
                    break;
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"登录失败：{ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }
}
