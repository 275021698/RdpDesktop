using Avalonia;
using RdpDesktop.Services;
using System.Runtime.InteropServices;

namespace RdpDesktop;

internal static class Program
{
    // Avalonia 配置、初始化和发现位于 App.axaml.cs 中
    [STAThread]
    public static void Main(string[] args)
    {
        // 崩溃诊断日志必须最先装好（托管/原生异常、Trace 都要在程序出事前就位）
        CrashLogger.Init();

        // 承载 RDP ActiveX（OLE 控件）前必须在 UI(STA) 线程初始化 OLE
        // 注意：OleInitialize(LPVOID pvReserved) 必须显式传 NULL，漏参会让 RCX 是垃圾值 → E_INVALIDARG
        OleInitialize(IntPtr.Zero);
        CoInitializeEx(IntPtr.Zero, 2); // COINIT_APARTMENTTHREADED

        // 会话宿主模式：独立子进程承载 RDP ActiveX——mstscax 内部崩溃只死子进程，主界面无感
        if (args.Length > 0 && args[0] == "--session-host")
        {
            Interop.SessionHost.Run();
            return;
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .WithInterFont()
        .LogToTrace();

    [DllImport("ole32.dll")]
    private static extern int OleInitialize(IntPtr pvReserved);

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);
}
