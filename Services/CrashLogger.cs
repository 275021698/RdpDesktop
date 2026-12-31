using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace RdpDesktop.Services;

/// <summary>
/// 崩溃诊断日志：进程启动、托管未处理异常、原生 SEH 崩溃（附 minidump）、Avalonia Trace 日志
/// 统一写入 %LOCALAPPDATA%\RdpDesktop\Logs\app.log。闪退后把该目录发出来即可定位。
/// 注意：日志系统自身任何失败都必须吞掉，绝不能影响程序运行。
/// </summary>
public static class CrashLogger
{
    private static readonly object Gate = new();
    private static readonly string LogDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RdpDesktop", "Logs");
    private static readonly string LogPath = Path.Combine(LogDir, "app.log");
    private const long MaxLogBytes = 4 * 1024 * 1024;

    // 必须保持字段引用，否则委托被 GC 回收后原生回调变野指针
    private static NativeFilterDelegate? _nativeFilter;
    private static bool _dumpWritten;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int NativeFilterDelegate(IntPtr exceptionPointers);

    public static void Init()
    {
        try
        {
            System.IO.Directory.CreateDirectory(LogDir);
            RotateIfNeeded();

            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                var detail = e.ExceptionObject is Exception ex
                    ? ex.ToString()
                    : e.ExceptionObject?.ToString() ?? "(null)";
                Write("CRASH-Managed", $"IsTerminating={e.IsTerminating}\n{detail}");
                TryWriteDump(IntPtr.Zero);
            };

            TaskScheduler.UnobservedTaskException += (_, e) =>
                Write("Warn-UnobservedTask", e.Exception.ToString());

            AppDomain.CurrentDomain.ProcessExit += (_, _) => Write("Exit", "ProcessExit");

            // 原生/COM 崩溃（AV、栈破坏等）不走托管事件，用 SEH 顶层过滤器兜底
            _nativeFilter = NativeExceptionFilter;
            SetUnhandledExceptionFilter(_nativeFilter);

            // AppBuilder.LogToTrace() 的 Avalonia 内部日志也落盘，闪退前的异常征兆能查到
            Trace.Listeners.Add(new FileTraceListener());

            Write("Start", BuildInfo());
        }
        catch
        {
            // 日志初始化失败不能影响程序
        }
    }

    /// <summary>写一条日志（多行内容原样保留，便于看堆栈）。</summary>
    public static void Write(string tag, string message)
    {
        lock (Gate)
        {
            try
            {
                System.IO.Directory.CreateDirectory(LogDir);
                var header = new StringBuilder()
                    .Append('[').Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"))
                    .Append("] [").Append(tag).Append("] ").AppendLine();
                File.AppendAllText(LogPath, header + message + Environment.NewLine);
            }
            catch
            {
                // 写日志失败只能放弃
            }
        }
    }

    private static void RotateIfNeeded()
    {
        try
        {
            var fi = new FileInfo(LogPath);
            if (!fi.Exists || fi.Length <= MaxLogBytes)
                return;
            var old = Path.Combine(LogDir, "app.old.log");
            if (File.Exists(old))
                File.Delete(old);
            File.Move(LogPath, old);
        }
        catch
        {
            // 轮转失败就继续追加写
        }
    }

    private static string BuildInfo()
    {
        var asm = System.Reflection.Assembly.GetEntryAssembly();
        return string.Join("\n",
            $"版本 {asm?.GetName().Version}",
            $".NET {Environment.Version} / 64位进程={Environment.Is64BitProcess}",
            RuntimeInformation.OSDescription,
            $"进程ID {Environment.ProcessId} 启动 {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
    }

    // ---------------- 原生崩溃 ----------------

    /// <summary>
    /// SEH 顶层过滤器：记录异常码/出错地址并导出 minidump，然后返回 0 交给系统/WER 继续处理
    /// （保持默认崩溃行为，不改变程序原有表现）。
    /// </summary>
    private static int NativeExceptionFilter(IntPtr exceptionPointers)
    {
        try
        {
            var code = 0;
            var address = IntPtr.Zero;
            if (exceptionPointers != IntPtr.Zero)
            {
                // EXCEPTION_POINTERS { ExceptionRecord*, ContextRecord* }；
                // EXCEPTION_RECORD { ExceptionCode@0, ExceptionFlags@4, ExceptionRecord@8, ExceptionAddress@16 }
                var record = Marshal.ReadIntPtr(exceptionPointers);
                if (record != IntPtr.Zero)
                {
                    code = Marshal.ReadInt32(record);
                    address = Marshal.ReadIntPtr(record, 2 * IntPtr.Size);
                }
            }
            Write("CRASH-Native", $"异常码=0x{code:X8}  出错地址=0x{address.ToInt64():X}");
            TryWriteDump(exceptionPointers);
        }
        catch
        {
            // 过滤器里绝不能再抛异常
        }
        return 0; // EXCEPTION_CONTINUE_SEARCH
    }

    /// <summary>导出 minidump 到 Logs 目录（整个进程只写一份，托管/原生崩溃共用）。</summary>
    private static void TryWriteDump(IntPtr exceptionPointers)
    {
        lock (Gate)
        {
            if (_dumpWritten)
                return;
            try
            {
                System.IO.Directory.CreateDirectory(LogDir);
                var path = Path.Combine(LogDir, $"crash_{DateTime.Now:yyyyMMdd_HHmmss}.dmp");
                using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
                using var proc = Process.GetCurrentProcess();
                var ok = MiniDumpWriteDump(
                    proc.Handle, (uint)proc.Id, fs.SafeFileHandle.DangerousGetHandle(),
                    MiniDumpTypeNormal, exceptionPointers, IntPtr.Zero, IntPtr.Zero);
                _dumpWritten = ok;
                Write(ok ? "Dump" : "Dump-Failed",
                    ok ? $"已导出 {Path.GetFileName(path)}" : "MiniDumpWriteDump 返回 false");
            }
            catch (Exception ex)
            {
                Write("Dump-Failed", ex.Message);
            }
        }
    }

    private const uint MiniDumpTypeNormal = 0; // 带线程栈与模块列表，体积最小

    [DllImport("dbghelp.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MiniDumpWriteDump(
        IntPtr hProcess, uint processId, IntPtr hFile, uint dumpType,
        IntPtr exceptionParam, IntPtr userStreamParam, IntPtr callbackParam);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr SetUnhandledExceptionFilter(NativeFilterDelegate lpTopLevelExceptionFilter);

    // ---------------- Trace 落盘 ----------------

    private sealed class FileTraceListener : TraceListener
    {
        // 显式调用外层 CrashLogger.Write，避免命中 TraceListener.Write(name, message) 造成自递归
        public override void Write(string? message)
        {
            if (!string.IsNullOrEmpty(message))
                CrashLogger.Write("Trace", message);
        }

        public override void WriteLine(string? message)
        {
            if (!string.IsNullOrEmpty(message))
                CrashLogger.Write("Trace", message);
        }
    }
}
