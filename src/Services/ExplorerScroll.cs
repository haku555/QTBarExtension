using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Automation;

namespace QTBarExtension.Services;

/// <summary>ファイル一覧のスクロール位置（パーセント。スクロールできない方向は -1）。</summary>
public readonly record struct ScrollPosition(double Horizontal, double Vertical);

/// <summary>
/// Explorerのファイル一覧のスクロール位置を UI Automation で読み書きする。
/// 検索は ShellTabWindowClass 以下に限る（自分のタブバーを辿ると応答待ちで固まるため）。
/// </summary>
public static class ExplorerScroll
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string? title);

    public static ScrollPosition? TryGet(IntPtr explorer) => Run<ScrollPosition?>(() =>
    {
        var c = FindScroll(explorer)?.Current;
        return c == null ? null
            : new ScrollPosition(c.Value.HorizontalScrollPercent, c.Value.VerticalScrollPercent);
    });

    /// <summary>位置を設定する。すでに目的の位置なら true。</summary>
    public static bool Apply(IntPtr explorer, ScrollPosition pos) => Run(() =>
    {
        var scroll = FindScroll(explorer);
        if (scroll == null) return false;
        var c = scroll.Current;
        double h = c.HorizontallyScrollable && pos.Horizontal >= 0 ? pos.Horizontal : ScrollPattern.NoScroll;
        double v = c.VerticallyScrollable   && pos.Vertical   >= 0 ? pos.Vertical   : ScrollPattern.NoScroll;
        // まだスクロールできない（読み込み中の）場合は、合ったと見なさない
        if ((pos.Horizontal > 0 && h < 0) || (pos.Vertical > 0 && v < 0)) return false;
        if ((h < 0 || Math.Abs(c.HorizontalScrollPercent - h) < 0.5) &&
            (v < 0 || Math.Abs(c.VerticalScrollPercent   - v) < 0.5)) return true;
        scroll.SetScrollPercent(h, v);
        return false;
    });

    private static ScrollPattern? FindScroll(IntPtr explorer)
    {
        IntPtr tab = FindWindowEx(explorer, IntPtr.Zero, "ShellTabWindowClass", null);
        if (tab == IntPtr.Zero) return null;
        var view = AutomationElement.FromHandle(tab).FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ClassNameProperty, "UIItemsView"));
        return view != null && view.TryGetCurrentPattern(ScrollPattern.Pattern, out var p)
            ? (ScrollPattern)p : null;
    }

    // UI Automation はUIスレッド外で呼び、応答がなければ諦める
    private static T? Run<T>(Func<T> func)
    {
        try
        {
            var task = Task.Run(func);
            return task.Wait(700) ? task.Result : default;
        }
        catch { return default; }
    }
}
