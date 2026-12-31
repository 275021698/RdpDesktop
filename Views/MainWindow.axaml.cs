using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RdpDesktop.Controls;
using RdpDesktop.Interop;
using RdpDesktop.Models;
using RdpDesktop.Services;
using RdpDesktop.ViewModels;
using System.Collections.Specialized;

namespace RdpDesktop.Views;

public partial class MainWindow : Window
{
    private MainViewModel? _vm;

    public MainWindow()
    {
        InitializeComponent();

        // ListBoxItem 选中时会把 PointerPressed 标记为 Handled，XAML 直接挂的
        // 处理器收不到，这里用 handledEventsToo 强制订阅（冒泡策略不变）。
        const RoutingStrategies routes = RoutingStrategies.Bubble;
        ConnectionList.AddHandler(InputElement.PointerPressedEvent, OnListPointerPressed, routes, handledEventsToo: true);
        ConnectionList.AddHandler(InputElement.PointerMovedEvent, OnListPointerMoved, routes, handledEventsToo: true);
        ConnectionList.AddHandler(InputElement.PointerReleasedEvent, OnListPointerReleased, routes, handledEventsToo: true);

        // 版本号展示：来源为 csproj <Version>（发布前与 installer.iss 的 MyAppVersion 同步更新）
        var ver = typeof(MainWindow).Assembly.GetName().Version;
        if (ver is not null)
        {
            var text = ver.Build >= 0
                ? $"v{ver.Major}.{ver.Minor}.{ver.Build}"
                : $"v{ver.Major}.{ver.Minor}";
            VersionText.Text = text;
            Title = $"远程桌面 {text}"; // 任务栏 / Alt+Tab 也能看到
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_vm is not null)
            _vm.Sessions.CollectionChanged -= OnSessionsChanged;

        _vm = DataContext as MainViewModel;

        if (_vm is not null)
            _vm.Sessions.CollectionChanged += OnSessionsChanged;

        SyncSessions();
    }

    // ---- 会话视图与 Sessions 集合同步 ----

    private void OnSessionsChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncSessions();

    private void SyncSessions()
    {
        if (_vm is null)
            return;

        foreach (var stale in SessionsHost.Children.OfType<RdpSessionView>()
                     .Where(v => v.DataContext is SessionViewModel vm && !_vm.Sessions.Contains(vm))
                     .ToList())
        {
            SessionsHost.Children.Remove(stale);
        }

        var existing = SessionsHost.Children.OfType<RdpSessionView>()
            .Select(v => v.DataContext)
            .ToHashSet();

        foreach (var session in _vm.Sessions)
        {
            if (!existing.Contains(session))
                SessionsHost.Children.Add(new RdpSessionView { DataContext = session });
        }

        EmptyHint.IsVisible = _vm.Sessions.Count == 0;
    }

    // ---- 连接记录操作 ----

    private async void OnAddClick(object? sender, RoutedEventArgs e)
    {
        if (_vm is null)
            return;

        var profile = new ConnectionProfile();
        var ok = await new ConnectionEditorWindow(profile).ShowDialog<bool?>(this);
        if (ok == true)
            _vm.AddConnection(profile);
    }

    private async void OnEditClick(object? sender, RoutedEventArgs e)
    {
        if (_vm is null || _vm.SelectedConnection is not { } original)
            return;

        var edited = original.Clone();
        var ok = await new ConnectionEditorWindow(edited).ShowDialog<bool?>(this);
        if (ok == true)
            _vm.UpdateConnection(original, edited);
    }

    private void OnDeleteClick(object? sender, RoutedEventArgs e)
    {
        DeleteWithConfirm(_vm?.SelectedConnection);
    }

    /// <summary>删除前统一弹确认框（工具栏 / 右键菜单 / Delete 键三个入口共用），防止误触删除。</summary>
    private async void DeleteWithConfirm(ConnectionProfile? profile)
    {
        if (_vm is null || profile is null)
            return;

        var dlg = new ConfirmWindow($"确定要删除连接「{profile.Name}」吗？删除后无法恢复。");
        if (await dlg.ShowDialog<bool?>(this) == true)
            _vm.DeleteConnection(profile);
    }

    private void OnConnectClick(object? sender, RoutedEventArgs e)
    {
        if (_vm?.SelectedConnection is { } profile)
            ConnectProfile(profile);
    }

    private void OnConnectionDoubleTapped(object? sender, RoutedEventArgs e)
    {
        if (_vm?.SelectedConnection is { } profile)
            ConnectProfile(profile);
    }

    /// <summary>
    /// 发起连接；连接记录没有保存密码时先弹密码补录框。
    /// （焦点在远程画面里时键盘事件不进 Avalonia，所以全屏用全局热键，见 OnOpened。）
    /// </summary>
    private async void ConnectProfile(ConnectionProfile profile)
    {
        if (_vm is null)
            return;

        var target = profile;
        if (string.IsNullOrEmpty(profile.Password))
        {
            var dlg = new CredentialsWindow(profile.Name, profile.Username);
            var ok = await dlg.ShowDialog<bool?>(this);
            if (ok != true)
                return;

            if (dlg.SavePassword)
            {
                profile.Password = dlg.Password;
                _vm.SaveConnections();
            }
            else
            {
                // 不保存：克隆一份只给本次会话用，列表记录保持无密码
                target = profile.Clone();
                target.Password = dlg.Password;
            }
        }

        _vm.Connect(target);
    }

    // ---- 左侧栏折叠 ----

    private void OnToggleSidebarClick(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null)
            _vm.SidebarVisible = !_vm.SidebarVisible;
    }

    // ---- 连接列表右键菜单 ----
    // ListBoxItem 按下时会捕获指针，右键抬起 / ContextRequested 事件从 ListBoxItem
    // 起泡，绕过条目内部的 Grid，所以处理器与菜单都挂在 ListBox 一级。

    private void OnListContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        TryOpenItemMenu(e.Source);
        e.Handled = true;
    }

    /// <summary>从事件源沿视觉树向上找条目对应的连接记录，把记录写进菜单项后打开右键菜单。</summary>
    private void TryOpenItemMenu(object? source)
    {
        if (ConnectionList.ContextFlyout is not MenuFlyout menu)
            return;

        ConnectionProfile? profile = null;
        Control? anchor = null;
        if (source is Visual visual)
        {
            for (var v = visual; v is not null; v = v.GetVisualParent())
            {
                if (v is Control { DataContext: ConnectionProfile found } control)
                {
                    profile = found;
                    anchor = control;
                    break;
                }
                if (ReferenceEquals(v, ConnectionList))
                    break;
            }
        }

        if (profile is null)
            return;

        // 按当前位置决定“上移/下移”是否可用（到头的那项置灰）
        var idx = _vm?.VisibleConnections.IndexOf(profile) ?? -1;
        var count = _vm?.VisibleConnections.Count ?? 0;
        foreach (var item in menu.Items)
        {
            if (item is MenuItem mi)
            {
                mi.Tag = profile;
                if (mi.Header is string header)
                {
                    if (header == "上移")
                        mi.IsEnabled = idx > 0;
                    else if (header == "下移")
                        mi.IsEnabled = idx < count - 1;
                }
            }
        }

        if (!menu.IsOpen)
        {
            // 以条目本身为锚点，菜单出现在行下方（贴近鼠标）
            menu.ShowAt(anchor ?? ConnectionList);
        }
    }

    private void OnCtxConnect(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: ConnectionProfile profile })
            ConnectProfile(profile);
    }

    private async void OnCtxEdit(object? sender, RoutedEventArgs e)
    {
        if (_vm is null || sender is not Control { Tag: ConnectionProfile original })
            return;

        var edited = original.Clone();
        var ok = await new ConnectionEditorWindow(edited).ShowDialog<bool?>(this);
        if (ok == true)
            _vm.UpdateConnection(original, edited);
    }

    private void OnCtxDelete(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: ConnectionProfile target })
            DeleteWithConfirm(target);
    }

    private void OnCtxMoveUp(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: ConnectionProfile profile })
            _vm?.MoveConnection(profile, -1);
    }

    private void OnCtxMoveDown(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: ConnectionProfile profile })
            _vm?.MoveConnection(profile, +1);
    }

    // ---- 拖动换位 ----
    // 按下时不吞事件（保持 ListBox 正常选中），超过阈值后捕获指针，
    // 指针移动过程中实时换位（每次 Move 会触发刷新并落盘）。

    private ConnectionProfile? _dragProfile;
    private bool _dragActive;
    private Point _dragStart;
    private const double DragThreshold = 8;

    private void OnListPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(ConnectionList).Properties.IsLeftButtonPressed)
            return; // 右键留给上下文菜单

        _dragProfile = FindProfile(e.Source);
        _dragActive = false;
        _dragStart = e.GetPosition(ConnectionList);
    }

    private void OnListPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragProfile is null || _vm is null)
            return;

        if (!e.GetCurrentPoint(ConnectionList).Properties.IsLeftButtonPressed)
        {
            EndDrag(e);
            return;
        }

        var pos = e.GetPosition(ConnectionList);
        if (!_dragActive)
        {
            var dx = pos.X - _dragStart.X;
            var dy = pos.Y - _dragStart.Y;
            if (dx * dx + dy * dy < DragThreshold * DragThreshold)
                return;

            _dragActive = true;
            ConnectionList.Cursor = new Cursor(StandardCursorType.SizeAll);
            e.Pointer.Capture(ConnectionList);
        }

        var anchor = ProfileAt(pos);
        var idx = anchor is null ? -1 : _vm.VisibleConnections.IndexOf(anchor);
        if (idx >= 0)
            _vm.MoveConnectionTo(_dragProfile, idx);
    }

    private void OnListPointerReleased(object? sender, PointerReleasedEventArgs e) => EndDrag(e);

    private void EndDrag(PointerEventArgs e)
    {
        if (_dragProfile is null)
            return;

        e.Pointer.Capture(null);
        ConnectionList.Cursor = Cursor.Default;
        _dragProfile = null;
        _dragActive = false;
    }

    /// <summary>从事件源沿视觉树向上找条目对应的连接记录（到 ListBox 为止）。</summary>
    private ConnectionProfile? FindProfile(object? source)
    {
        if (source is not Visual visual)
            return null;

        for (var v = visual; v is not null; v = v.GetVisualParent())
        {
            if (v is Control { DataContext: ConnectionProfile found })
                return found;
            if (ReferenceEquals(v, ConnectionList))
                break;
        }

        return null;
    }

    /// <summary>坐标处条目对应的连接记录（拖动落位判定）。</summary>
    private ConnectionProfile? ProfileAt(Point p) => FindProfile(ConnectionList.GetVisualAt(p));

    // ---- 快捷键（焦点在列表/搜索框时生效；焦点在远程画面里走全局热键）----

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        // 判据：按键是否掉进了主窗口（焦点没到远程时会在这里出现，节流 1 秒 1 条）
        var now = Environment.TickCount64;
        if (now - _lastAvaloniaKeyLogTick >= 1000)
        {
            _lastAvaloniaKeyLogTick = now;
            CrashLogger.Write("Focus", $"按键进Avalonia key={e.Key}");
        }

        if (_vm is null)
            return;

        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);

        if (ctrl && e.Key == Key.N)
        {
            OnAddClick(null, e);
            e.Handled = true;
        }
        else if (ctrl && e.Key == Key.F)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && e.Source is not TextBox)
        {
            DeleteWithConfirm(_vm.SelectedConnection);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && _vm.SelectedConnection is { } target)
        {
            ConnectProfile(target);
            e.Handled = true;
        }
    }

    // ---- 全屏（F11 全局热键：键盘焦点在 OCX 里时 Avalonia 收不到 KeyDown）----

    private const int FullscreenHotkeyId = 0x51;
    private const int HotkeySubclassId = 0x11;
    private IntPtr _hwnd = IntPtr.Zero;
    private NativeMethods.SubclassProcDelegate? _hotkeySubclass; // 保持委托存活（原生回调持有）
    private bool _isFullscreen;
    private WindowState _restoreWindowState = WindowState.Normal;
    private bool _restoreSidebarVisible = true;
    private long _lastAvaloniaKeyLogTick; // 按键日志节流

    // 窗口激活状态只做日志：用于还原“打字时焦点在哪”的时间线
    private void OnWindowActivated(object? sender, EventArgs e) =>
        CrashLogger.Write("Focus", "主窗口激活");

    private void OnWindowDeactivated(object? sender, EventArgs e) =>
        CrashLogger.Write("Focus", "主窗口失活");

    // 焦点回逃探针：记录键盘焦点回到 Avalonia 的确切时刻（配合前后日志定位是谁抢的）
    private void OnWindowGotFocus(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        CrashLogger.Write("Focus", "Avalonia获得键盘焦点");

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        _hwnd = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (_hwnd == IntPtr.Zero)
            return;

        // 扩展客户区后，右上角系统按钮仍由 DWM 绘制：切到深色模式以匹配界面
        var dark = 1;
        if (NativeMethods.DwmSetWindowAttribute(_hwnd, 20, ref dark, sizeof(int)) != 0)
            NativeMethods.DwmSetWindowAttribute(_hwnd, 19, ref dark, sizeof(int));

        _hotkeySubclass = HotkeySubclass;
        NativeMethods.SetWindowSubclass(_hwnd, _hotkeySubclass, new IntPtr(HotkeySubclassId), IntPtr.Zero);
        NativeMethods.RegisterHotKey(_hwnd, FullscreenHotkeyId, 0, NativeMethods.VK_F11);
    }

    private IntPtr HotkeySubclass(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam,
        IntPtr uIdSubclass, IntPtr dwRefData)
    {
        if (msg == NativeMethods.WM_HOTKEY && wParam.ToInt32() == FullscreenHotkeyId)
            Dispatcher.UIThread.Post(ToggleFullscreen);
        return NativeMethods.DefSubclassProc(hWnd, msg, wParam, lParam);
    }

    private void OnFullscreenClick(object? sender, RoutedEventArgs e) => ToggleFullscreen();

    private void ToggleFullscreen()
    {
        if (_isFullscreen)
        {
            // 还原骨架：标题栏 / 折叠把手 / 侧栏 / 标签条 / 边距
            PART_TitleBar.IsVisible = true;
            PART_Root.RowDefinitions[0].Height = new GridLength(40);
            PART_Rail.IsVisible = true;
            PART_Body.ColumnDefinitions[1].Width = new GridLength(26);
            if (_vm is not null)
                _vm.SidebarVisible = _restoreSidebarVisible;
            PART_Tabs.IsVisible = true;
            PART_Content.RowDefinitions[0].Height = new GridLength(42);
            PART_Content.Margin = new Thickness(0, 8, 8, 8);
            ExitFullscreenBtn.IsVisible = false;

            SystemDecorations = Avalonia.Controls.SystemDecorations.Full;
            WindowState = _restoreWindowState;
            _isFullscreen = false;
        }
        else
        {
            _restoreWindowState = WindowState;
            _restoreSidebarVisible = _vm?.SidebarVisible ?? true;

            SystemDecorations = Avalonia.Controls.SystemDecorations.None;
            WindowState = WindowState.Maximized;
            _isFullscreen = true;

            // 隐藏骨架让会话区铺满整窗。容器变大 → 子进程 400ms 防抖后
            // IMsRdpClient8::Reconnect 把远程分辨率也调过来（否则远程画面只居中留灰边）
            PART_TitleBar.IsVisible = false;
            PART_Root.RowDefinitions[0].Height = new GridLength(0);
            PART_Rail.IsVisible = false;
            PART_Body.ColumnDefinitions[1].Width = new GridLength(0);
            if (_vm is not null)
                _vm.SidebarVisible = false;
            PART_Tabs.IsVisible = false;
            PART_Content.RowDefinitions[0].Height = new GridLength(0);
            PART_Content.Margin = new Thickness(0);
            ExitFullscreenBtn.IsVisible = true;
        }
    }

    private void OnCadClick(object? sender, RoutedEventArgs e) =>
        _vm?.ActiveSession?.Session.SendCtrlAltDel();

    // ---- 标签条 ----

    private void OnTabClick(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null && sender is Control { Tag: SessionViewModel session })
            _vm.ActiveSession = session;
    }

    private void OnTabCloseClick(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null && sender is Control { Tag: SessionViewModel session })
            _vm.CloseSession(session);
    }

    /// <summary>标签中键点击 = 关闭该会话。</summary>
    private void OnTabPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is not null
            && e.GetCurrentPoint(null).Properties.IsMiddleButtonPressed
            && sender is Control { Tag: SessionViewModel session })
        {
            _vm.CloseSession(session);
        }
    }

    private void OnTabCtxClose(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null && sender is Control { Tag: SessionViewModel session })
            _vm.CloseSession(session);
    }

    private void OnTabCtxCloseOthers(object? sender, RoutedEventArgs e)
    {
        if (_vm is null || sender is not Control { Tag: SessionViewModel keep })
            return;

        foreach (var other in _vm.Sessions.Where(s => s != keep).ToList())
            _vm.CloseSession(other);

        _vm.ActiveSession = keep;
    }

    // ---- 退出 ----

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (_hwnd != IntPtr.Zero)
        {
            NativeMethods.UnregisterHotKey(_hwnd, FullscreenHotkeyId);
            if (_hotkeySubclass is not null)
                NativeMethods.RemoveWindowSubclass(_hwnd, _hotkeySubclass, new IntPtr(HotkeySubclassId));
        }

        _vm?.Shutdown();
        base.OnClosing(e);
    }
}
