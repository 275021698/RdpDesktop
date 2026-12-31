using Avalonia.Controls;
using Avalonia.Interactivity;

namespace RdpDesktop.Views;

/// <summary>连接前的密码补录框（连接记录没有保存密码时弹出）。</summary>
public partial class CredentialsWindow : Window
{
    public CredentialsWindow(string connectionName, string username)
    {
        InitializeComponent();

        var who = string.IsNullOrWhiteSpace(username) ? "" : $"（用户 {username}）";
        HintText.Text = $"「{connectionName}」{who}没有保存密码，请输入本次连接使用的密码。";
        PwBox.Focus();
    }

    public string Password => PwBox.Text ?? "";

    public bool SavePassword => SaveBox.IsChecked == true;

    private void OnOkClick(object? sender, RoutedEventArgs e)
    {
        if (Password.Length == 0)
        {
            ErrorText.Text = "密码不能为空";
            ErrorText.IsVisible = true;
            return;
        }

        Close(true);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);
}
