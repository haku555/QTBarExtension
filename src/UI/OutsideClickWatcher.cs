using System;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;

namespace QTBarExtension.UI;

/// <summary>
/// メニュー/ポップアップ表示中、自アプリのポップアップ以外（他ウィンドウ・デスクトップ等）で
/// マウスボタンが押されたら閉じる。バーは WS_EX_NOACTIVATE のため、WPF標準の
/// StaysOpen=false ではバー外クリックを検知できない。そのためボタン状態をポーリングする。
/// フックではなくポーリングなので、クリック自体は消費せずそのまま対象へ届く。
/// </summary>
internal sealed class OutsideClickWatcher
{
    private readonly DispatcherTimer _timer;
    private readonly Action _close;
    private bool _l, _r, _m;

    public OutsideClickWatcher(Action close)
    {
        _close = close;
        _timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(15) };
        _timer.Tick += OnTick;
    }

    public void Start()
    {
        // 開いた時点で押下中のボタンは「新規クリック」に数えない
        _l = Down(VK_LBUTTON); _r = Down(VK_RBUTTON); _m = Down(VK_MBUTTON);
        _timer.Start();
    }

    public void Stop() => _timer.Stop();

    private void OnTick(object? sender, EventArgs e)
    {
        bool l = Down(VK_LBUTTON), r = Down(VK_RBUTTON), m = Down(VK_MBUTTON);
        bool pressed = (l && !_l) || (r && !_r) || (m && !_m);
        _l = l; _r = r; _m = m;
        if (!pressed) return;
        if (IsOverOwnPopup()) return;
        _timer.Stop();
        _close();
    }

    /// <summary>カーソル下が、自プロセスのメニュー/Popup（PopupRoot）かどうか</summary>
    private static bool IsOverOwnPopup()
    {
        if (!GetCursorPos(out var pt)) return false;
        IntPtr h = WindowFromPoint(pt);
        if (h == IntPtr.Zero) return false;
        IntPtr root = GetAncestor(h, GA_ROOT);
        if (root == IntPtr.Zero) root = h;
        GetWindowThreadProcessId(root, out uint pid);
        if (pid != (uint)Environment.ProcessId) return false;
        var src = HwndSource.FromHwnd(root);
        return src?.RootVisual?.GetType().Name == "PopupRoot";
    }

    private static bool Down(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    private const int VK_LBUTTON = 0x01, VK_RBUTTON = 0x02, VK_MBUTTON = 0x04;
    private const uint GA_ROOT = 2;

    [StructLayout(LayoutKind.Sequential)] private struct PT { public int X, Y; }
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out PT p);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(PT p);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
}
