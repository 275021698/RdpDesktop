using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace RdpDesktop.Interop;

/// <summary>承载 RDP ActiveX 所需的 Win32/OLE 原生方法与结构。</summary>
public static class NativeMethods
{
    // ---- user32 ----
    public const int WS_CHILD = 0x40000000;
    public const int WS_VISIBLE = 0x10000000;
    public const int WS_CLIPCHILDREN = 0x02000000;
    public const int WS_TABSTOP = 0x00010000;
    public const int WS_POPUP = unchecked((int)0x80000000);
    public const int WS_OVERLAPPEDWINDOW = 0x00CF0000;

    public const uint WM_SIZE = 0x0005;
    public const uint WM_SETFOCUS = 0x0007;
    public const uint WM_KILLFOCUS = 0x0008;
    public const uint WM_DESTROY = 0x0002;
    public const uint WM_KEYDOWN = 0x0100;
    public const uint WM_KEYUP = 0x0101;
    public const uint WM_CHAR = 0x0102;
    public const uint WM_SYSKEYDOWN = 0x0104;
    public const uint WM_SYSKEYUP = 0x0105;
    public const uint WM_LBUTTONDOWN = 0x0201;
    /// <summary>子窗口收到鼠标消息时冒泡给父窗口（ wParam 低字 = 鼠标消息）。</summary>
    public const uint WM_PARENTNOTIFY = 0x0202;

    public delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    public delegate IntPtr SubclassProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, IntPtr uIdSubclass, IntPtr dwRefData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr CreateWindowExW(
        int dwExStyle, string lpClassName, string lpWindowName, int dwStyle,
        int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("comctl32.dll")]
    public static extern IntPtr DefSubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool PeekMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin,
        uint wMsgFilterMax, uint wRemoveMsg);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool TranslateMessage(in MSG lpMsg);

    [DllImport("user32.dll")]
    public static extern IntPtr DispatchMessageW(in MSG lpMsg);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProcDelegate pSubclass, IntPtr uIdSubclass, IntPtr dwRefData);

    // ---- dwmapi ----

    /// <summary>切换系统 caption（标题栏 / 右上角按钮）深色模式：attr 20（Win10 20H1+）或 19（旧版）。</summary>
    [DllImport("dwmapi.dll")]
    public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool RemoveWindowSubclass(IntPtr hWnd, SubclassProcDelegate pSubclass, IntPtr uIdSubclass);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    public static extern IntPtr SetFocus(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern IntPtr GetFocus();

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    /// <summary>枚举全部顶层窗口。</summary>
    public static List<IntPtr> GetTopLevelWindows()
    {
        var list = new List<IntPtr>();
        EnumWindows((h, l) => { list.Add(h); return true; }, IntPtr.Zero);
        return list;
    }

    private delegate bool EnumChildProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr hWnd, EnumChildProc lpEnumFunc, IntPtr lParam);

    /// <summary>枚举某窗口的全部子孙窗口（mstscax 内部窗口层级较深，需要递归）。</summary>
    public static List<IntPtr> GetChildWindows(IntPtr parent)
    {
        var list = new List<IntPtr>();
        if (parent == IntPtr.Zero)
            return list;
        EnumChildWindows(parent, (h, _) =>
        {
            list.Add(h);
            return true;
        }, IntPtr.Zero);
        return list;
    }

    // ---- 低级鼠标钩子（不依赖控件内部窗口结构，实测 mstscax 会重设内部窗口过程顶掉子类）----
    public const int WH_MOUSE_LL = 14;

    public delegate IntPtr LowLevelMouseProcDelegate(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr SetWindowsHookExW(int idHook, LowLevelMouseProcDelegate lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll")]
    public static extern IntPtr UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr GetModuleHandleW(string? lpModuleName);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    public static extern IntPtr WindowFromPoint(POINT point);

    [DllImport("user32.dll")]
    public static extern IntPtr GetParent(IntPtr hWnd);

    /// <summary>WH_MOUSE_LL 回调携带的鼠标数据（winuser.h MSLLHOOKSTRUCT）。</summary>
    public struct MSLLHOOKSTRUCT
    {
        public POINT Pt;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public UIntPtr DwExtraInfo;
    }

    [DllImport("user32.dll")]
    public static extern UIntPtr SetTimer(IntPtr hWnd, UIntPtr nIDEvent, uint uElapse, IntPtr lpTimerFunc);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool KillTimer(IntPtr hWnd, UIntPtr uIDEvent);

    public const uint WM_TIMER = 0x0113;
    /// <summary>本会话专用的重连定时器 ID（避免与容器上其它定时器冲突）。</summary>
    public static readonly UIntPtr RETRY_TIMER_ID = new(0x5244);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindowEnabled(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("kernel32.dll")]
    public static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    /// <summary>前台线程的输入状态（idThread=0 表示前台线程），hwndFocus 即当前焦点窗口。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct GUITHREADINFO
    {
        public uint CbSize;
        public uint Flags;
        public IntPtr HwndActive;
        public IntPtr HwndFocus;
        public IntPtr HwndCapture;
        public IntPtr HwndMenuOwner;
        public IntPtr HwndMoveSize;
        public IntPtr HwndCaret;
        public RECT RcCaret;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO pgui);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetClassNameW(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);

    // ---- 键盘注入 / 全局热键 ----

    public const byte VK_CONTROL = 0x11;
    public const byte VK_MENU = 0x12;      // Alt
    public const byte VK_END = 0x23;
    public const byte VK_F11 = 0x7A;
    public const uint KEYEVENTF_EXTENDEDKEY = 0x0001; // End 属于扩展键，不加此标记远端收不到
    public const uint KEYEVENTF_KEYUP = 0x0002;

    [DllImport("user32.dll")]
    public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    public const uint WM_HOTKEY = 0x0312;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOZORDER = 0x0004;
    public const uint SWP_NOACTIVATE = 0x0010;

    // ---- ole32 ----
    public const uint OLEIVERB_SHOW = unchecked((uint)-1);
    public const uint OLECLOSE_NOSAVE = 0;
    public const int DVASPECT_CONTENT = 1;

    public const uint CLSCTX_INPROC_SERVER = 0x00000001;

    [DllImport("ole32.dll")]
    public static extern int CoCreateInstance(in Guid rclsid, IntPtr pUnkOuter, uint dwClsContext,
        in Guid riid, out IntPtr ppv);

    [DllImport("ole32.dll")]
    public static extern int OleSetContainedSite(IntPtr pClientSite,
        [MarshalAs(UnmanagedType.Bool)] bool fContained);

    // ---- 会话宿主（跨进程嵌入） ----

    /// <summary>宿主模式下 stdin 线程通知 UI 线程取命令的消息（WM_APP+7）。</summary>
    public const uint WM_APP_CMDS = 0x8007;
    /// <summary>请求把键盘焦点交给远程画面（容器窗口线程上处理）。</summary>
    public const uint WM_APP_FOCUS = 0x8008;
    public const int GWL_STYLE = -16;
    public const int SW_SHOW = 5;

    [DllImport("user32.dll")]
    public static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool MoveWindow(IntPtr hWnd, int X, int Y, int nWidth, int nHeight, bool bRepaint);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool PostMessageW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern int GetMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    public static extern void PostQuitMessage(int nExitCode);

    // ---- 结构 ----
    public struct RECT
    {
        public int Left, Top, Right, Bottom;
        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    [DllImport("user32.dll")]
    public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [StructLayout(LayoutKind.Sequential)]
    public struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    public struct SIZEL
    {
        public int Cx, Cy;
    }

    /// <summary>IQuickActivate::QuickActivate 的容器描述（ocidl.h QACONTAINER，x64 布局）。</summary>
#pragma warning disable CS0649 // 互操作结构字段由非托管代码填充
    public struct QACONTAINER
    {
        public uint CbSize;
        public IntPtr PClientSite;
        public IntPtr PAdviseSink;
        public IntPtr PPropertyNotifySink;
        public IntPtr PUnkEventSink;
        public uint DwAmbientFlags;
        public uint ColorFore;
        public uint ColorBack;
        public IntPtr PFont;
        public IntPtr PUndoMgr;
        public uint DwAppearance;
        public int Lcid;
        public IntPtr Hpal;
        public IntPtr PBindHost;
        public IntPtr POleControlSite;
        public IntPtr PServiceProvider;
    }

    public struct QACONTROL
    {
        public uint CbSize;
        public uint DwMiscStatus;
        public uint DwViewStatus;
        public uint DwEventCookie;
        public uint DwPropNotifyCookie;
        public uint DwPointerActivationPolicy;
    }
#pragma warning restore CS0649

#pragma warning disable CS0649 // 互操作结构字段由非托管代码填充
    public struct MSG
    {
        public IntPtr Hwnd;
        public uint Message;
        public IntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public POINT Pt;
    }

    public struct POINT
    {
        public int X, Y;
    }
#pragma warning restore CS0649

    public struct OLEINPLACEFRAMEINFO
    {
        public uint Cb;
        public int FMDIMenu;
        public IntPtr HAccel;
        public uint CAccelEntries;
    }
}

/// <summary>OLE/窗口交互所需的 HRESULT/常量与结构（Windows 原生布局，仅本项目使用）。</summary>
public static class OleConstants
{
    public const int S_OK = 0;
    public const int S_FALSE = 1;
    public const int E_NOTIMPL = unchecked((int)0x80004001);
    public const int E_NOINTERFACE = unchecked((int)0x80004002);
    public const int E_FAIL = unchecked((int)0x80004005);

    public const int CANINPLACE_YES = S_OK;
    public const int CANINPLACE_NO = S_FALSE;
}

