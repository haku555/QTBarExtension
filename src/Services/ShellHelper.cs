using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using QTBarExtension.Core;

namespace QTBarExtension.Services;

/// <summary>
/// Shell.Application COMオブジェクトへのアクセスを安全にラップ。
/// 呼び出し元は必ずUIスレッド(Dispatcher)から呼ぶこと。
/// </summary>
public static class ShellHelper
{
    public record ExplorerTab(IntPtr Hwnd, string LocationURL);

    public static List<ExplorerTab> GetAllExplorerTabs()
    {
        var result = new List<ExplorerTab>();
        object? shellObj = null;
        dynamic? windows  = null;
        try
        {
            var shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType == null) return result;
            shellObj = Activator.CreateInstance(shellType);
            if (shellObj == null) return result;

            dynamic shell = shellObj;
            windows = shell.Windows();
            int count = (int)windows.Count;

            for (int i = 0; i < count; i++)
            {
                try
                {
                    dynamic? win = windows.Item(i);
                    if (win == null) continue;
                    IntPtr hwnd = (IntPtr)(int)win.HWND;
                    if (hwnd == IntPtr.Zero) continue;
                    string url = "";
                    try { url = (string?)win.LocationURL ?? ""; } catch { }
                    if (url.Length == 0) url = GetVirtualLocation((object)win);
                    result.Add(new ExplorerTab(hwnd, url));
                }
                catch { }
            }
        }
        catch { }
        finally
        {
            try { if (windows  != null) Marshal.ReleaseComObject(windows);  } catch { }
            try { if (shellObj != null) Marshal.ReleaseComObject(shellObj); } catch { }
        }
        return result;
    }

    /// <summary>ホームやPCなど、ファイルパスを持たない場所かどうか。</summary>
    public static bool IsVirtual(string path) =>
        path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// ホームやPCは LocationURL が空になるため、"shell:::{GUID}" 形式で表す。
    /// 表示名はこの時点でしか簡単に取れないので、名前キャッシュに登録する。
    /// </summary>
    private static string GetVirtualLocation(object window)
    {
        try
        {
            dynamic win  = window;
            dynamic self = win.Document.Folder.Self;
            string path = (string?)self.Path ?? "";
            if (!path.StartsWith("::", StringComparison.Ordinal)) return "";
            string url = "shell:" + path;
            _nameCache[url] = (string?)self.Name ?? path;
            return url;
        }
        catch { return ""; }
    }

    public static bool NavigateTo(IntPtr explorerHwnd, string localPath)
    {
        object? shellObj = null;
        dynamic? windows  = null;
        try
        {
            var shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType == null) return false;
            shellObj = Activator.CreateInstance(shellType);
            if (shellObj == null) return false;

            dynamic shell = shellObj;
            windows = shell.Windows();
            int count = (int)windows.Count;

            for (int i = 0; i < count; i++)
            {
                try
                {
                    dynamic? win = windows.Item(i);
                    if (win == null) continue;
                    IntPtr hwnd = (IntPtr)(int)win.HWND;
                    if (hwnd != explorerHwnd) continue;
                    win.Navigate(localPath);
                    return true;
                }
                catch { }
            }
        }
        catch { }
        finally
        {
            try { if (windows  != null) Marshal.ReleaseComObject(windows);  } catch { }
            try { if (shellObj != null) Marshal.ReleaseComObject(shellObj); } catch { }
        }
        return false;
    }

    public static string UrlToLocalPath(string url)
    {
        if (string.IsNullOrEmpty(url)) return url;
        if (url.StartsWith("file:///", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                return Uri.UnescapeDataString(
                    url.Replace("file:///", "", StringComparison.OrdinalIgnoreCase)
                       .Replace('/', '\\'));
            }
            catch { }
        }
        // ネットワークフォルダ（file://server/share）は UNC パスに変換する
        else if (url.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            return @"\\" + Uri.UnescapeDataString(url[7..]).Replace('/', '\\');
        return url;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _nameCache
        = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>再起動直後など、名前がまだ記録されていない仮想フォルダの表示名。</summary>
    private static string GetVirtualName(string url)
    {
        try
        {
            var shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType != null)
            {
                dynamic shell = Activator.CreateInstance(shellType)!;
                string? name = (string?)shell.NameSpace(url).Self.Name;
                if (!string.IsNullOrEmpty(name)) return _nameCache[url] = name;
            }
        }
        catch { }
        return "フォルダ";
    }

    public static string GetDisplayName(string pathOrUrl)
    {
        string local = UrlToLocalPath(pathOrUrl);
        if (string.IsNullOrEmpty(local)) return local;

        // Explorerと同じ表示名（「Documents」→「ドキュメント」、ドライブ名など）を使う
        if (_nameCache.TryGetValue(local, out var cached)) return cached;
        if (IsVirtual(local)) return GetVirtualName(local);
        string name = "";
        try
        {
            if (System.IO.Directory.Exists(local))
            {
                var shfi = new NativeMethods.SHFILEINFO();
                IntPtr r = NativeMethods.SHGetFileInfo(local, 0, ref shfi,
                    (uint)Marshal.SizeOf(shfi), 0x00000200 /* SHGFI_DISPLAYNAME */);
                if (r != IntPtr.Zero) name = shfi.szDisplayName ?? "";
            }
        }
        catch { }
        if (string.IsNullOrEmpty(name))
        {
            name = System.IO.Path.GetFileName(local.TrimEnd('\\'));
            if (string.IsNullOrEmpty(name)) name = local;
        }
        if (_nameCache.Count > 500) _nameCache.Clear();
        _nameCache[local] = name;
        return name;
    }
}
