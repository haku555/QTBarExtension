using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace QTBarExtension.Services;

/// <summary>
/// ドラッグされたデータからタブにできるフォルダを取り出す。
/// 左ペインの「PC」「ホーム」などはファイルパスを持たず FileDrop に入らないため、
/// Shell IDList Array（PIDLの配列）を読む。
/// </summary>
public static class ShellDragData
{
    private const string IdListFormat = "Shell IDList Array";

    public static bool HasData(System.Windows.IDataObject data) =>
        data.GetDataPresent(System.Windows.DataFormats.FileDrop) || data.GetDataPresent(IdListFormat);

    /// <summary>実フォルダはパス、仮想フォルダは "shell:::{GUID}" 形式で返す。</summary>
    public static List<string> GetFolders(System.Windows.IDataObject data)
    {
        var result = ReadIdList(data);
        if (result.Count == 0 && data.GetData(System.Windows.DataFormats.FileDrop) is string[] files)
            result.AddRange(files.Where(Directory.Exists));
        return result;
    }

    private static List<string> ReadIdList(System.Windows.IDataObject data)
    {
        var result = new List<string>();
        try
        {
            if (!data.GetDataPresent(IdListFormat)) return result;
            if (data.GetData(IdListFormat) is not MemoryStream stream) return result;
            byte[] bytes = stream.ToArray();
            var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            try
            {
                // CIDA: 件数、オフセット配列（先頭は親フォルダ、以降は各項目）、PIDL本体
                IntPtr basePtr = pin.AddrOfPinnedObject();
                int count = BitConverter.ToInt32(bytes, 0);
                IntPtr parent = basePtr + BitConverter.ToInt32(bytes, 4);
                for (int i = 0; i < count; i++)
                {
                    IntPtr child = basePtr + BitConverter.ToInt32(bytes, 8 + i * 4);
                    IntPtr full  = ILCombine(parent, child);
                    if (full == IntPtr.Zero) continue;
                    try
                    {
                        if (ToFolder(full) is { } folder) result.Add(folder);
                    }
                    finally { ILFree(full); }
                }
            }
            finally { pin.Free(); }
        }
        catch { }
        return result;
    }

    private static string? ToFolder(IntPtr pidl)
    {
        if (SHGetNameFromIDList(pidl, SIGDN_DESKTOPABSOLUTEPARSING, out IntPtr namePtr) != 0) return null;
        string? name = Marshal.PtrToStringUni(namePtr);
        Marshal.FreeCoTaskMem(namePtr);
        if (string.IsNullOrEmpty(name)) return null;

        if (!name.StartsWith("::", StringComparison.Ordinal))
            return Directory.Exists(name) ? name : null;

        // 仮想項目はフォルダだけを受け付ける
        var info = new SHFILEINFO();
        if (SHGetFileInfo(pidl, 0, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(),
                SHGFI_PIDL | SHGFI_ATTRIBUTES) == IntPtr.Zero) return null;
        return (info.dwAttributes & SFGAO_FOLDER) != 0 ? "shell:" + name : null;
    }

    private const uint SIGDN_DESKTOPABSOLUTEPARSING = 0x80028000;
    private const uint SHGFI_PIDL       = 0x000000008;
    private const uint SHGFI_ATTRIBUTES = 0x000000800;
    private const uint SFGAO_FOLDER     = 0x20000000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int    iIcon;
        public uint   dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]  public string szTypeName;
    }

    [DllImport("shell32.dll")]
    private static extern IntPtr ILCombine(IntPtr pidl1, IntPtr pidl2);

    [DllImport("shell32.dll")]
    private static extern void ILFree(IntPtr pidl);

    [DllImport("shell32.dll")]
    private static extern int SHGetNameFromIDList(IntPtr pidl, uint sigdn, out IntPtr name);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHGetFileInfoW")]
    private static extern IntPtr SHGetFileInfo(IntPtr pidl, uint attributes,
        ref SHFILEINFO info, uint size, uint flags);
}
