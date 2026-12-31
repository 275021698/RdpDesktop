using System.Diagnostics;
using System.Text.Json;
using RdpDesktop.Models;

namespace RdpDesktop.Services;

/// <summary>
/// 会话子进程客户端：以 --session-host 拉起自身副本承载 RDP ActiveX，
/// stdio JSON 行协议。mstscax 内部崩溃只死子进程——这里上报 Crashed，
/// 由主窗口按既定策略用全新子进程重建会话。
/// </summary>
public sealed class SessionProcess : IDisposable
{
    private Process? _proc;
    private StreamWriter? _stdin;
    private int _crashedFired;
    private volatile bool _deliberate;
    private bool _connectRequested;
    private readonly object _writeLock = new();

    public SessionProcess(ConnectionProfile profile) => Profile = profile;

    public ConnectionProfile Profile { get; }

    /// <summary>子进程画布窗口句柄（ready 后有效），由宿主控件 SetParent 进 Avalonia holder。</summary>
    public IntPtr CanvasHwnd { get; private set; }

    /// <summary>用户主动断开/关闭（主窗口用它区分自动重连）。</summary>
    public bool UserRequestedDisconnect { get; private set; }

    // 事件面与 RdpComSession 一致，订阅方无需感知进程边界
    public event Action? Ready;
    public event Action? Connecting;
    public event Action? Connected;
    public event Action<int>? Disconnected;
    public event Action<int>? FatalError;
    public event Action<int>? LogonError;
    public event Action<string>? InitFailed;
    public event Action? LoginCompleted;

    /// <summary>子进程意外退出（崩溃）。触发后不再重复。</summary>
    public event Action? Crashed;

    public void Start()
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("无法定位自身可执行文件");
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            Arguments = "--session-host",
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        _proc = Process.Start(psi) ?? throw new InvalidOperationException("启动会话宿主失败");
        _proc.EnableRaisingEvents = true;
        _stdin = _proc.StandardInput;

        try
        {
            var json = JsonSerializer.Serialize(Profile);
            Send(json);
            CrashLogger.Write("SessionProc", $"profile 已发送 pid={_proc.Id} len={json.Length}");
        }
        catch (Exception ex)
        {
            CrashLogger.Write("SessionProc", "发送 profile 失败: " + ex);
            throw;
        }

        // 丢弃 stderr（防管道堵塞；协议只走 stdout）
        _ = Task.Run(() =>
        {
            try
            {
                while (_proc.StandardError.ReadLine() is not null) { }
            }
            catch (IOException) { }
        });

        _proc.Exited += (_, _) => FireCrashed();
        _ = Task.Run(ReadLoop);
    }

    private void ReadLoop()
    {
        try
        {
            string? line;
            while ((line = _proc!.StandardOutput.ReadLine()) is not null)
                Handle(line);
        }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
        FireCrashed(); // stdout 断开 = 子进程已不在
    }

    private void Handle(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var e = root.GetProperty("e").GetString();
            int v = root.TryGetProperty("v", out var vp) && vp.ValueKind == JsonValueKind.Number
                ? vp.GetInt32()
                : 0;
            switch (e)
            {
                case "ready":
                    CanvasHwnd = new IntPtr(root.GetProperty("hwnd").GetInt64());
                    CrashLogger.Write("SessionProc", "recv ready");
                    Ready?.Invoke();
                    break;
                case "connecting":
                    CrashLogger.Write("SessionProc", "recv connecting");
                    Connecting?.Invoke();
                    break;
                case "connected":
                    CrashLogger.Write("SessionProc", "recv connected");
                    Connected?.Invoke();
                    break;
                case "disconnected":
                    CrashLogger.Write("SessionProc", $"recv disconnected v={v}");
                    Disconnected?.Invoke(v);
                    break;
                case "fatal":
                    CrashLogger.Write("SessionProc", $"recv fatal v={v}");
                    FatalError?.Invoke(v);
                    break;
                case "logonerror":
                    CrashLogger.Write("SessionProc", $"recv logonerror v={v}");
                    LogonError?.Invoke(v);
                    break;
                case "logincompleted":
                    CrashLogger.Write("SessionProc", "recv logincompleted");
                    LoginCompleted?.Invoke();
                    break;
                case "initfailed":
                    CrashLogger.Write("SessionProc", "recv initfailed");
                    InitFailed?.Invoke(root.TryGetProperty("v", out var mp) ? mp.GetString() ?? "" : "");
                    break;
            }
        }
        catch (JsonException)
        {
            // 协议行损坏：忽略
        }
    }

    private void FireCrashed()
    {
        if (_deliberate)
            return;
        if (Interlocked.Exchange(ref _crashedFired, 1) == 1)
            return;
        Crashed?.Invoke();
    }

    public void RequestConnect() => _connectRequested = true;

    /// <summary>holder 挂接完成（SetParent/定位后）：此时才发起连接，用真实尺寸初始化分辨率。</summary>
    public void OnHostAttached()
    {
        if (_connectRequested)
            Send("{\"c\":\"connect\"}");
    }

    public void Disconnect()
    {
        UserRequestedDisconnect = true;
        Send("{\"c\":\"disconnect\"}");
    }

    public void SendCtrlAltDel() => Send("{\"c\":\"cad\"}");

    /// <summary>把键盘焦点交给远程画面（主窗口重新激活时调用，alt-tab 回来打字仍有效）。</summary>
    public void SendFocus() => Send("{\"c\":\"focus\"}");

    private void Send(string json)
    {
        lock (_writeLock)
        {
            try
            {
                _stdin?.WriteLine(json);
                _stdin?.Flush();
            }
            catch (IOException)
            {
                // 子进程已退出，Crashed 会兜底
            }
        }
    }

    public void Dispose()
    {
        if (_deliberate)
            return;
        _deliberate = true;
        try
        {
            Send("{\"c\":\"dispose\"}");
            if (_proc is not null && !_proc.WaitForExit(1500))
                _proc.Kill();
        }
        catch (Exception)
        {
            // 关闭竞态可忽略
        }
        finally
        {
            _proc?.Dispose();
        }
    }
}
