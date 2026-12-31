using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace RdpDesktop.Views;

/// <summary>通用确认弹窗（当前用于删除连接防误触）。返回 true 表示用户确认。</summary>
public partial class ConfirmWindow : Window
{
    public ConfirmWindow(string message)
    {
        InitializeComponent();
        MessageText.Text = message;
    }

    private void OnOkClick(object? sender, RoutedEventArgs e) => Close(true);

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);

    /// <summary>NoChrome 下无系统按钮，标题栏自绘关闭（等同取消）。</summary>
    private void OnTitleCloseClick(object? sender, RoutedEventArgs e) => Close(false);
}
