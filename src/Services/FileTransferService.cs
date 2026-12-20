using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace QTBarExtension.Services;

/// <summary>
/// SHFileOperationW によるファイルの移動／コピー。
/// Explorer標準の確認ダイアログ（上書き確認・進捗・エラー・元に戻す対応）がそのまま使われる。
/// </summary>
public static class FileTransferService
{
    private const uint FO_MOVE = 0x0001;
    private const uint FO_COPY = 0x0002;
    private const ushort FOF_ALLOWUNDO        = 0x0040;
    private const ushort FOF_RENAMEONCOLLISION = 0x0008;

    // x64 のみ対象（既定パッキング=8）。
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint   wFunc;
        public string pFrom;
        public string pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperationW(ref SHFILEOPSTRUCT lpFileOp);

    /// <summary>Explorer既定: 同一ドライブ→移動、別ドライブ→コピー。</summary>
    public static bool IsSameDrive(string a, string b)
    {
        try
        {
            string ra = Path.GetPathRoot(Path.GetFullPath(a)) ?? "";
            string rb = Path.GetPathRoot(Path.GetFullPath(b)) ?? "";
            return string.Equals(ra, rb, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>
    /// 別スレッド(STA)で実行する。確認ダイアログ表示中もドラッグ元(Explorer)やUIをブロックしない。
    /// </summary>
    public static void TransferAsync(IEnumerable<string> sources, string destDir,
        bool move, IntPtr ownerHwnd)
    {
        var src = sources.Where(s => File.Exists(s) || Directory.Exists(s)).ToList();
        if (src.Count == 0 || !Directory.Exists(destDir)) return;

        // 同じフォルダへの「移動」は何もしない
        if (move)
        {
            src = src.Where(s =>
                !string.Equals(Path.GetDirectoryName(s.TrimEnd('\\')),
                               destDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)).ToList();
            if (src.Count == 0) return;
        }

        bool sameFolderCopy = src.Any(s =>
            string.Equals(Path.GetDirectoryName(s.TrimEnd('\\')),
                          destDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));

        var t = new Thread(() =>
        {
            try
            {
                var op = new SHFILEOPSTRUCT
                {
                    hwnd   = ownerHwnd,
                    wFunc  = move ? FO_MOVE : FO_COPY,
                    // 二重ヌル終端
                    pFrom  = string.Join("\0", src) + "\0\0",
                    pTo    = destDir + "\0\0",
                    fFlags = (ushort)(FOF_ALLOWUNDO | (sameFolderCopy ? FOF_RENAMEONCOLLISION : 0)),
                };
                SHFileOperationW(ref op);
            }
            catch (Exception ex)
            {
                try { QTBarExtension.Core.CrashLogger.Write("FileTransfer", ex); } catch { }
            }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
    }
}
