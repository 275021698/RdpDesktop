using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using RdpDesktop.Models;
using RdpDesktop.Services;
using System.Collections.ObjectModel;

namespace RdpDesktop.ViewModels;

/// <summary>主窗口：连接列表 + 多会话（标签页/平铺）。</summary>
public partial class MainViewModel : ObservableObject
{
    private readonly ConnectionStore _store = new();

    public MainViewModel()
    {
        foreach (var profile in _store.Load())
            Connections.Add(profile);

        Connections.CollectionChanged += (_, _) => RefreshVisible();
        RefreshVisible();
    }

    public ObservableCollection<ConnectionProfile> Connections { get; } = [];

    /// <summary>按搜索词过滤后展示的连接。</summary>
    public ObservableCollection<ConnectionProfile> VisibleConnections { get; } = [];

    [ObservableProperty]
    private string searchText = "";

    public ObservableCollection<SessionViewModel> Sessions { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedConnection))]
    private ConnectionProfile? selectedConnection;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveSession))]
    private SessionViewModel? activeSession;

    [ObservableProperty]
    private bool isTiled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SidebarToggleGlyph))]
    private bool sidebarVisible = true;

    /// <summary>折叠把手的箭头：展开时朝左（点击收起），收起时朝右（点击展开）。</summary>
    public string SidebarToggleGlyph => SidebarVisible ? "‹" : "›";

    public bool HasSelectedConnection => SelectedConnection is not null;

    public bool HasActiveSession => ActiveSession is not null;

    partial void OnSearchTextChanged(string value) => RefreshVisible();

    public bool NoMatch => Connections.Count > 0 && VisibleConnections.Count == 0;

    private void RefreshVisible()
    {
        var keyword = SearchText.Trim();
        var previous = SelectedConnection;

        VisibleConnections.Clear();
        foreach (var profile in Connections)
        {
            if (keyword.Length == 0
                || profile.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                || profile.Host.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                || profile.Username.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                || profile.Note.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                VisibleConnections.Add(profile);
            }
        }

        // 集合 Clear/重建会把选中项短暂打回 null，这里重新断言：
        // 仍可见的保持选中，被过滤掉的取消选中（否则按钮仍处于可用状态）
        if (previous is not null)
            SelectedConnection = VisibleConnections.Contains(previous) ? previous : null;

        OnPropertyChanged(nameof(NoMatch));
    }

    // ---- 连接记录管理 ----

    public void AddConnection(ConnectionProfile profile)
    {
        Connections.Add(profile);
        _store.Save(Connections);
    }

    public void UpdateConnection(ConnectionProfile original, ConnectionProfile edited)
    {
        var index = Connections.IndexOf(original);
        if (index < 0)
            return;
        Connections[index] = edited;
        _store.Save(Connections);
    }

    public void DeleteConnection()
    {
        if (SelectedConnection is { } target)
            DeleteConnection(target);
    }

    public void DeleteConnection(ConnectionProfile target)
    {
        Connections.Remove(target);
        _store.Save(Connections);
    }

    /// <summary>立即落盘（如刚补录了密码）。</summary>
    public void SaveConnections() => _store.Save(Connections);

    // ---- 列表排序（上移/下移 + 拖动换位）----

    /// <summary>把 target 在可见列表中上移（-1）/下移（+1），以相邻可见项为参照落位，然后落盘。</summary>
    public void MoveConnection(ConnectionProfile target, int direction)
    {
        var cur = VisibleConnections.IndexOf(target);
        if (cur < 0)
            return;
        var dest = cur + direction;
        if (dest < 0 || dest >= VisibleConnections.Count)
            return;
        MoveRelative(target, VisibleConnections[dest], direction > 0);
    }

    /// <summary>拖动换位：把 target 移到可见列表的 index 槽位（原占位项相应让位），然后落盘。</summary>
    public void MoveConnectionTo(ConnectionProfile target, int index)
    {
        var cur = VisibleConnections.IndexOf(target);
        if (cur < 0 || index < 0 || index >= VisibleConnections.Count || index == cur)
            return;
        MoveRelative(target, VisibleConnections[index], index > cur);
    }

    /// <summary>
    /// 在主列表中把 target 移到 anchor 前/后。搜索过滤时隐藏项不参与，
    /// 但落位仍写回主列表顺序（ObservableCollection.Move 会触发 RefreshVisible）。
    /// </summary>
    private void MoveRelative(ConnectionProfile target, ConnectionProfile anchor, bool after)
    {
        var cur = Connections.IndexOf(target);
        var a = Connections.IndexOf(anchor);
        if (cur < 0 || a < 0 || cur == a)
            return;

        // Move(old, new) 的 newIndex 是移除后集合中的最终下标
        var final = after
            ? (cur < a ? a : a + 1)
            : (cur < a ? a - 1 : a);
        if (final == cur)
            return;

        Connections.Move(cur, final);
        SaveConnections();
    }

    // ---- 会话管理 ----

    /// <summary>连续自动重连（重建控件）的上限；登录成功后计数清零。</summary>
    private const int MaxRetryAttempts = 5;

    public SessionViewModel? Connect(ConnectionProfile profile)
    {
        // 同一连接已打开则切换到已有会话
        var existing = Sessions.FirstOrDefault(s => s.Profile.Id == profile.Id);
        if (existing is not null)
        {
            ActiveSession = existing;
            return existing;
        }

        var session = new SessionViewModel(profile);
        // 断开重连策略：非用户主动断开时销毁旧控件、用全新会话重连。
        // 实测复用刚断开的 mstscax 控件再 Connect() 会触发其内部状态崩溃（0xC0000409），
        // 而“全新创建控件再连”（与手动双击连接同路径）从不崩。
        session.Session.Disconnected += _ => OnSessionDropped(session);
        session.Session.LoginCompleted += () => session.RetryAttempt = 0;
        // 子进程崩溃（mstscax 内部缺陷）只死宿主进程：按与断开相同的策略重建
        session.Session.Crashed += () => OnSessionDropped(session);
        Sessions.Add(session);
        ActiveSession = session;
        return session;
    }

    /// <summary>会话断开后的自动重连：在 UI 线程销毁旧会话视图并以同一连接配置重建控件重连。</summary>
    private void OnSessionDropped(SessionViewModel dropped)
    {
        // Disconnected 在 COM 回调线程触发，窗口/会话的创建销毁必须回 UI 线程
        Dispatcher.UIThread.Post(() =>
        {
            if (dropped.Session.UserRequestedDisconnect)
                return; // 用户主动断开/关闭
            if (!Sessions.Contains(dropped))
                return; // 已被关闭或已进入重连流程

            var attempt = dropped.RetryAttempt + 1;
            if (attempt > MaxRetryAttempts)
                return; // 连续 5 次未登录成功：停在“已断开”，由用户手动重连

            var profile = dropped.Profile;
            var wasActive = ActiveSession == dropped;
            var previousActive = ActiveSession;

            CloseSession(dropped);

            var fresh = Connect(profile);
            if (fresh is not null && !ReferenceEquals(fresh, dropped))
                fresh.RetryAttempt = attempt;

            // 用户原本停在别的标签上时，不抢占活动标签
            if (!wasActive && previousActive is not null && Sessions.Contains(previousActive))
                ActiveSession = previousActive;
        });
    }

    public void CloseSession(SessionViewModel session)
    {
        if (ActiveSession == session)
        {
            var remaining = Sessions.Where(s => s != session).ToList();
            ActiveSession = remaining.LastOrDefault();
        }

        Sessions.Remove(session);
        SyncSessionVisibility();
        session.DisposeSession();
    }

    partial void OnActiveSessionChanged(SessionViewModel? value)
    {
        SyncSessionVisibility();
        // 切到某个会话就把键盘焦点交给它的远程画面：否则焦点停在标签/按钮上，
        // 打字全进 Avalonia，远程收不到（只能用鼠标点的根因）
        value?.Session.SendFocus();
    }

    partial void OnIsTiledChanged(bool value) => SyncSessionVisibility();

    private void SyncSessionVisibility()
    {
        foreach (var session in Sessions)
        {
            session.IsVisible = IsTiled || session == ActiveSession;
            session.IsActive = session == ActiveSession;
        }
    }

    /// <summary>退出：释放全部 RDP 会话。</summary>
    public void Shutdown()
    {
        foreach (var session in Sessions)
            session.DisposeSession();
        Sessions.Clear();
    }
}
