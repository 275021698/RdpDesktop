using System.Collections.Concurrent;
using System.Text.Json;
using RdpDesktop.Models;
using RdpDesktop.Services;

namespace RdpDesktop.Interop;

/// <summary>
/// 会话宿主模式（--session-host）：在独立进程内创建容器并 OLE 激活 mstscax，
/// stdin/stdout 以 JSON 行协议与主进程通信。主进程把本进程的画布窗口
/// SetParent 进 Avalonia holder——控件崩溃只死本进程，主界面随后自动重建会话。
/// </summary>
public static class SessionHost
{
    private static IntPtr _canvas;
    private static IntPtr _container;
    private static RdpComSession? _session;
    private static readonly ConcurrentQueue<string> Commands = new();
    private static volatile bool _stdinClosed;
    private static readonly object WriteLock = new();

    public static void Run()
    {
        // 第一行 stdin = 连接配置 JSON
        var line = Console.In.ReadLine();
        CrashLogger.Write("SessionHost", line is null ? "stdin 已关闭（无 profile）" : $"收到 profile len={line.Length}");
        if (line is null)
            return;
        ConnectionProfile? profile;
        try
        {
            profile = JsonSerializer.Deserialize<ConnectionProfile>(line);
        }
        catch (JsonException)
        {
            return;
        }
        if (profile is null)
            return;

        // 画布：顶层窗口（先不显示，主进程 SetParent 后置 WS_VISIBLE 显示）
        _canvas = NativeMethods.CreateWindowExW(0, "STATIC", "RdpSessionCanvas",
            NativeMethods.WS_POPUP | NativeMethods.WS_CLIPCHILDREN,
            0, 0, 800, 600, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (_canvas == IntPtr.Zero)
        {
            SendRaw("{\"e\":\"initfailed\",\"v\":\"创建画布窗口失败\"}");
            return;
        }

        NativeMethods.SetWindowSubclass(_canvas, SubclassProc, new IntPtr(7), IntPtr.Zero);

        _session = new RdpComSession(profile);
        _session.Connecting += () => SendSimple("connecting");
        _session.Connected += () => SendSimple("connected");
        _session.Disconnected += r => Send("disconnected", r);
        _session.FatalError += c => Send("fatal", c);
        _session.LogonError += c => Send("logonerror", c);
        _session.InitFailed += m => SendRaw($"{{\"e\":\"initfailed\",\"v\":{JsonSerializer.Serialize(m)}}}");
        _session.LoginCompleted += () => SendSimple("logincompleted");

        _container = _session.Initialize(_canvas);
        if (_container == IntPtr.Zero)
            return; // InitFailed 事件已上报

        _session.RequestConnect(); // 置连接意图；收到主进程 connect 命令（挂接完成）时才真正发起
        SendRaw($"{{\"e\":\"ready\",\"hwnd\":{_canvas.ToInt64()}}}");

        // stdin 线程只负责入队 + PostMessage，命令一律在 UI(STA) 线程执行
        var t = new Thread(StdinLoop) { IsBackground = true };
        t.Start();

        // OCX 的窗口过程都挂在本线程，标准消息循环
        while (NativeMethods.GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            NativeMethods.TranslateMessage(in msg);
            NativeMethods.DispatchMessageW(in msg);
        }

        try
        {
            _session.Dispose();
        }
        catch
        {
            // 退出路径不抛
        }
        NativeMethods.RemoveWindowSubclass(_canvas, SubclassProc, new IntPtr(7));
        NativeMethods.DestroyWindow(_canvas);
    }

    private static void StdinLoop()
    {
        string? l;
        while ((l = Console.In.ReadLine()) != null)
        {
            Commands.Enqueue(l);
            NativeMethods.PostMessageW(_canvas, NativeMethods.WM_APP_CMDS, IntPtr.Zero, IntPtr.Zero);
        }
        _stdinClosed = true;
        NativeMethods.PostMessageW(_canvas, NativeMethods.WM_APP_CMDS, IntPtr.Zero, IntPtr.Zero);
    }

    private static IntPtr SubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, IntPtr uIdSubclass, IntPtr dwRefData)
    {
        if (msg == NativeMethods.WM_APP_CMDS)
        {
            if (_stdinClosed && Commands.IsEmpty)
            {
                NativeMethods.PostQuitMessage(0);
                return IntPtr.Zero;
            }
            while (Commands.TryDequeue(out var cmd))
                Handle(cmd);
        }
        else if (msg == NativeMethods.WM_SIZE && _container != IntPtr.Zero)
        {
            var lp = lParam.ToInt64();
            NativeMethods.MoveWindow(_container, 0, 0, (int)(lp & 0xFFFF), (int)((lp >> 16) & 0xFFFF), true);
        }
        else if (msg == NativeMethods.WM_PARENTNOTIFY &&
                 (wParam.ToInt64() & 0xFFFF) == NativeMethods.WM_LBUTTONDOWN)
        {
            // 点击直接落在画布子窗口（容器/OCX）上：把键盘焦点交给远程会话
            _session?.FocusRemote();
        }
        else if (msg == NativeMethods.WM_DESTROY)
        {
            NativeMethods.PostQuitMessage(0);
        }
        return NativeMethods.DefSubclassProc(hWnd, msg, wParam, lParam);
    }

    private static void Handle(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            switch (doc.RootElement.GetProperty("c").GetString())
            {
                case "connect":
                    // holder 挂接完成：置 _attached 后必须再调 ConnectIfRequested 才会真正 Connect()
                    _session?.OnHostAttached();
                    _session?.ConnectIfRequested();
                    break;
                case "disconnect":
                    _session?.Disconnect();
                    break;
                case "cad":
                    _session?.SendCtrlAltDel();
                    break;
                case "focus":
                    _session?.FocusRemote();
                    break;
                case "dispose":
                    try
                    {
                        _session?.Disconnect();
                        _session?.Dispose();
                    }
                    catch
                    {
                        // 关闭竞态可忽略
                    }
                    NativeMethods.DestroyWindow(_canvas); // → WM_DESTROY → PostQuitMessage
                    break;
            }
        }
        catch (JsonException)
        {
            // 协议行损坏：忽略
        }
    }

    private static void SendSimple(string e) => SendRaw($"{{\"e\":\"{e}\"}}");

    private static void Send(string e, int v) => SendRaw($"{{\"e\":\"{e}\",\"v\":{v}}}");

    private static void SendRaw(string json)
    {
        lock (WriteLock)
        {
            try
            {
                Console.Out.WriteLine(json);
                Console.Out.Flush();
            }
            catch (IOException)
            {
                // 主进程已关闭管道
            }
        }
    }
}
