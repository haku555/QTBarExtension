using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using QTBarExtension.Core;
using QTBarExtension.Models;

namespace QTBarExtension.Services;

/// <summary>
/// Explorerの異常終了・再起動で消えたウィンドウのタブを復元する。
/// ユーザーが閉じた場合と区別するため、ウィンドウを持つプロセスが終了したかを調べる。
/// すべてUIスレッドから呼ぶこと。
/// </summary>
public sealed class TabRecovery
{
    private const int MaxClosed = 10;
    private const int MaxAutoRestores = 3; // AutoRestoreWindow内の上限（落ちるループ防止）
    private static readonly TimeSpan AutoRestoreWindow = TimeSpan.FromMinutes(5);

    private readonly AppSettings    _settings;
    private readonly Action         _save;
    private readonly Action<string> _notify;
    private readonly Dictionary<IntPtr, (IntPtr Process, bool IsShell)> _processes = [];
    private readonly Queue<DateTime> _autoRestores = new();
    private bool _restoring;

    public TabRecovery(AppSettings settings, Action save, Action<string> notify)
    {
        _settings = settings;
        _save     = save;
        _notify   = notify;
        KeepLeftovers();
    }

    /// <summary>
    /// 前回の終了時に残った状態（本アプリも一緒に落ちた、PC再起動など）を手動復元の一覧へ載せる。
    /// Session は従来の自動復元でも使うので残す。
    /// </summary>
    private void KeepLeftovers()
    {
        foreach (var w in _settings.Recovery) AddClosed(w);
        _settings.Recovery.Clear();
        foreach (var w in _settings.Session)
        {
            if (!IsWindow(new IntPtr(w.Hwnd))) AddClosed(Copy(w));
        }
        _save();
    }

    /// <summary>ウィンドウが生きているうちに、持ち主のプロセスのハンドルを確保する。</summary>
    public void Track(IntPtr hwnd)
    {
        if (_processes.ContainsKey(hwnd)) return;
        GetWindowThreadProcessId(hwnd, out uint pid);
        IntPtr process = OpenProcess(SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == IntPtr.Zero) return;
        GetWindowThreadProcessId(GetShellWindow(), out uint shellPid);
        _processes[hwnd] = (process, pid == shellPid);
    }

    public async Task OnWindowGoneAsync(IntPtr hwnd)
    {
        long key = hwnd.ToInt64();
        var found = _settings.Session.FirstOrDefault(w => w.Hwnd == key);
        var entry = found == null ? null : Copy(found);
        bool crashed = await HasCrashedAsync(hwnd);

        if (found != null) _settings.Session.Remove(found);
        if (entry == null || entry.Tabs.Count == 0) { _save(); return; }

        entry.ClosedAt = DateTime.Now;
        entry.Crashed  = crashed;

        if (crashed && _settings.AutoRestoreAfterCrash && AllowAutoRestore())
        {
            _settings.Recovery.Add(entry);
            _save();
            await RestorePendingAsync();
        }
        else
        {
            AddClosed(entry);
            _save();
        }
    }

    /// <summary>トレイメニューからの手動復元。</summary>
    public void Restore(SessionWindow entry)
    {
        _settings.ClosedWindows.Remove(entry);
        _settings.Recovery.Add(entry);
        _save();
        _ = RestorePendingAsync();
    }

    public static string Describe(SessionWindow w)
    {
        if (w.Tabs.Count == 0) return "（空）";
        var tab = w.Tabs[Math.Clamp(w.ActiveIndex, 0, w.Tabs.Count - 1)];
        string name = tab.Label.Length > 0 ? tab.Label : ShellHelper.GetDisplayName(tab.Path);
        string more = w.Tabs.Count > 1 ? $" ほか{w.Tabs.Count - 1}タブ" : "";
        string mark = w.Crashed ? "（異常終了）" : "";
        string when = w.ClosedAt == default ? "前回" : w.ClosedAt.ToString("M/d HH:mm");
        return $"{when}  {name}{more}{mark}".Replace("&", "&&");
    }

    private async Task<bool> HasCrashedAsync(IntPtr hwnd)
    {
        if (!_processes.Remove(hwnd, out var p)) return false;
        try
        {
            // ウィンドウの破棄からプロセス終了までの時間差を待つ（最大3秒）
            for (int i = 0; i < 30; i++)
            {
                if (WaitForSingleObject(p.Process, 0) == WAIT_OBJECT_0)
                {
                    // シェルは通常の操作では終了しない。別プロセス起動の窓は正常に閉じれば終了コード0
                    return p.IsShell || (GetExitCodeProcess(p.Process, out uint code) && code != 0);
                }
                await Task.Delay(100);
            }
            return false;
        }
        finally { CloseHandle(p.Process); }
    }

    private bool AllowAutoRestore()
    {
        // 同時に消えた複数ウィンドウは1回の異常終了として数える
        var now = DateTime.Now;
        while (_autoRestores.Count > 0 && now - _autoRestores.Peek() > AutoRestoreWindow)
            _autoRestores.Dequeue();
        if (_autoRestores.Count > 0 && now - _autoRestores.Last() < TimeSpan.FromSeconds(10)) return true;
        if (_autoRestores.Count >= MaxAutoRestores) return false;
        _autoRestores.Enqueue(now);
        return true;
    }

    private async Task RestorePendingAsync()
    {
        if (_restoring) return;
        _restoring = true;
        try
        {
            while (_settings.Recovery.Count > 0)
            {
                // シェル（タスクバー）が戻り、落ち着くまで待つ
                while (GetShellWindow() == IntPtr.Zero) await Task.Delay(1000);
                await Task.Delay(3000);
                if (_settings.Recovery.Count == 0) break;

                var entry = _settings.Recovery[0];
                string? folder = PickFolder(entry);
                if (folder != null)
                {
                    ExplorerLauncher.OpenFolderInFront(folder);
                    // 新しいバーがこの状態を引き取る（Recoveryから消える）のを待つ
                    for (int i = 0; i < 100 && _settings.Recovery.Contains(entry); i++)
                        await Task.Delay(100);
                }

                if (_settings.Recovery.Remove(entry))
                {
                    AddClosed(entry); // 開けなかった分は手動復元できるように残す
                    _notify("タブを復元できませんでした。トレイメニューから再試行できます。");
                }
                else
                {
                    _notify($"Explorerのタブを復元しました（{entry.Tabs.Count}タブ）。");
                }
                _save();
            }
        }
        catch (Exception ex) { CrashLogger.Write("TabRecovery.RestorePendingAsync", ex); }
        finally { _restoring = false; }
    }

    /// <summary>開くフォルダを選ぶ。アクティブタブが存在しなければ、他のタブから探す。</summary>
    private static string? PickFolder(SessionWindow w)
    {
        var paths = w.Tabs.Select(t => t.Path).ToList();
        if (w.ActiveIndex >= 0 && w.ActiveIndex < paths.Count) paths.Insert(0, paths[w.ActiveIndex]);
        foreach (var p in paths)
        {
            string local = ShellHelper.UrlToLocalPath(p);
            // ネットワークフォルダ（file://server/share）は UNC パスに変換する
            if (Uri.TryCreate(local, UriKind.Absolute, out var uri) && uri.IsUnc) local = uri.LocalPath;
            if (ShellHelper.IsVirtual(local) || Directory.Exists(local)) return local;
        }
        return null;
    }

    private void AddClosed(SessionWindow w)
    {
        if (w.Tabs.Count == 0) return;
        static string Sig(SessionWindow x) => string.Join("\n", x.Tabs.Select(t => t.Path));
        _settings.ClosedWindows.RemoveAll(x => Sig(x) == Sig(w));
        _settings.ClosedWindows.Insert(0, w);
        if (_settings.ClosedWindows.Count > MaxClosed)
            _settings.ClosedWindows.RemoveRange(MaxClosed, _settings.ClosedWindows.Count - MaxClosed);
    }

    private static SessionWindow Copy(SessionWindow w) => new()
    {
        Hwnd = w.Hwnd, ActiveIndex = w.ActiveIndex, ClosedAt = w.ClosedAt, Crashed = w.Crashed,
        Tabs = w.Tabs.Select(t => new TabEntry { Path = t.Path, Label = t.Label, Locked = t.Locked }).ToList(),
    };

    // ── P/Invoke（他クラスとの宣言重複を避けるためここに閉じる）──
    private const uint SYNCHRONIZE = 0x00100000, PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint WAIT_OBJECT_0 = 0;

    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(IntPtr h, out uint code);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
}
