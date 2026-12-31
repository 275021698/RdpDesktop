using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using RdpDesktop.Models;
using RdpDesktop.Services;

namespace RdpDesktop.ViewModels;

/// <summary>一个打开中的 RDP 会话（标签页/平铺的单元）。画面由独立子进程承载，崩溃不拖垮主界面。</summary>
public partial class SessionViewModel : ObservableObject
{
    public SessionViewModel(ConnectionProfile profile)
    {
        Profile = profile;
        Session = new SessionProcess(profile);

        // 子进程事件可能不在 UI 线程，统一切回 UI 线程
        Session.Connecting += () => Dispatcher.UIThread.Post(() => StatusText = "正在连接…");
        Session.Connected += () => Dispatcher.UIThread.Post(() =>
        {
            IsConnected = true;
            StatusText = "已连接";
        });
        Session.Disconnected += reason => Dispatcher.UIThread.Post(() =>
        {
            IsConnected = false;
            StatusText = $"已断开 (0x{reason:X})";
        });
        Session.FatalError += code => Dispatcher.UIThread.Post(() =>
        {
            IsConnected = false;
            StatusText = $"连接错误 {code}";
        });
        Session.LogonError += code => Dispatcher.UIThread.Post(() => StatusText = $"登录错误 0x{code:X}");
        Session.InitFailed += msg => Dispatcher.UIThread.Post(() =>
        {
            IsConnected = false;
            StatusText = msg;
        });

        Session.Start();
        Session.RequestConnect();
    }

    public ConnectionProfile Profile { get; }

    public SessionProcess Session { get; }

    /// <summary>自动重连（重建控件）的连续尝试次数，登录成功时由主窗口清零。</summary>
    public int RetryAttempt { get; set; }

    public string Title => $"{Profile.Icon} {Profile.Name}";

    public string Target => $"{Profile.Host}:{Profile.Port}";

    [ObservableProperty]
    private string statusText = "正在连接…";

    [ObservableProperty]
    private bool isConnected;

    [ObservableProperty]
    private bool isVisible = true;

    /// <summary>是否为当前活动标签（平铺模式下也只有一个活动标签）。</summary>
    [ObservableProperty]
    private bool isActive;

    public void DisposeSession()
    {
        Session.Disconnect();
        Session.Dispose();
    }
}
