using System.Windows.Input;
using HydraulicMonitor.App.ViewModels;

namespace HydraulicMonitor.App;

public partial class MainWindow : System.Windows.Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    // 任意键盘/鼠标输入都视为用户活动，刷新自动锁屏计时（规格书 9.2）
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        (DataContext as MainViewModel)?.NotifyActivity();
    }

    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseDown(e);
        (DataContext as MainViewModel)?.NotifyActivity();
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);
        (DataContext as MainViewModel)?.NotifyActivity();
    }
}
