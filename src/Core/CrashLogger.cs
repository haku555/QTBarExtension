using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace QTBarExtension.Core;

/// <summary>
/// 未処理例外とリソース使用量を %AppData%\QTBarExtension\crash.log に記録する。
/// 「いつの間にか落ちる」原因（例外の種類・メモリ/ハンドル/GDI枯渇）を特定するための診断用。
/// </summary>
public static class CrashLogger
{
    private static readonly object _lock = new();
    private static DispatcherTimer? _monitor;
    private static DateTime _lastWarn = DateTime.MinValue;

    [DllImport("user32.dll")]
    private static extern uint GetGuiResources(IntPtr hProcess, uint uiFlags);

    private static string LogDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "QTBarExtension");
    private static string LogPath => Path.Combine(LogDir, "crash.log");

    public static void Install(System.Windows.Application app)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Write($"AppDomain.UnhandledException (terminating={e.IsTerminating})", e.ExceptionObject as Exception);

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Write("TaskScheduler.UnobservedTaskException", e.Exception);
            e.SetObserved();
        };

        // UIスレッドの例外は記録して継続（プレビュー等の一時的な失敗でアプリ全体を落とさない）
        app.DispatcherUnhandledException += (_, e) =>
        {
            Write("Dispatcher.UnhandledException", e.Exception);
            e.Handled = true;
        };

        // 5分ごとにリソースを点検し、異常に増えていたら記録する
        _monitor = new DispatcherTimer { Interval = TimeSpan.FromMinutes(5) };
        _monitor.Tick += (_, _) => CheckResources();
        _monitor.Start();
    }

    private static void CheckResources()
    {
        try
        {
            using var p = Process.GetCurrentProcess();
            long privateMb = p.PrivateMemorySize64 / 1024 / 1024;
            uint gdi = GetGuiResources(p.Handle, 0);
            uint user = GetGuiResources(p.Handle, 1);
            if ((privateMb > 1024 || p.HandleCount > 5000 || gdi > 5000 || user > 5000) &&
                DateTime.Now - _lastWarn > TimeSpan.FromMinutes(30))
            {
                _lastWarn = DateTime.Now;
                Write("リソース使用量が高い状態です", null);
            }
        }
        catch { }
    }

    public static void Write(string title, Exception? ex)
    {
        try
        {
            lock (_lock)
            {
                Directory.CreateDirectory(LogDir);
                var fi = new FileInfo(LogPath);
                if (fi.Exists && fi.Length > 1024 * 1024)
                {
                    try { File.Move(LogPath, LogPath + ".old", overwrite: true); } catch { }
                }

                string stats = "";
                try
                {
                    using var p = Process.GetCurrentProcess();
                    stats = $"WorkingSet={p.WorkingSet64 / 1024 / 1024}MB, Private={p.PrivateMemorySize64 / 1024 / 1024}MB, " +
                            $"Managed={GC.GetTotalMemory(false) / 1024 / 1024}MB, Handles={p.HandleCount}, " +
                            $"GDI={GetGuiResources(p.Handle, 0)}, USER={GetGuiResources(p.Handle, 1)}, Threads={p.Threads.Count}";
                }
                catch { }

                File.AppendAllText(LogPath,
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {title}\n  {stats}\n" +
                    (ex != null ? ex + "\n" : "") + "\n");
            }
        }
        catch { }
    }
}
