using System.ComponentModel;
using System.Windows;
using System.Windows.Media;

namespace ReviewTool.UI;

/// <summary>
/// 施工图智能审图助手独立非模态弹窗：与 XY工具箱 侧边栏解耦，支持自由拖拽、独立调整宽高且不阻塞 CAD 绘图与视图操作。
/// </summary>
public sealed class ReviewToolWindow : Window
{
    private bool _allowClose;

    public ReviewToolWindow(ReviewPanelControl content)
    {
        Title = "施工图智能审图助手";
        Width = 620;
        Height = 720;
        MinWidth = 420;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.CanResize;
        ShowInTaskbar = false;
        Background = new SolidColorBrush(Color.FromRgb(0xF7, 0xF8, 0xFA));
        Content = content;
        Closing += OnWindowClosing;
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_allowClose)
            return;

        // 点右上角关闭时仅隐藏弹窗，保留当前审查结果，下次点 ST / 智能审图可秒开复用
        e.Cancel = true;
        Hide();
    }

    public void ForceClose()
    {
        _allowClose = true;
        Content = null;
        Close();
    }
}
