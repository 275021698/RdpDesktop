using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using RdpDesktop.Models;

namespace RdpDesktop.Views;

public partial class ConnectionEditorWindow : Window
{
    private static readonly string[] Icons =
    [
        "🖥️", "💻", "📟", "🌐", "📡", "🛰️", "🗄️", "🗃️", "🔌", "⚙️",
        "📦", "🏠", "🏢", "🏭", "🔐", "🗝️", "📹", "📈", "🛠️", "🚀",
    ];

    private readonly ConnectionProfile _profile;
    private string _selectedIcon;

    public ConnectionEditorWindow(ConnectionProfile profile)
    {
        InitializeComponent();

        _profile = profile;
        _selectedIcon = string.IsNullOrEmpty(profile.Icon) ? Icons[0] : profile.Icon;

        NameBox.Text = profile.Name;
        HostBox.Text = profile.Host;
        PortBox.Text = profile.Port > 0 ? profile.Port.ToString() : "3389";
        UsernameBox.Text = profile.Username;
        PasswordBox.Text = profile.Password;
        NoteBox.Text = profile.Note;

        BuildIconList();
    }

    private void BuildIconList()
    {
        foreach (var icon in Icons)
        {
            var button = new Button
            {
                Content = icon,
                Tag = icon,
                FontSize = 17,
                MinWidth = 38,
                MinHeight = 34,
                Margin = new Thickness(0, 0, 6, 6),
                Padding = new Thickness(4),
            };
            button.Click += OnIconClick;
            IconList.Items.Add(button);
        }

        UpdateIconSelection();
    }

    private void OnIconClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string icon })
        {
            _selectedIcon = icon;
            UpdateIconSelection();
        }
    }

    private void UpdateIconSelection()
    {
        foreach (var item in IconList.Items)
        {
            if (item is not Button button)
                continue;

            var selected = Equals(button.Tag, _selectedIcon);
            button.Background = selected ? new SolidColorBrush(Color.Parse("#2E5FA3")) : Brushes.Transparent;
            button.BorderThickness = selected ? new Thickness(1) : new Thickness(0);
            button.BorderBrush = selected ? new SolidColorBrush(Color.Parse("#4B8BE0")) : Brushes.Transparent;
        }
    }

    private void OnOkClick(object? sender, RoutedEventArgs e)
    {
        ErrorText.IsVisible = false;

        var name = NameBox.Text?.Trim() ?? "";
        var host = HostBox.Text?.Trim() ?? "";
        var portText = PortBox.Text?.Trim() ?? "";

        if (name.Length == 0)
        {
            ShowError("名称不能为空");
            return;
        }

        if (host.Length == 0)
        {
            ShowError("IP / 主机名不能为空");
            return;
        }

        if (!int.TryParse(portText, out var port) || port is < 1 or > 65535)
        {
            ShowError("端口必须是 1-65535 的数字");
            return;
        }

        _profile.Icon = _selectedIcon;
        _profile.Name = name;
        _profile.Host = host;
        _profile.Port = port;
        _profile.Username = UsernameBox.Text?.Trim() ?? "";
        _profile.Password = PasswordBox.Text ?? "";
        _profile.Note = NoteBox.Text ?? "";

        Close(true);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);

    /// <summary>标题栏自绘关闭（NoChrome 下无系统按钮），等同取消。</summary>
    private void OnTitleCloseClick(object? sender, RoutedEventArgs e) => Close(false);

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.IsVisible = true;
    }
}
