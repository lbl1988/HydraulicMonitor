using System.Windows.Controls;
using HydraulicMonitor.App.ViewModels;

namespace HydraulicMonitor.App.Views;

public partial class LoginView : UserControl
{
    public LoginView()
    {
        InitializeComponent();
    }

    private void PwdBox_PasswordChanged(object sender, System.Windows.RoutedEventArgs e)
    {
        if (DataContext is LoginViewModel vm)
        {
            vm.Password = PwdBox.Password;
        }
    }
}
