using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using RdpDesktop.Interop;
using RdpDesktop.Services;

namespace RdpDesktop.Controls;

/// <summary>
/// 把会话子进程（<see cref="SessionProcess"/>）的画布窗口承载进 Avalonia 视觉树：
/// 同步创建一个占位子窗口返回给 NativeControlHost，子进程 ready 后把它的画布
/// SetParent 进占位窗口并按占位尺寸联动——mstscax 崩溃只死子进程。
/// </summary>
public class RdpComHost : NativeControlHost
{
    public static readonly StyledProperty<SessionProcess?> SessionProperty =
        AvaloniaProperty.Register<RdpComHost, SessionProcess?>(nameof(Session));

    private IntPtr _placeholder;
    private IntPtr _child;
    private NativeMethods.SubclassProcDelegate? _placeholderProc;

    public SessionProcess? Session
    {
        get => GetValue(SessionProperty);

        set => SetValue(SessionProperty, value);
    }

    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        var session = Session;
        if (session is null)
            return base.CreateNativeControlCore(parent);

        // 占位窗口：同步返回给 Avalonia（与当前父窗口同技巧——先建成子窗口），
        // Avalonia 负责定位/缩放它；子进程画布就绪后再 SetParent 进来。
        _placeholder = NativeMethods.CreateWindowExW(0, "STATIC", "RdpPlaceholder",
            NativeMethods.WS_CHILD | NativeMethods.WS_VISIBLE | NativeMethods.WS_CLIPCHILDREN,
            0, 0, 800, 600, parent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (_placeholder == IntPtr.Zero)
            return base.CreateNativeControlCore(parent);

        _placeholderProc = PlaceholderProc;
        NativeMethods.SetWindowSubclass(_placeholder, _placeholderProc, new IntPtr(3), IntPtr.Zero);

        session.Ready += OnSessionReady;
        if (session.CanvasHwnd != IntPtr.Zero)
            Attach(session); // ready 早到：直接挂接

        return new PlatformHandle(_placeholder, "HWND");
    }

    private void OnSessionReady() => Dispatcher.UIThread.Post(() =>
    {
        if (Session is { } session)
            Attach(session);
    });

    /// <summary>把子进程画布 SetParent 进占位窗口、按其客户区定位，完成后才发起连接。</summary>
    private void Attach(SessionProcess session)
    {
        var child = session.CanvasHwnd;
        if (child == IntPtr.Zero || _placeholder == IntPtr.Zero ||
            !NativeMethods.IsWindow(_placeholder) || !NativeMethods.IsWindow(child))
            return;

        NativeMethods.SetParent(child, _placeholder);
        var style = NativeMethods.GetWindowLong(child, NativeMethods.GWL_STYLE);
        style |= NativeMethods.WS_CHILD | NativeMethods.WS_VISIBLE | NativeMethods.WS_CLIPCHILDREN | NativeMethods.WS_TABSTOP;
        style &= ~NativeMethods.WS_POPUP;
        NativeMethods.SetWindowLong(child, NativeMethods.GWL_STYLE, style);
        NativeMethods.ShowWindow(child, NativeMethods.SW_SHOW);

        NativeMethods.GetClientRect(_placeholder, out var rc);
        NativeMethods.SetWindowPos(child, IntPtr.Zero, 0, 0, rc.Width, rc.Height,
            NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);

        _child = child;
        CrashLogger.Write("SessionProc", $"画布已挂接 child=0x{child:X}");
        // 挂接与定位完成：此时才让子进程发起连接（用真实容器尺寸初始化远程分辨率）
        session.OnHostAttached();
    }

    private IntPtr PlaceholderProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, IntPtr uIdSubclass, IntPtr dwRefData)
    {
        if (msg == NativeMethods.WM_SIZE && _child != IntPtr.Zero && NativeMethods.IsWindow(_child))
        {
            var lp = lParam.ToInt64();
            NativeMethods.MoveWindow(_child, 0, 0, (int)(lp & 0xFFFF), (int)((lp >> 16) & 0xFFFF), true);
        }
        return NativeMethods.DefSubclassProc(hWnd, msg, wParam, lParam);
    }

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        if (Session is { } session)
        {
            session.Ready -= OnSessionReady;
            // 子进程随会话 Dispose 关闭；这里先把画布撤出视觉树，避免残留可见窗口
            if (_child != IntPtr.Zero && NativeMethods.IsWindow(_child))
            {
                NativeMethods.SetParent(_child, IntPtr.Zero);
                NativeMethods.ShowWindow(_child, 0); // SW_HIDE
            }
        }
        _child = IntPtr.Zero;

        if (_placeholder != IntPtr.Zero)
        {
            if (_placeholderProc is not null)
                NativeMethods.RemoveWindowSubclass(_placeholder, _placeholderProc, new IntPtr(3));
            NativeMethods.DestroyWindow(_placeholder);
            _placeholder = IntPtr.Zero;
        }

        base.DestroyNativeControlCore(control);
    }
}
