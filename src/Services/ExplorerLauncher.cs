using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;

namespace QTBarExtension.Services;

/// <summary>
/// 新しいExplorerウィンドウを開き、必ず最前面に出す。
/// explorer.exe は別プロセスのためウィンドウ生成が非同期で、後面に出ることがある。
/// 起動前のCabinetWClass一覧を控え、新規に現れたウィンドウを前面化する。
/// </summary>
public static class ExplorerLauncher
{
    public static void OpenFolderInFront(string path)
    {
        var before = SnapshotCabinets();
        try { System.Diagnostics.Process.Start("explorer.exe", "\"" + path + "\""); }
        catch { return; }

        int elapsed = 0;
        IntPtr found = IntPtr.Zero;
        int settle = 0;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        timer.Tick += (_, _) =>
        {
            elapsed += 50;
            if (found == IntPtr.Zero)
            {
                foreach (var h in SnapshotCabinets())
                {
                    if (!before.Contains(h) && IsWindowVisible(h)) { found = h; break; }
                }
                if (found != IntPtr.Zero) ForceForeground(found);
            }
            else
            {
                // 表示直後のレイアウト・Z順変更で後面に回る場合に備え、数回再試行
                settle++;
                if (GetForegroundWindow() != found) ForceForeground(found);
                if (settle >= 4) { timer.Stop(); return; }
            }
            if (elapsed >= 4000) timer.Stop();
        };
        timer.Start();
    }

    /// <summary>表示中のExplorerウィンドウを手前にある順で返す。</summary>
    public static List<IntPtr> CabinetsInZOrder()
    {
        var list = new List<IntPtr>();
        var sb = new StringBuilder(64);
        EnumWindows((h, _) => // EnumWindowsはZ順（手前から）で列挙する
        {
            sb.Clear();
            GetClassName(h, sb, 64);
            if (sb.ToString() == "CabinetWClass" && IsWindowVisible(h)) list.Add(h);
            return true;
        }, IntPtr.Zero);
        return list;
    }

    private static HashSet<IntPtr> SnapshotCabinets()
    {
        var set = new HashSet<IntPtr>();
        var sb = new StringBuilder(64);
        EnumWindows((h, _) =>
        {
            sb.Clear();
            GetClassName(h, sb, 64);
            if (sb.ToString() == "CabinetWClass") set.Add(h);
            return true;
        }, IntPtr.Zero);
        return set;
    }

    public static void ForceForeground(IntPtr hwnd)
    {
        if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);

        // TOPMOST → NOTOPMOST でZ順を最上位へ（アクティブ化はSetForegroundWindowで行う）
        const uint flags = SWP_NOMOVE | SWP_NOSIZE;
        SetWindowPos(hwnd, HWND_TOPMOST,   0, 0, 0, 0, flags);
        SetWindowPos(hwnd, HWND_NOTOPMOST, 0, 0, 0, 0, flags);
        BringWindowToTop(hwnd);
        SetForegroundWindow(hwnd);

        if (GetForegroundWindow() != hwnd)
        {
            // フォアグラウンド制限の回避（AttachThreadInput は使わない）
            keybd_event(VK_MENU, 0, 0, UIntPtr.Zero);
            keybd_event(VK_MENU, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
            SetForegroundWindow(hwnd);
        }
    }

    // ── P/Invoke（他クラスとの宣言重複を避けるためここに閉じる）──
    private const int  SW_RESTORE = 9;
    private const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002;
    private const byte VK_MENU = 0x12;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private static readonly IntPtr HWND_TOPMOST   = new(-1);
    private static readonly IntPtr HWND_NOTOPMOST = new(-2);

    private delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint f);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr h);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
}
