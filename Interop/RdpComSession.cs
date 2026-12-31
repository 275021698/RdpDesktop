using MSTSCLib;
using RdpDesktop.Models;
using RdpDesktop.Services;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace RdpDesktop.Interop;

/// <summary>
/// 一个 RDP ActiveX 会话的完整生命周期：容器窗口 + OLE 就地激活 + 配置 + 连接/断开 + 事件。
/// 不依赖任何 UI 框架（纯 Win32/COM），供 Avalonia 的 NativeControlHost 承载其容器句柄。
/// </summary>
public sealed class RdpComSession : IDisposable
{
    // IMsTscAxEvents 与其 outgoing 包装接口的 IID（mstscax 类型库），FindConnectionPoint 依次尝试
    private static readonly Guid EventsIid = new("336d5562-efa8-482e-8cb3-c5c0fc7a7db6");
    private static readonly Guid EventsEventIid = new("da444af3-c135-3282-b7f2-487657dec0aa");
    // coclass “Microsoft RDP Client Control - version 12”（{945EE98E…} 的 v13 类在 Win10 19041 上
    // DllGetClassObject 返回 CLASS_E_CLASSNOTAVAILABLE 0x80040111，实测 v12 可激活）
    private static readonly Guid CLSID_MsRdpClient12 = new("1DF7C823-B2D4-4B54-975A-F2AC5D7CF8B8");
    private static readonly Guid IID_IOleObject = new("00000112-0000-0000-C000-000000000046");

    private readonly RdpClientSite _site;
    private readonly RdpEventSink _sink = new();
    private NativeMethods.SubclassProcDelegate? _subclass;
    private NativeMethods.SubclassProcDelegate? _ocxSubclass;
    private NativeMethods.SubclassProcDelegate? _inputSubclass; // 保持委托存活（原生回调持有）
    private readonly System.Collections.Generic.List<IntPtr> _hookedWins = new();
    private NativeMethods.LowLevelMouseProcDelegate? _mouseHookProc; // 保持委托存活（原生回调持有）
    private IntPtr _mouseHook;
    private long _lastKeyLogTick; // 按键日志节流（1 秒 1 条）
    private long _lastReconnW, _lastReconnH; // 当前远程分辨率（Resize→Reconnect 防抖比对）
    private bool _reconnecting; // Reconnect 过渡期：期间的断开不当掉线处理（不重建会话）
    private long _reconnectTick;
    private static readonly UIntPtr ResizeReconnectTimerId = new(0x53);

    private IntPtr _container;
    private IntPtr _parentHwnd;
    private IntPtr _ocxWindow;
    private object? _ocx;
    private IOleObjectCaller? _oleObject;
    private IOleInPlaceObjectCaller? _inPlaceObject;
    private IMsRdpClient? _client;
    private IConnectionPoint? _connectionPoint;
    private int _cookie;
    private IConnectionPoint? _propNotifyConnection;
    private int _propNotifyCookie;
    private bool _attached;
    private bool _connectRequested;
    private bool _connectStarted;
    private bool _connected;
    private bool _userRequestedDisconnect;
    private bool _disposed;

    public RdpComSession(ConnectionProfile profile)
    {
        Profile = profile;
        _site = new RdpClientSite(this);
        _subclass = SubclassProc;
    }

    /// <summary>
    /// 用 Avalonia NativeControlHost 传入的父窗口（holder）创建容器并完成 OLE 激活。
    /// WS_CHILD 创建时必须已有有效父窗口（NULL 父窗口会失败 1406），因此容器在此刻才创建。
    /// </summary>
    public IntPtr Initialize(IntPtr parentHwnd)
    {
        if (_disposed)
        {
            InitFailed?.Invoke("会话已释放");
            return IntPtr.Zero;
        }
        if (_container != IntPtr.Zero)
            return _container;

        _container = NativeMethods.CreateWindowExW(
            0, "STATIC", "RdpContainer",
            NativeMethods.WS_CHILD | NativeMethods.WS_VISIBLE | NativeMethods.WS_CLIPCHILDREN | NativeMethods.WS_TABSTOP,
            0, 0, 800, 600,
            parentHwnd, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (_container == IntPtr.Zero)
        {
            InitFailed?.Invoke($"创建容器窗口失败: {Marshal.GetLastWin32Error()}");
            return IntPtr.Zero;
        }

        NativeMethods.SetWindowSubclass(_container, _subclass!, new IntPtr(1), IntPtr.Zero);
        _parentHwnd = parentHwnd;
        InstallMouseHook(); // 不依赖控件内部窗口：点击画面矩形即抢键盘焦点

        try
        {
            ActivateOcx();
            Configure();
            HookEvents();
        }
        catch (Exception ex)
        {
            // 初始化失败只废掉本会话，不让整个程序崩溃；清理本身失败也不能掩盖原始错误
            try
            {
                Dispose();
            }
            catch (Exception dex)
            {
                System.Diagnostics.Debug.WriteLine($"Dispose after init failure: {dex}");
            }
            InitFailed?.Invoke($"会话初始化失败: {ex.Message}");
            return IntPtr.Zero;
        }

        return _container;
    }

    public ConnectionProfile Profile { get; }

    /// <summary>会话状态事件（由 COM 回调线程触发，订阅方负责切换到 UI 线程）。</summary>
    public event Action? Connecting;
    public event Action? Connected;
    public event Action<int>? Disconnected;
    public event Action<int>? FatalError;
    public event Action<int>? LogonError;

    /// <summary>容器/OCX 初始化失败（在 UI 线程触发，会话已废弃但程序继续运行）。</summary>
    public event Action<string>? InitFailed;

    /// <summary>登录真正成功（订阅方可据此清零重连计数）。</summary>
    public event Action? LoginCompleted;

    public IntPtr ContainerHandle => _container;
    public bool IsConnected => _connected;

    /// <summary>是否为用户主动断开（自动重连决策用）。</summary>
    public bool UserRequestedDisconnect => _userRequestedDisconnect;

    /// <summary>NativeControlHost 挂接完成（拿到真实父窗口）。连接由宿主在布局完成后调用 ConnectIfRequested。</summary>
    public void OnHostAttached()
    {
        _attached = true;
    }

    /// <summary>请求连接：已挂接则立即连，否则挂接后自动连。</summary>
    public void RequestConnect()
    {
        _connectRequested = true;
        ConnectIfRequested();
    }

    /// <summary>挂接并完成定位后调用，保证用真实容器尺寸作为远程桌面初始分辨率。</summary>
    public void ConnectIfRequested()
    {
        if (!_connectRequested || !_attached || _connectStarted || _client is null || _disposed)
            return;
        _connectStarted = true;
        _userRequestedDisconnect = false;

        // 初始分辨率 = 窗口所在显示器工作区减去状态栏(25px)，即全屏时画面区的尺寸：
        // 普通窗口更小时控件会自动缩小铺满（缩小方向的缩放有效），全屏时正好 1:1——全程无需重连。
        var mi = new NativeMethods.MONITORINFO
        {
            cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MONITORINFO>(),
        };
        var mon = NativeMethods.MonitorFromWindow(_container, 2); // MONITOR_DEFAULTTONEAREST
        var hasMon = mon != IntPtr.Zero && NativeMethods.GetMonitorInfo(mon, ref mi);
        var deskW = hasMon ? mi.rcWork.Width : 1920;
        var deskH = (hasMon ? mi.rcWork.Height : 1040) - 25; // 底部状态栏
        _client.DesktopWidth = deskW;
        _client.DesktopHeight = deskH;
        _lastReconnW = deskW;
        _lastReconnH = deskH;

        _client.Connect();
    }

    public void Disconnect()
    {
        // 先标记用户主动断开：Disconnected 事件回来时不再自动重连
        _userRequestedDisconnect = true;
        if (_client is null || !_connected)
            return;
        try
        {
            _client.Disconnect();
        }
        catch (COMException)
        {
            // 已断开/正在关闭时的竞态可忽略
        }
    }

    /// <summary>
    /// 向远程会话发送 Ctrl+Alt+Del。RDP 里远程安全注意序列的等价按键是
    /// Ctrl+Alt+End：先把键盘焦点给 OCX，再注入按键，由控件编码发给服务器。
    /// </summary>
    public void SendCtrlAltDel()
    {
        if (_disposed || _ocxWindow == IntPtr.Zero || !NativeMethods.IsWindow(_ocxWindow))
            return;
        NativeMethods.SetFocus(_ocxWindow);
        System.Threading.Thread.Sleep(50); // 等焦点真正落到 OCX，否则按键进 Avalonia
        NativeMethods.keybd_event(NativeMethods.VK_CONTROL, 0, 0, UIntPtr.Zero);
        NativeMethods.keybd_event(NativeMethods.VK_MENU, 0, 0, UIntPtr.Zero);
        System.Threading.Thread.Sleep(50);
        const uint ext = NativeMethods.KEYEVENTF_EXTENDEDKEY;
        NativeMethods.keybd_event(NativeMethods.VK_END, 0, ext, UIntPtr.Zero);
        System.Threading.Thread.Sleep(50);
        NativeMethods.keybd_event(NativeMethods.VK_END, 0, ext | NativeMethods.KEYEVENTF_KEYUP, UIntPtr.Zero);
        System.Threading.Thread.Sleep(50);
        NativeMethods.keybd_event(NativeMethods.VK_MENU, 0, NativeMethods.KEYEVENTF_KEYUP, UIntPtr.Zero);
        NativeMethods.keybd_event(NativeMethods.VK_CONTROL, 0, NativeMethods.KEYEVENTF_KEYUP, UIntPtr.Zero);
    }

    /// <summary>
    /// 把键盘焦点交给远程会话（OCX）。可跨线程调用：投递到容器窗口线程再设，
    /// 避免非窗口线程 SetFocus 失败。
    /// </summary>
    public void FocusRemote()
    {
        if (_disposed || _container == IntPtr.Zero)
            return;
        NativeMethods.PostMessageW(_container, NativeMethods.WM_APP_FOCUS, IntPtr.Zero, IntPtr.Zero);
    }

    private void FocusOcx(string reason)
    {
        if (_disposed || _ocxWindow == IntPtr.Zero || !NativeMethods.IsWindow(_ocxWindow))
            return;
        if (reason != "焦点重试")
            _focusRetries = 0; // 新一轮意图重新计数

        // mstscax 的窗口可能创建在别的线程上：跨线程 SetFocus 会被系统直接拒绝——先桥接输入队列
        var ocxThread = NativeMethods.GetWindowThreadProcessId(_ocxWindow, out _);
        var curThread = NativeMethods.GetCurrentThreadId();
        // 更关键：焦点此刻在别的进程组（主窗口 Avalonia）手里，不和“持有焦点的线程”桥接，
        // SetFocus 会返回 NULL 被硬拒绝（跨进程宿主的必修课）
        var ownerThread = GetFocusOwnerThread();
        var attachedOwner = ownerThread != 0 && ownerThread != curThread &&
            NativeMethods.AttachThreadInput(curThread, ownerThread, true);
        var attachedOcx = ocxThread != curThread &&
            NativeMethods.AttachThreadInput(curThread, ocxThread, true);
        var already = IsWithinOcx(NativeMethods.GetFocus());
        var prev = NativeMethods.SetFocus(_ocxWindow);
        var focusNow = NativeMethods.GetFocus();
        // mstscax 会把焦点从 ATL 顶窗口重定向到自己内部的 UIContainer/IH 窗口——
        // 焦点落在 OCX 树内任何窗口都算成功（那正是它处理按键的地方），否则会陷入抢焦点死循环
        var ok = IsWithinOcx(focusNow);
        if (attachedOcx)
            NativeMethods.AttachThreadInput(curThread, ocxThread, false);
        // 与主线程的桥接保持不拆：实测拆桥后 0.5s 内焦点会被系统还给前台窗口（Avalonia），
        // 导致打字又回到主窗口。永久挂接是嵌入式控件的常规做法，线程退出时自动分离。

        if (ok)
        {
            _focusRetries = 0;
            if (!already)
                CrashLogger.Write("Focus",
                    focusNow == _ocxWindow ? $"{reason} 焦点到OCX=True"
                                           : $"{reason} 焦点到控件内部 {DescribeHwnd(focusNow)}");
            return;
        }

        // 仍失败：留全量现场（SetFocus 返回值=硬拒绝还是被抢走；祖先链是否被禁用）
        var visible = NativeMethods.IsWindowVisible(_ocxWindow);
        if (_focusRetries == 0)
        {
            CrashLogger.Write("Focus",
                $"{reason} 焦点到OCX=False setFocus返回={(prev == IntPtr.Zero ? "NULL(硬拒绝)" : "0x" + prev.ToInt64().ToString("X"))} " +
                $"焦点实际={DescribeHwnd(focusNow)} 前台={DescribeHwnd(NativeMethods.GetForegroundWindow())} " +
                $"enabled:容器={NativeMethods.IsWindowEnabled(_container)} 画布={NativeMethods.IsWindowEnabled(_parentHwnd)} " +
                $"ocx={NativeMethods.IsWindowEnabled(_ocxWindow)} visible={visible} ocxTid={ocxThread} curTid={curThread}" +
                (visible ? "（50ms 后重试）" : "（不可见，不重试）"));
        }
        if (!visible)
            return;
        if (_focusRetries++ < 20 && _container != IntPtr.Zero)
            NativeMethods.SetTimer(_container, FocusRetryTimerId, 50, IntPtr.Zero);
        else if (_focusRetries == 21)
            CrashLogger.Write("Focus", $"{reason} 焦点重试 20 次仍失败，放弃");
    }

    private static readonly UIntPtr FocusRetryTimerId = new(0x52);
    private int _focusRetries;

    /// <summary>当前持有键盘焦点的线程（前台线程组），用于 AttachThreadInput 桥接。</summary>
    private static uint GetFocusOwnerThread()
    {
        var info = new NativeMethods.GUITHREADINFO();
        info.CbSize = (uint)Marshal.SizeOf<NativeMethods.GUITHREADINFO>();
        if (NativeMethods.GetGUIThreadInfo(0, ref info) && info.HwndFocus != IntPtr.Zero)
            return NativeMethods.GetWindowThreadProcessId(info.HwndFocus, out _);
        var fg = NativeMethods.GetForegroundWindow();
        return fg == IntPtr.Zero ? 0 : NativeMethods.GetWindowThreadProcessId(fg, out _);
    }

    /// <summary>焦点窗口是否在 OCX 自身或其子孙窗口内（含 mstscax 内部的 UIContainer/IH）。</summary>
    private bool IsWithinOcx(IntPtr hwnd)
    {
        for (var i = 0; hwnd != IntPtr.Zero && i < 32; i++)
        {
            if (hwnd == _ocxWindow)
                return true;
            hwnd = NativeMethods.GetParent(hwnd);
        }
        return false;
    }

    // ---------------- OLE 激活 ----------------

    /// <summary>
    /// 纯 COM 就地激活：CoCreateInstance(IOleObject) + SetClientSite + DoVerb。
    /// </summary>
    private void ActivateOcx()
    {
        // mstscax v12 的 OleCreate（OLE 全套 IPersistStorage 路径）返回 E_NOINTERFACE，
        // 改用 CoCreateInstance(IOleObject) + SetClientSite + DoVerb 的最小就地激活。
        IntPtr punk;
        int hr;
        hr = NativeMethods.CoCreateInstance(CLSID_MsRdpClient12, IntPtr.Zero,
            NativeMethods.CLSCTX_INPROC_SERVER, IID_IOleObject, out punk);
        ThrowIfFailed(hr, "CoCreateInstance");

        try
        {
            _ocx = Marshal.GetObjectForIUnknown(punk);
        }
        finally
        {
            Marshal.Release(punk);
        }

        _oleObject = (IOleObjectCaller)_ocx!;

        // AxHost case0 StartEvents：激活前向控件的连接点 advise IPropertyNotifySink（AxHost 成功路径的
        // 结构性差异之一——ConnectionPointCookie(ocx, oleSite, IPropertyNotifySink) 在 QuickActivate 之前）
        try
        {
            var iidPns = new Guid("9BFBBC02-EFF1-101A-84ED-00AA00341D07");
            ((IConnectionPointContainer)_ocx!).FindConnectionPoint(ref iidPns, out var cpPns);
            cpPns!.Advise(_site, out _propNotifyCookie);
            _propNotifyConnection = cpPns;
        }
        catch (Exception)
        {
            // 该连接点可选，缺失不影响激活
        }
        BuildSiteWrapper();

        // 客户站点（CCW 回调入口）
        // 必须传 IOleClientSite 接口指针（不是 IUnknown）：OLE 对象会按 IOleClientSite vtable 直接调用
        SetClientSiteOnce();

        // 就地激活
        // AxHost 对齐：先 SetHostNames，DoVerb 传控件的父窗口（不是容器自身）
        hr = _oleObject.SetHostNames("RdpDesktop", Profile.Name);

        // ---- AxHost 同款激活前奏：QuickActivate → FreezeEvents(true) → InitNew → Freeze(false) ----
        var oleCtl = _ocx as IOleControlCaller;

        var qa = _ocx as IQuickActivateCaller;
        if (qa is not null)
        {
            var pClientSite = _siteWrapObj != IntPtr.Zero
                ? _siteWrapObj
                : Marshal.GetComInterfaceForObject(_site, typeof(IOleClientSiteSink));
            var pPropSink = Marshal.GetComInterfaceForObject(_site, typeof(IPropertyNotifySinkSink));
            var pCtlSite = Marshal.GetComInterfaceForObject(_site, typeof(IOleControlSiteSink));
            try
            {
                var cont = new NativeMethods.QACONTAINER
                {
                    CbSize = (uint)Marshal.SizeOf<NativeMethods.QACONTAINER>(),
                    PClientSite = pClientSite,
                    PPropertyNotifySink = pPropSink,
                    // QACONTAINERFLAGS（ocidl.idl）: USERMODE=0x4 AUTOCLIP=0x20 MESSAGEREFLECT=0x40
                    // SUPPORTSMNEMONICS=0x80 —— 与 AxHost 的 QuickActivate 完全一致
                    DwAmbientFlags = 0x4 | 0x20 | 0x40 | 0x80,
                    ColorFore = 0,
                    ColorBack = 0x00FFFFFF,
                    Lcid = 0x409,
                    PFont = IntPtr.Zero,
                    // AxHost QuickActivate 恒传 NULL pOleControlSite
                    POleControlSite = IntPtr.Zero,
                };
                var ctl = new NativeMethods.QACONTROL
                {
                    CbSize = (uint)Marshal.SizeOf<NativeMethods.QACONTROL>(),
                };
                hr = qa.QuickActivate(ref cont, ref ctl);
            }
            finally
            {
                if (pClientSite != _siteWrapObj)
                    Marshal.Release(pClientSite);
                Marshal.Release(pPropSink);
                Marshal.Release(pCtlSite);
            }
        }

        // Depersist：AxHost 顺序 Freeze(true) → IPersistStreamInit.InitNew（首选）→ Freeze(false)
        if (oleCtl is not null)
            _ = oleCtl.FreezeEvents(true);

        var psi = _ocx as IPersistStreamInitCaller;
        if (psi is not null)
            _ = psi.InitNew();
        else
            _ = (_ocx as IPersistPropertyBagCaller)?.InitNew();

        // 注意：AxHost 在 DoVerb 期间保持 FreezeEvents(true)（解冻推迟到窗体显示后由 AxContainer 触发），
        // 因此 Freeze(false) 放在 DoVerb/GetWindow 之后，与成功对照路径一致。

        NativeMethods.GetClientRect(_container, out var rect);
        var hwndContainer = _parentHwnd != IntPtr.Zero ? _parentHwnd : _container;
        var pSite = _siteWrapObj != IntPtr.Zero
            ? _siteWrapObj
            : Marshal.GetComInterfaceForObject(_site, typeof(IOleClientSiteSink));
        try
        {
            // AxHost 激活顺序：先 DoVerb(OLEIVERB_INPLACEACTIVATE=-5)，再 DoVerb(OLEIVERB_SHOW)
            hr = _oleObject.DoVerb(unchecked((uint)-5), IntPtr.Zero, pSite,
                -1, hwndContainer, ref rect);
            hr = _oleObject.DoVerb(NativeMethods.OLEIVERB_SHOW, IntPtr.Zero, pSite,
                -1, hwndContainer, ref rect);
        }
        finally
        {
            if (pSite != _siteWrapObj)
                Marshal.Release(pSite);
        }
        ThrowIfFailed(hr, "IOleObject::DoVerb(OLEIVERB_SHOW)");

        _inPlaceObject = (IOleInPlaceObjectCaller)_ocx!;
        _client = (IMsRdpClient)_ocx!;
        _ = _inPlaceObject.GetWindow(out _ocxWindow);

        // 直接子类化 OCX 窗口：点击第一时间把键盘焦点交给远程会话（不依赖 WM_PARENTNOTIFY 冒泡）
        if (_ocxWindow != IntPtr.Zero && NativeMethods.IsWindow(_ocxWindow))
        {
            _ocxSubclass = OcXSubclassProc;
            NativeMethods.SetWindowSubclass(_ocxWindow, _ocxSubclass, new IntPtr(2), IntPtr.Zero);
            // mstscax 的鼠标实际落在它内部的 "Input Capture Window" 等孙窗口上，一并挂钩
            HookInputWindows("激活");
        }

        if (oleCtl is not null)
            _ = oleCtl.FreezeEvents(false);
    }

    // ---- 站点转发 wrapper（vtable[0]=QI 转发真 CCW；[3..8]=IOleClientSite 转发；其余 E_NOTIMPL）----
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int WrapQiDelegate(IntPtr self, ref Guid riid, out IntPtr ppv);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int WrapAddRelDelegate(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int WrapFwd5Delegate(IntPtr self, IntPtr a, IntPtr b, IntPtr c, IntPtr d);

    private IntPtr _siteWrapObj;
    private IntPtr _siteWrapVt;
    private IntPtr _siteRealIface;
    private WrapQiDelegate? _wrapQi;
    private WrapAddRelDelegate? _wrapAdd;
    private WrapAddRelDelegate? _wrapRel;
    private readonly System.Collections.Generic.List<WrapFwd5Delegate> _wrapFwd = new();

    /// <summary>
    /// 构造一个原生假对象（vtable[0]=记录型 QI → 转发到真 CCW；vtable[3..8]=IOleClientSite 转发；
    /// 其余槽位记录并返回 E_NOTIMPL），传给控件后即可看到它对站点发起的 QI。
    /// </summary>
    private void BuildSiteWrapper()
    {
        try
        {
            _siteRealIface = Marshal.GetComInterfaceForObject(_site, typeof(IOleClientSiteSink));
            var origVt = Marshal.ReadIntPtr(_siteRealIface);
            const int kSlots = 32;
            _siteWrapVt = Marshal.AllocHGlobal(IntPtr.Size * kSlots);
            _wrapQi = SiteWrapQi;
            _wrapAdd = static _ => 1;
            _wrapRel = static _ => 1;
            Marshal.WriteIntPtr(_siteWrapVt, 0, Marshal.GetFunctionPointerForDelegate(_wrapQi));
            Marshal.WriteIntPtr(_siteWrapVt, IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_wrapAdd));
            Marshal.WriteIntPtr(_siteWrapVt, 2 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_wrapRel));
            for (var i = 3; i < kSlots; i++)
            {
                WrapFwd5Delegate fwd;
                if (i < 9)
                {
                    var orig = Marshal.ReadIntPtr(origVt, i * IntPtr.Size);
                    var origDel = Marshal.GetDelegateForFunctionPointer<WrapFwd5Delegate>(orig);
                    var real = _siteRealIface;
                    fwd = (self, a, b, c, d) => origDel(real, a, b, c, d);
                }
                else
                {
                    fwd = (self, a, b, c, d) => unchecked((int)0x80004001); // E_NOTIMPL
                }
                _wrapFwd.Add(fwd);
                Marshal.WriteIntPtr(_siteWrapVt, i * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(fwd));
            }
            _siteWrapObj = Marshal.AllocHGlobal(IntPtr.Size);
            Marshal.WriteIntPtr(_siteWrapObj, 0, _siteWrapVt);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("BuildSiteWrapper FAIL " + ex.Message);
        }
    }

    private int SiteWrapQi(IntPtr self, ref Guid riid, out IntPtr ppv)
    {
        if (_siteRealIface == IntPtr.Zero)
        {
            ppv = IntPtr.Zero;
            return unchecked((int)0x80004002); // E_NOINTERFACE
        }
        return Marshal.QueryInterface(_siteRealIface, in riid, out ppv);
    }

    private void FreeSiteWrapper()
    {
        if (_siteRealIface != IntPtr.Zero)
        {
            Marshal.Release(_siteRealIface);
            _siteRealIface = IntPtr.Zero;
        }
        if (_siteWrapObj != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_siteWrapObj);
            _siteWrapObj = IntPtr.Zero;
        }
        if (_siteWrapVt != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_siteWrapVt);
            _siteWrapVt = IntPtr.Zero;
        }
    }

    private void SetClientSiteOnce()
    {
        var p = _siteWrapObj != IntPtr.Zero
            ? _siteWrapObj
            : Marshal.GetComInterfaceForObject(_site, typeof(IOleClientSiteSink));
        try
        {
            var hr = _oleObject!.SetClientSite(p);
            ThrowIfFailed(hr, "IOleObject::SetClientSite");
        }
        finally
        {
            if (p != _siteWrapObj)
                Marshal.Release(p);
        }
    }

    private void Configure()
    {
        var p = Profile;

        _client!.Server = p.Host;
        _client.UserName = p.Username;
        _client.Domain = "";

        var adv = _client.AdvancedSettings2;
        adv.RDPPort = p.Port;
        adv.SmartSizing = true;

        // 服务器在 X.224 协商里返回 selectedProtocol=2 (HYBRID/NLA)。
        // 客户端不显式打开 CredSSP 就会在协商阶段直接失败（事件 226 + 断开码 2825）。
        try
        {
            ((IMsRdpClientAdvancedSettings6)adv).EnableCredSspSupport = true;
            ((IMsRdpClientAdvancedSettings7)adv).NegotiateSecurityLayer = true;
            // 控件自带自动重连保持关闭：它会弹“正在重新连接 1/20”对话框，且该设置项
            // 只能在连接前修改（连接后改会抛 COMException）。掉线自愈由主进程重建会话负责。
            var adv6 = (IMsRdpClientAdvancedSettings6)adv;
            adv6.EnableAutoReconnect = false;
            adv6.keepAliveInterval = 5000;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("credssp cfg fail: " + ex.Message);
        }

        // NLA/CredSSP 需要明文密码经 ClearTextPassword 传递
        if (!string.IsNullOrEmpty(p.Password))
            ((IMsRdpClientNonScriptable)_ocx!).ClearTextPassword = p.Password;
    }

    private void HookEvents()
    {
        var container = (IConnectionPointContainer)_ocx!;
        var iid = EventsIid;
        try
        {
            container.FindConnectionPoint(ref iid, out _connectionPoint);
        }
        catch (COMException)
        {
            iid = EventsEventIid;
            container.FindConnectionPoint(ref iid, out _connectionPoint);
        }

        _connectionPoint!.Advise(_sink, out _cookie);

        _sink.Connecting += () => Connecting?.Invoke();
        _sink.Connected += () =>
        {
            _connected = true;
            Connected?.Invoke();
        };
        _sink.Disconnected += reason =>
        {
            if (_reconnecting && Environment.TickCount64 - _reconnectTick < 15000)
            {
                // IMsRdpClient8::Reconnect 的过渡断开：只更新连接状态，绝不上报——
                // 否则上层会当成掉线重建整个控件，全屏改分辨率就失败了
                CrashLogger.Write("Resize", $"Reconnect 过渡断开 reason={reason}（忽略，不重建会话）");
                _connected = false;
                return;
            }
            _connected = false;
            // 只上报事件；自动重连由上层负责（重建整个控件，杜绝复用刚断开的 OCX 触发其内部崩溃）
            Disconnected?.Invoke(reason);
        };
        _sink.LoginComplete += () =>
        {
            // Reconnect 后 OCX 不再触发 Connected：状态复位/诊断/补检放这里（每次登录必到）
            _connected = true;
            _reconnecting = false;
            try
            {
                CrashLogger.Write("Resize",
                    $"会话分辨率读回 {_client!.DesktopWidth}x{_client.DesktopHeight}（目标 {_lastReconnW}x{_lastReconnH}）");
            }
            catch (Exception ex)
            {
                CrashLogger.Write("Resize", $"分辨率读回失败: {ex.Message}");
            }
            // 重连期间被跳过的尺寸变化：登录完成后补一次防抖检查，避免尺寸不一致滞留
            if (_container != IntPtr.Zero && NativeMethods.GetClientRect(_container, out var recheck)
                && (Math.Abs(recheck.Width - _lastReconnW) >= 32 || Math.Abs(recheck.Height - _lastReconnH) >= 32))
            {
                NativeMethods.SetTimer(_container, ResizeReconnectTimerId, 600, IntPtr.Zero);
            }
            // 登录完成即把键盘交给远程会话（mstsc 同款），否则连接后不点画面打字无效
            FocusRemote();
            LoginCompleted?.Invoke();
        };
        _sink.FatalError += code => FatalError?.Invoke(code);
        _sink.LogonError += code => LogonError?.Invoke(code);
    }

    // ---------------- 容器窗口消息 ----------------

    private IntPtr SubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam,
        IntPtr uIdSubclass, IntPtr dwRefData)
    {
        try
        {
            switch (msg)
            {
                case NativeMethods.WM_SIZE:
                    OnContainerResized();
                    // 内部窗口可能在连接后才创建：布局变化时补挂钩（幂等）
                    HookInputWindows("布局");
                    // 容器尺寸变了：400ms 防抖后把远程分辨率也调过来（拖动窗口只在停手时重连一次）
                    NativeMethods.SetTimer(_container, ResizeReconnectTimerId, 400, IntPtr.Zero);
                    break;

                case NativeMethods.WM_SETFOCUS:
                    // 键盘焦点转给 OCX 窗口
                    if (_ocxWindow != IntPtr.Zero && NativeMethods.IsWindow(_ocxWindow))
                        NativeMethods.SetFocus(_ocxWindow);
                    break;

                case NativeMethods.WM_APP_FOCUS:
                    HookInputWindows("focus命令"); // 登录后内部窗口已就绪，补挂钩
                    FocusOcx("focus命令");
                    break;

                case NativeMethods.WM_TIMER:
                    // 焦点重试：等点击消息处理完、控件重新 UI 激活后再试
                    if (wParam.ToInt64() == 0x52)
                    {
                        NativeMethods.KillTimer(_container, FocusRetryTimerId);
                        FocusOcx("焦点重试");
                    }
                    // 尺寸防抖到点：远程分辨率跟随容器
                    else if (wParam.ToInt64() == 0x53)
                    {
                        NativeMethods.KillTimer(_container, ResizeReconnectTimerId);
                        ReconnectToContainerSize();
                    }
                    break;

                case NativeMethods.WM_PARENTNOTIFY:
                    // 点击 OCX（本窗口的子窗口）冒泡上来：把键盘焦点交给 OCX。
                    // 否则焦点一直留在主进程，按键全进 Avalonia——“只能鼠标点”的根因
                    if ((wParam.ToInt64() & 0xFFFF) == NativeMethods.WM_LBUTTONDOWN)
                        FocusOcx("点击OCX");
                    break;

                case NativeMethods.WM_LBUTTONDOWN:
                    // 点到容器/缝隙区域（OCX 未覆盖处）
                    FocusOcx("点击容器");
                    break;

                case NativeMethods.WM_KEYDOWN:
                case NativeMethods.WM_SYSKEYDOWN:
                case NativeMethods.WM_KEYUP:
                case NativeMethods.WM_SYSKEYUP:
                case NativeMethods.WM_CHAR:
                    // 焦点停在容器上时按键会死在这里：转发给 OCX（正常情况下按键到不了容器，无副作用）
                    var kn = Environment.TickCount64;
                    if (kn - _lastKeyLogTick >= 1000)
                    {
                        _lastKeyLogTick = kn;
                        CrashLogger.Write("Focus", $"按键到达容器 msg=0x{msg:X} 转发OCX");
                    }
                    if (_ocxWindow != IntPtr.Zero && NativeMethods.IsWindow(_ocxWindow))
                        NativeMethods.PostMessageW(_ocxWindow, msg, wParam, lParam);
                    break;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("subclass exception: " + ex);
        }

        return NativeMethods.DefSubclassProc(hWnd, msg, wParam, lParam);
    }

    /// <summary>OCX 窗口子类：点击远程画面时立刻把键盘焦点交给它，并留按键/焦点证据。</summary>
    private IntPtr OcXSubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam,
        IntPtr uIdSubclass, IntPtr dwRefData)
    {
        var ret = NativeMethods.DefSubclassProc(hWnd, msg, wParam, lParam);
        try
        {
            if (msg == NativeMethods.WM_LBUTTONDOWN ||
                (msg == NativeMethods.WM_PARENTNOTIFY &&
                 (wParam.ToInt64() & 0xFFFF) == NativeMethods.WM_LBUTTONDOWN))
            {
                // 点到 OCX 自身、或点到 OCX 的子窗口冒泡上来的鼠标消息，都算点击远程画面
                FocusOcx("点击OCX窗口");
            }
            else if (msg == NativeMethods.WM_SETFOCUS)
            {
                CrashLogger.Write("Focus", "OCX 获得焦点");
            }
            else if (msg == NativeMethods.WM_KILLFOCUS)
            {
                CrashLogger.Write("Focus", $"OCX 失去焦点 → {DescribeHwnd(wParam)}");
            }
            else if (msg == NativeMethods.WM_KEYDOWN)
            {
                // 决定性判据：用户打的字到底有没有到控件（节流 1 秒 1 条）
                var now = Environment.TickCount64;
                if (now - _lastKeyLogTick >= 1000)
                {
                    _lastKeyLogTick = now;
                    CrashLogger.Write("Focus",
                        $"按键到达OCX vk=0x{wParam.ToInt64():X} 焦点在OCX={NativeMethods.GetFocus() == hWnd}");
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("ocx subclass exception: " + ex);
        }
        return ret;
    }

    /// <summary>把窗口句柄翻译成“进程名#pid 类名”，用于回答“焦点被谁拿走了”。</summary>
    private static string DescribeHwnd(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
            return "无";
        try
        {
            NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
            var cls = new System.Text.StringBuilder(64);
            NativeMethods.GetClassNameW(hwnd, cls, cls.Capacity);
            using var p = System.Diagnostics.Process.GetProcessById((int)pid);
            return $"{p.ProcessName}#{pid} {cls}";
        }
        catch
        {
            return $"句柄0x{hwnd.ToInt64():X}";
        }
    }

    /// <summary>
    /// 挂钩 OCX 内部的全部子孙窗口。mstscax 把鼠标接进它内部的 "Input Capture Window"
    /// （OCX 的孙窗口），鼠标消息只冒泡一层到 UIContainerClass，容器/OCX 子类收不到——
    /// 必须在实际接收点击的窗口上挂钩，点击才能转移键盘焦点。
    /// </summary>
    private void HookInputWindows(string reason)
    {
        if (_disposed || _ocxWindow == IntPtr.Zero || !NativeMethods.IsWindow(_ocxWindow))
            return;
        _inputSubclass ??= InputWinSubclassProc;
        foreach (var h in NativeMethods.GetChildWindows(_ocxWindow))
        {
            if (_hookedWins.Contains(h))
                continue;
            NativeMethods.SetWindowSubclass(h, _inputSubclass, new IntPtr(4), IntPtr.Zero);
            _hookedWins.Add(h);
            CrashLogger.Write("Focus", $"{reason} 挂钩OCX内部窗口 0x{h.ToInt64():X}");
        }
    }

    /// <summary>OCX 内部窗口子类：点击（鼠标实际落点）→ 立刻把键盘焦点交给 OCX。</summary>
    private IntPtr InputWinSubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam,
        IntPtr uIdSubclass, IntPtr dwRefData)
    {
        var ret = NativeMethods.DefSubclassProc(hWnd, msg, wParam, lParam);
        try
        {
            if (msg == NativeMethods.WM_LBUTTONDOWN)
                FocusOcx("点击OCX内部窗口");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("input subclass exception: " + ex);
        }
        return ret;
    }

    /// <summary>
    /// 低级鼠标钩子（主修方案）：点击落在画面矩形内就把键盘焦点交给 OCX。
    /// 不经过任何窗口过程——实测 mstscax 会重设其内部窗口过程，把 SetWindowSubclass 挂的钩子顶掉，
    /// 所以子类方案只能当兜底；钩子回调运行在本 UI 线程，SetFocus 可直接调用。
    /// </summary>
    private void InstallMouseHook()
    {
        if (_mouseHook != IntPtr.Zero || _disposed)
            return;
        _mouseHookProc = MouseHookProc;
        _mouseHook = NativeMethods.SetWindowsHookExW(NativeMethods.WH_MOUSE_LL, _mouseHookProc,
            NativeMethods.GetModuleHandleW(null), 0);
        CrashLogger.Write("Focus", _mouseHook == IntPtr.Zero
            ? "低级鼠标钩子安装失败"
            : "低级鼠标钩子已安装");
    }

    private IntPtr MouseHookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (nCode >= 0 && wParam == (IntPtr)NativeMethods.WM_LBUTTONDOWN &&
                !_disposed && _parentHwnd != IntPtr.Zero && NativeMethods.IsWindow(_parentHwnd))
            {
                var info = Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(lParam);
                // 命中测试：光标下窗口必须真的属于画面窗口链，避免遮挡在上面的其它程序抢走焦点
                if (IsUnderCanvas(NativeMethods.WindowFromPoint(info.Pt)) &&
                    NativeMethods.GetWindowRect(_parentHwnd, out var rc) &&
                    info.Pt.X >= rc.Left && info.Pt.X < rc.Right &&
                    info.Pt.Y >= rc.Top && info.Pt.Y < rc.Bottom)
                {
                    FocusOcx("画面全局钩子");
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("mouse hook exception: " + ex);
        }
        return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    /// <summary>沿父链上溯，判断窗口是否挂在画面画布之下（跨进程 GetParent 同样有效）。</summary>
    private bool IsUnderCanvas(IntPtr hwnd)
    {
        for (var i = 0; hwnd != IntPtr.Zero && i < 32; i++)
        {
            if (hwnd == _parentHwnd)
                return true;
            hwnd = NativeMethods.GetParent(hwnd);
        }
        return false;
    }

    private void OnContainerResized()
    {
        if (_inPlaceObject is null || _ocxWindow == IntPtr.Zero)
            return;
        if (!NativeMethods.GetClientRect(_container, out var rc))
            return;

        var hr = _inPlaceObject.SetObjectRects(ref rc, ref rc);
        _ = hr;

        // 注意：这里不再调用 SetExtent。mstsc 自身做 OLE 宿主时只用 SetObjectRects；
        // 把容器尺寸当"控件逻辑尺寸"再通知一遍，疑似会让 mstscax 按 1:1 重新居中，
        // 干扰 SmartSizing（拉伸铺满）的缩放。
    }

    /// <summary>
    /// 把远程会话分辨率改为当前容器尺寸。mstscax 不会随窗口变化调整远程分辨率——
    /// 窗口变大后它只把原分辨率画面居中、四周留灰边（全屏“远程没变大”的根因）。
    /// 官方做法是 IMsRdpClient8::Reconnect（mstsc 调整窗口时内部用的同一招）：
    /// 远程会话以新分辨率黑屏重连一次，画面随后铺满整个画面区。
    /// </summary>
    private void ReconnectToContainerSize()
    {
        if (_disposed || _client is null || !_connected || _reconnecting)
            return;
        if (!NativeMethods.GetClientRect(_container, out var rc))
            return;
        if (rc.Width < 200 || rc.Height < 200 || rc.Width > 8192 || rc.Height > 8192)
            return;
        // 缩小方向控件会自动缩放铺满（实测有效），只有窗口比远程大时才需要提升分辨率
        // （Reconnect 会黑屏一次）；尺寸接近也不折腾
        if (rc.Width <= _lastReconnW + 32 && rc.Height <= _lastReconnH + 32)
            return;

        _reconnecting = true;
        _reconnectTick = Environment.TickCount64;
        try
        {
            CrashLogger.Write("Resize",
                $"远程分辨率跟随 {_lastReconnW}x{_lastReconnH} → {rc.Width}x{rc.Height}（Reconnect，黑屏一次）");
            // 注意：DesktopWidth/Height 连接后被控件锁定（赋值会抛 COMException），只能靠 Reconnect 参数
            ((IMsRdpClient8)_client).Reconnect((uint)rc.Width, (uint)rc.Height);
            _lastReconnW = rc.Width;
            _lastReconnH = rc.Height;
            // Reconnect 自带“正在重新连接”进度框且类型库无关闭 API：轮询 4 秒把它藏掉
            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                for (var i = 0; i < 40 && !_disposed; i++)
                {
                    HideReconnectDialog();
                    await System.Threading.Tasks.Task.Delay(100);
                }
            });
        }
        catch (Exception ex)
        {
            _reconnecting = false;
            CrashLogger.Write("Resize", $"Reconnect 失败: {ex.GetType().Name} {ex.Message}");
        }
    }

    /// <summary>
    /// 隐藏 Reconnect 过渡期弹出的“正在重新连接”进度框。该框无 API 可关：
    /// 顶层窗口按“本进程 + 可见”匹配（会话子进程除该框外没有别的可见顶层窗口），
    /// 子窗口严格按标准对话框类 #32770 匹配，避免误伤远程画面内部窗口。
    /// </summary>
    private void HideReconnectDialog()
    {
        var myPid = (uint)Environment.ProcessId;
        foreach (var h in NativeMethods.GetTopLevelWindows())
        {
            if (!NativeMethods.IsWindowVisible(h))
                continue;
            NativeMethods.GetWindowThreadProcessId(h, out var pid);
            if (pid != myPid)
                continue;
            NativeMethods.ShowWindow(h, 0); // SW_HIDE
            CrashLogger.Write("Resize", $"已隐藏 Reconnect 进度框(top) 0x{h.ToInt64():X}");
        }

        if (_ocxWindow == IntPtr.Zero)
            return;
        var sb = new System.Text.StringBuilder(64);
        foreach (var h in NativeMethods.GetChildWindows(_ocxWindow))
        {
            if (!NativeMethods.IsWindowVisible(h))
                continue;
            sb.Clear();
            NativeMethods.GetClassNameW(h, sb, sb.Capacity);
            if (sb.ToString() != "#32770")
                continue;
            NativeMethods.ShowWindow(h, 0); // SW_HIDE
            CrashLogger.Write("Resize", $"已隐藏 Reconnect 进度框(child) 0x{h.ToInt64():X}");
        }
    }

    private static int GetDpi(IntPtr hwnd)
    {
        try
        {
            var dpi = (int)GetDpiForWindow(hwnd);
            return dpi > 0 ? dpi : 96;
        }
        catch (EntryPointNotFoundException)
        {
            return 96;
        }
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

    private static void ThrowIfFailed(int hr, string what)
    {
        if (hr < 0)
            throw new COMException($"{what} 失败: 0x{hr:X8}", hr);
    }

    // ---------------- 释放 ----------------

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_mouseHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }

        if (_connectionPoint is not null)
        {
            try
            {
                if (_cookie != 0)
                    _connectionPoint.Unadvise(_cookie);
            }
            catch (COMException) { }
            _connectionPoint = null;
            _cookie = 0;
        }

        if (_propNotifyConnection is not null)
        {
            try
            {
                if (_propNotifyCookie != 0)
                    _propNotifyConnection.Unadvise(_propNotifyCookie);
            }
            catch (COMException) { }
            _propNotifyConnection = null;
            _propNotifyCookie = 0;
        }

        try
        {
            _client?.Disconnect();
        }
        catch (Exception) { }
        _connected = false;

        if (_oleObject is not null)
        {
            // Close 会销毁 OCX 及其内部窗口，先摘掉全部子类
            if (_ocxWindow != IntPtr.Zero && _ocxSubclass is not null)
            {
                NativeMethods.RemoveWindowSubclass(_ocxWindow, _ocxSubclass, new IntPtr(2));
                _ocxSubclass = null;
            }
            if (_inputSubclass is not null)
            {
                foreach (var h in _hookedWins)
                {
                    if (NativeMethods.IsWindow(h))
                        NativeMethods.RemoveWindowSubclass(h, _inputSubclass, new IntPtr(4));
                }
                _hookedWins.Clear();
            }
            try
            {
                _oleObject.Close(NativeMethods.OLECLOSE_NOSAVE);
            }
            catch (Exception) { }
        }

        _client = null;
        _inPlaceObject = null;
        _oleObject = null;

        if (_ocx is not null)
        {
            try
            {
                Marshal.FinalReleaseComObject(_ocx);
            }
            catch (ArgumentException) { }
            _ocx = null;
        }

        // 控件释放后才允许拆掉站点包装（Disconnect/Close 期间控件仍会回调它）
        FreeSiteWrapper();

        if (_container != IntPtr.Zero)
        {
            if (_subclass is not null)
                NativeMethods.RemoveWindowSubclass(_container, _subclass, new IntPtr(1));
            NativeMethods.DestroyWindow(_container);
            _container = IntPtr.Zero;
            _subclass = null;
        }
    }

    // ---------------- 客户站点实现 ----------------

    [ComVisible(true)]
    [Guid("3F7A9C21-6E45-4D8B-9A12-8B7C5D4E6F30")]
    public sealed class RdpClientSite :
        IOleClientSiteSink, IOleWindowSink, IOleInPlaceSiteSink, IOleInPlaceFrameSink,
        IOleInPlaceUIWindowSink, IOleControlSink, IOleControlSiteSink,
        IPropertyNotifySinkSink, ISimpleFrameSiteSink, IVBGetControlSink, IGetVBAObjectSink,
        IDispatchSink
    {
        private readonly RdpComSession _owner;

        public RdpClientSite(RdpComSession owner) => _owner = owner;

        private static int Ok() => OleConstants.S_OK;

        private static int NotImpl() => OleConstants.E_NOTIMPL;

        // IOleClientSite
        public int SaveObject() => NotImpl();
        public int GetMoniker(uint dwAssign, uint dwWhichMoniker, out IntPtr ppmk)
        {
            ppmk = IntPtr.Zero;
            return OleConstants.E_NOTIMPL;
        }
        public int GetContainer(out IntPtr ppContainer)
        {
            ppContainer = IntPtr.Zero;
            return OleConstants.E_NOTIMPL;
        }
        public int ShowObject() => Ok();
        public int OnShowWindow(bool fShow) => Ok();
        public int RequestNewObjectLayout() => Ok();

        // IOleInPlaceSite
        public int GetWindow(out IntPtr phwnd)
        {
            phwnd = _owner._container;
            return OleConstants.S_OK;
        }
        public int ContextSensitiveHelp(bool fEnterMode) => Ok();
        public int CanInPlaceActivate() => Ok();
        public int OnInPlaceActivate() => Ok();
        public int OnUIActivate() => Ok();
        public int GetWindowContext(out IOleInPlaceFrameSink ppFrame,
            out IOleInPlaceUIWindowSink ppDoc,
            out NativeMethods.RECT lprcPosRect,
            out NativeMethods.RECT lprcClipRect,
            ref NativeMethods.OLEINPLACEFRAMEINFO lpFrameInfo)
        {
            ppFrame = this;
            ppDoc = this;
            NativeMethods.GetClientRect(_owner._container, out lprcPosRect);
            lprcClipRect = lprcPosRect;
            lpFrameInfo.Cb = (uint)Marshal.SizeOf<NativeMethods.OLEINPLACEFRAMEINFO>();
            lpFrameInfo.FMDIMenu = 0;
            lpFrameInfo.HAccel = IntPtr.Zero;
            lpFrameInfo.CAccelEntries = 0;
            return OleConstants.S_OK;
        }
        public int Scroll(NativeMethods.SIZEL scrollExtant) => Ok();
        public int OnUIDeactivate(bool fUndoable) => Ok();
        public int OnInPlaceDeactivate() => Ok();
        public int DiscardUndoState() => Ok();

        // IOleInPlaceFrame
        public int GetBorder(out NativeMethods.RECT lprectBorder)
        {
            NativeMethods.GetClientRect(_owner._container, out lprectBorder);
            return OleConstants.S_OK;
        }
        public int RequestBorderSpace(IntPtr pborderwidths) => OleConstants.S_FALSE;
        public int SetBorderSpace(IntPtr pborderwidths) => Ok();
        public int SetActiveObject(IntPtr pActiveObject, string pszObjName) => Ok();
        public int InsertMenus(IntPtr hmenuShared, IntPtr lpMenuWidths) => NotImpl();
        public int SetMenu(IntPtr hmenuShared, IntPtr holemenu, IntPtr hwndActiveObject) => Ok();
        public int RemoveMenus(IntPtr hmenuShared) => Ok();
        public int SetStatusText(string pszStatusText) => Ok();
        public int EnableModeless(bool fEnable) => Ok();
        public int TranslateAccelerator(ref NativeMethods.MSG pmsg, ushort wID) => OleConstants.S_FALSE;

        // IOleInPlaceUIWindow 与 Frame 的同签名成员（GetWindow/GetBorder/...）由上述公共方法隐式实现

        // IOleControlSite（方法顺序严格对齐 ocidl.idl）
        public int OnControlInfoChanged() => OleConstants.S_OK;
        public int LockInPlaceActive(bool fLock) => Ok();
        public int GetExtendedControl(out IntPtr ppDisp)
        {
            ppDisp = IntPtr.Zero;
            return OleConstants.E_NOINTERFACE;
        }
        public int TransformCoords(IntPtr pPtlHimetric, IntPtr pPtfContainer, uint dwFlags) => OleConstants.S_OK;
        public int TranslateAccelerator(IntPtr pMsg, uint grfModifiers) => OleConstants.S_FALSE; // 不吞键
        public int OnFocus(bool fGotFocus) => OleConstants.S_OK;
        public int ShowPropertyFrame() => OleConstants.E_NOTIMPL;

        // IPropertyNotifySink
        public int OnChanged(int dispID) => OleConstants.S_OK;
        public int OnRequestEdit(int dispID) => OleConstants.S_FALSE;

        // ISimpleFrameSite（AxHost 站点同款最小实现：Pre 返回 S_OK、Post 返回 S_FALSE）
        public int PreMessageFilter(IntPtr hwnd, int msg, IntPtr wp, IntPtr lp, ref IntPtr plResult, ref int pdwCookie)
            => OleConstants.S_OK;
        public int PostMessageFilter(IntPtr hwnd, int msg, IntPtr wp, IntPtr lp, ref IntPtr lpResult, int dwCookie)
            => OleConstants.S_FALSE;

        // IVBGetControl / IGetVBAObject（AxHost 站点也实现；本容器无 VB 语义）
        public int EnumControls(int dwOleContF, int dwWhich, out IntPtr ppenum)
        {
            ppenum = IntPtr.Zero;
            return OleConstants.E_NOTIMPL;
        }
        public int GetObject(ref Guid riid, IntPtr rval, int dwReserved)
            => unchecked((int)0x80004002); // E_NOINTERFACE

        // IDispatch（mstscax 对站点 QI 的接口；GetTypeInfoCount=0 表示无类型信息）
        public int GetTypeInfoCount(out uint pctinfo)
        {
            pctinfo = 0;
            return OleConstants.S_OK;
        }
        public int GetTypeInfo(uint iTInfo, uint lcid, out IntPtr ppTInfo)
        {
            ppTInfo = IntPtr.Zero;
            return unchecked((int)0x80004001); // E_NOTIMPL
        }
        public int GetIDsOfNames(ref Guid riid, IntPtr rgszNames, uint cNames, uint lcid, IntPtr rgDispId)
            => unchecked((int)0x80020006); // DISP_E_UNKNOWNNAME
        public int Invoke(int dispIdMember, ref Guid riid, uint lcid, ushort wFlags,
            IntPtr pDispParams, IntPtr pVarResult, IntPtr pExcepInfo, IntPtr puArgErr)
            => unchecked((int)0x80020003); // DISP_E_MEMBERNOTFOUND

        // IOleControl
        public int GetMiscStatus(uint dwAspect, out uint pdwStatus)
        {
            pdwStatus = 0; // 无特殊状态位
            return OleConstants.S_OK;
        }
        public int FreezeAdvise() => NotImpl();
        public int UnfreezeAdvise() => NotImpl();
        public int OnAmbientPropertyChange(int dispID) => Ok();
        public int OnFrameWindowActivate(bool fActivate) => Ok();
        public int OnDocWindowActivate(bool fActivate) => Ok();
        public int ResizeBorder(ref NativeMethods.RECT lprcBorder, IntPtr pUIWindow, bool fFrameResize) => Ok();
        // EnableModeless(bool) 已由 IOleInPlaceFrameSink 的同签名公共实现覆盖
    }
}
