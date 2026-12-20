using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Windows.Media.Imaging;
using QTBarExtension.Models;
using SharpCompress.Archives;
using SharpCompress.Common;

namespace QTBarExtension.Services;

public enum PreviewKind { None, Image, Video, Audio, Text, Unsupported }

public class PreviewInfo
{
    public PreviewKind Kind { get; set; }
    public string DisplayPath { get; set; } = "";
    public string FileName { get; set; } = "";
    public long SizeBytes { get; set; }
    public DateTime? Modified { get; set; }
    public DateTime? Created { get; set; }
    public string Dimensions { get; set; } = "";   // 画像/動画用
    public TimeSpan? Duration { get; set; }          // 動画/音声用
    public string TextContent { get; set; } = "";   // テキスト用
    public BitmapImage? Image { get; set; }
    public string? TempMediaPath { get; set; }       // アーカイブ内ファイルを展開した一時パス
    public bool IsArchiveEntry { get; set; }
    public bool IsNetworkPath { get; set; }
    public bool IsFolderItem { get; set; }           // フォルダ/zip内ナビゲーション由来
    public bool IsAnimatedWebp { get; set; }         // アニメーション画像（WebP/GIF/APNG、動画UIで表示）

    // ── フォルダ内ナビゲーション用 ──────────────────────────
    /// <summary>同フォルダ/zip内でプレビュー可能なファイルパスの一覧（null=ナビ不要）</summary>
    public List<string>? FolderItems { get; set; }
    /// <summary>FolderItems 内の現在インデックス</summary>
    public int FolderIndex { get; set; }
}

/// <summary>
/// プレビュー対象ファイルの情報を取得・デコードするサービス。
/// 画像はメモリキャッシュ(LRU, 設定の最大MiBまで)を持つ。
/// アーカイブ(zip)内ファイルは一時フォルダに展開してプレビューする。
/// フォルダ/zip ホバー時は内部の最初のプレビュー可能ファイルを返す。
/// </summary>
public class PreviewContentProvider
{
    private readonly PreviewSettings _settings;

    /// <summary>設定への参照（SubFolderMenuWindowのPreviewTooltip等で利用）</summary>
    public PreviewSettings Settings => _settings;

    // 画像キャッシュ: パス(またはzip!entry) -> (BitmapImage, byte概算サイズ)
    private readonly Dictionary<string, (BitmapImage Image, long Size)> _imageCache = new();
    private readonly LinkedList<string> _lru = new();
    private long _cacheBytes;
    // Load() はバックグラウンドスレッドから並行して呼ばれ、ClearCache() はUIスレッドから呼ばれるため、
    // Dictionary / LinkedList の破損を防ぐロックが必要
    private readonly object _cacheLock = new();

    /// <summary>現在の画像キャッシュ使用量（バイト）</summary>
    public long CacheUsageBytes { get { lock (_cacheLock) return _cacheBytes; } }

    /// <summary>現在のキャッシュエントリ数</summary>
    public int CacheEntryCount { get { lock (_cacheLock) return _imageCache.Count; } }

    // 圧縮フォルダ内の動画/音声の一時展開ファイルの上限（超えたら古い順に削除）
    private const long TempDirMaxBytes = 512L * 1024 * 1024;

    private static readonly string _tempDir =
        Path.Combine(Path.GetTempPath(), "QTBarExtension_Preview");

    public PreviewContentProvider(PreviewSettings settings)
    {
        _settings = settings;
        try { Directory.CreateDirectory(_tempDir); } catch { }
        // 前回までのセッションが残した一時ファイルを削除（ハッシュ値がセッションごとに変わるため再利用されない）
        System.Threading.Tasks.Task.Run(() => PruneTempDir(null, TimeSpan.Zero));
    }

    /// <summary>
    /// 一時展開フォルダを掃除する。olderThan 指定時はそれより古いファイルを削除、
    /// いずれの場合も合計が TempDirMaxBytes を超える間は古い順に削除する。keep は削除しない。
    /// </summary>
    private static void PruneTempDir(string? keep, TimeSpan? olderThan = null)
    {
        try
        {
            var dir = new DirectoryInfo(_tempDir);
            if (!dir.Exists) return;
            var files = dir.GetFiles().OrderBy(f => f.LastWriteTimeUtc).ToList();
            long total = files.Sum(f => f.Length);
            foreach (var f in files)
            {
                bool old = olderThan.HasValue && DateTime.UtcNow - f.LastWriteTimeUtc >= olderThan.Value;
                if (!old && total <= TempDirMaxBytes) break;
                if (keep != null && string.Equals(f.FullName, keep, StringComparison.OrdinalIgnoreCase)) continue;
                try { long len = f.Length; f.Delete(); total -= len; } catch { }
            }
        }
        catch { }
    }

    public void ClearCache()
    {
        lock (_cacheLock)
        {
            _imageCache.Clear();
            _lru.Clear();
            _cacheBytes = 0;
        }
        try
        {
            if (Directory.Exists(_tempDir))
            {
                foreach (var f in Directory.GetFiles(_tempDir))
                {
                    try { File.Delete(f); } catch { }
                }
            }
        }
        catch { }
    }

    // ── フォルダ種別判定 ─────────────────────────────────────────────

    /// <summary>通常フォルダかどうか（ファイルでもzipでもない）</summary>
    public static bool IsDirectory(string path) =>
        !string.IsNullOrEmpty(path) && Directory.Exists(path) && !File.Exists(path);

    /// <summary>zipファイル自体（内部エントリではない）かどうか ※互換用</summary>
    public static bool IsZipFile(string path) =>
        !string.IsNullOrEmpty(path) && File.Exists(path) &&
        path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

    /// <summary>圧縮フォルダファイル自体（内部エントリではない）かどうか。設定の拡張子リストで判定。</summary>
    public bool IsArchiveFile(string path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
        string ext = Path.GetExtension(path).ToLowerInvariant();
        // ".tar.gz" のような複合拡張子にも対応
        if (path.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".tar.bz2", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".tar.xz", StringComparison.OrdinalIgnoreCase))
            return _settings.ArchiveExtensions.Contains(".tar") ||
                   _settings.ArchiveExtensions.Contains(ext);
        return _settings.ArchiveExtensions.Contains(ext);
    }

    // ── フォルダ内コンテンツ列挙 ────────────────────────────────────

    /// <summary>
    /// 通常フォルダ内のプレビュー可能ファイルを列挙する（画像・動画のみ、名前順）。
    /// GetKind は設定フラグで結果が変わるため、拡張子チェックを直接行う。
    /// </summary>
    public List<string> GetFolderPreviewItems(string folderPath)
    {
        if (!Directory.Exists(folderPath)) return [];
        try
        {
            return Directory.GetFiles(folderPath)
                .Where(f => KindFromExtension(Path.GetExtension(f))
                            is PreviewKind.Image or PreviewKind.Video)
                .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch { return []; }
    }

    /// <summary>
    /// 圧縮フォルダ内のプレビュー可能エントリを列挙する（画像・動画のみ、名前順）。
    /// zip以外（rar/7z/tar/gz等）も SharpCompress 経由で対応。
    /// 返すパスは "archivePath\entry\path" 形式（Load で TryGetArchiveParts が解析できる形）。
    /// </summary>
    public List<string> GetZipPreviewItems(string zipPath) => GetArchivePreviewItems(zipPath);

    public List<string> GetArchivePreviewItems(string archivePath)
    {
        if (!File.Exists(archivePath)) return [];
        try
        {
            if (IsZipFile(archivePath))
            {
                using var zip = ZipFile.OpenRead(archivePath);
                return zip.Entries
                    .Where(e => !e.FullName.EndsWith('/') &&
                                KindFromExtension(Path.GetExtension(e.FullName))
                                is PreviewKind.Image or PreviewKind.Video)
                    .OrderBy(e => e.FullName, StringComparer.OrdinalIgnoreCase)
                    .Select(e => archivePath + "\\" + e.FullName.Replace('/', '\\'))
                    .ToList();
            }

            using var archive = ArchiveFactory.OpenArchive(archivePath);
            return archive.Entries
                .Where(e => !e.IsDirectory &&
                            KindFromExtension(Path.GetExtension(e.Key ?? ""))
                            is PreviewKind.Image or PreviewKind.Video)
                .OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase)
                .Select(e => archivePath + "\\" + (e.Key ?? "").Replace('/', '\\'))
                .ToList();
        }
        catch { return []; }
    }

    /// <summary>
    /// パスがプレビュー対象かどうか判定する。
    /// 通常パス・UNCパス・"archive.zip\entry\path" 形式（圧縮フォルダ内）に対応。
    /// フォルダ・zipファイル自体は None を返す（GetKindForFolderEntry で別処理）。
    /// </summary>
    public PreviewKind GetKind(string path)
    {
        if (string.IsNullOrEmpty(path)) return PreviewKind.None;
        if (!_settings.Enabled) return PreviewKind.None;

        // フォルダ・zipそのものはここでは None（HoverService側で判別）
        if (IsDirectory(path)) return PreviewKind.None;

        if (IsNetworkPath(path) && !_settings.PreviewNetworkFiles) return PreviewKind.None;

        if (TryGetArchiveParts(path, out _, out string entry))
        {
            if (!_settings.PreviewArchiveContents) return PreviewKind.None;
            return KindFromExtension(Path.GetExtension(entry));
        }

        return KindFromExtension(Path.GetExtension(path));
    }

    private PreviewKind KindFromExtension(string ext)
    {
        ext = ext.ToLowerInvariant();
        if (_settings.ImageExtensions.Contains(ext)) return PreviewKind.Image;
        if (_settings.VideoExtensions.Contains(ext)) return PreviewKind.Video;
        if (_settings.AudioExtensions.Contains(ext)) return PreviewKind.Audio;
        if (_settings.TextExtensions.Contains(ext)) return PreviewKind.Text;
        return PreviewKind.Unsupported;
    }

    public static bool IsNetworkPath(string path) =>
        path.StartsWith(@"\\", StringComparison.Ordinal);

    /// <summary>
    /// "C:\folder\archive.zip\sub\file.png" のような結合パスを
    /// (archivePath, internalEntryPath) に分解する。圧縮フォルダでなければ false。
    /// zip以外（rar/7z/tar/gz等、設定の ArchiveExtensions に含まれる拡張子）にも対応。
    /// </summary>
    public bool TryGetArchiveParts(string path, out string archivePath, out string entryPath)
    {
        archivePath = ""; entryPath = "";

        foreach (var ext in _settings.ArchiveExtensions)
        {
            var idx = path.IndexOf(ext, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) continue;
            int splitAt = idx + ext.Length;
            if (splitAt >= path.Length) continue;
            if (path[splitAt] != '\\' && path[splitAt] != '/') continue;

            string candidate = path[..splitAt];
            string entry = path[(splitAt + 1)..].Replace('\\', '/');
            if (File.Exists(candidate) && entry.Length > 0)
            {
                archivePath = candidate;
                entryPath = entry;
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// プレビュー情報を取得する。重い処理を含むためバックグラウンドスレッドから呼ぶこと。
    /// folderItems が非null の場合、フォルダナビゲーション情報を PreviewInfo に付加する。
    /// </summary>
    public PreviewInfo? Load(string path,
        List<string>? folderItems = null, int folderIndex = 0)
    {
        var kind = GetKind(path);
        if (kind == PreviewKind.None || kind == PreviewKind.Unsupported) return null;

        bool isArchive = TryGetArchiveParts(path, out string zipPath, out string entryPath);
        bool isNetwork = IsNetworkPath(path);

        var info = new PreviewInfo
        {
            Kind = kind,
            DisplayPath = path,
            FileName = isArchive ? Path.GetFileName(entryPath) : Path.GetFileName(path),
            IsArchiveEntry = isArchive,
            IsNetworkPath = isNetwork,
            FolderItems = folderItems,
            FolderIndex = folderIndex,
            IsFolderItem = folderItems != null,
        };

        try
        {
            if (isArchive)
            {
                LoadFromArchive(info, zipPath, entryPath);
            }
            else
            {
                if (!File.Exists(path)) return null;
                var fi = new FileInfo(path);
                info.SizeBytes = fi.Length;
                info.Modified = fi.LastWriteTime;
                info.Created = fi.CreationTime;

                switch (kind)
                {
                    case PreviewKind.Image:
                        // アニメーション画像（WebP/GIF/APNG）判定: 複数フレームがあれば動画UIで表示
                        if (IsAnimatedImageFile(path))
                        {
                            info.Kind = PreviewKind.Video;
                            info.IsAnimatedWebp = true;
                            info.TempMediaPath = path;
                        }
                        else
                        {
                            info.Image = LoadImage(path, path);
                            if (info.Image != null)
                            {
                                var (rw, rh) = GetActualImageSize(path);
                                info.Dimensions = rw > 0
                                    ? $"{rw} x {rh}"
                                    : $"{info.Image.PixelWidth} x {info.Image.PixelHeight}";
                            }
                        }
                        break;
                    case PreviewKind.Text:
                        info.TextContent = LoadTextHead(path);
                        break;
                    case PreviewKind.Video:
                    case PreviewKind.Audio:
                        info.TempMediaPath = path;
                        break;
                }
            }
        }
        catch
        {
            return null;
        }

        return info;
    }

    private void LoadFromArchive(PreviewInfo info, string archivePath, string entryPath)
    {
        if (IsZipFile(archivePath))
        {
            LoadFromZip(info, archivePath, entryPath);
            return;
        }

        using var archive = ArchiveFactory.OpenArchive(archivePath);
        var entry = archive.Entries.FirstOrDefault(e =>
            !e.IsDirectory &&
            (e.Key ?? "").Replace('\\', '/').Equals(entryPath, StringComparison.OrdinalIgnoreCase));
        if (entry == null) return;

        info.SizeBytes = entry.Size;
        info.Modified = entry.LastModifiedTime;

        string cacheKey = archivePath + "!" + entry.Key;

        switch (info.Kind)
        {
            case PreviewKind.Image:
                if (TryGetCachedImage(cacheKey, out var cached))
                {
                    info.Image = cached;
                }
                else
                {
                    using var stream = entry.OpenEntryStream();
                    using var ms = new MemoryStream();
                    stream.CopyTo(ms);
                    ms.Position = 0;
                    var (rw, rh) = GetActualImageSizeFromStream(ms);
                    ms.Position = 0;
                    var bmp = DecodeImage(ms, rw, rh);
                    if (bmp != null)
                    {
                        info.Image = bmp;
                        info.Dimensions = rw > 0
                            ? $"{rw} x {rh}"
                            : $"{bmp.PixelWidth} x {bmp.PixelHeight}";
                        // キャッシュ容量はデコード後のメモリ量で見積もる（圧縮サイズだと過小評価になる）
                        AddToCache(cacheKey, bmp, (long)bmp.PixelWidth * bmp.PixelHeight * 4);
                    }
                }
                if (info.Image != null && string.IsNullOrEmpty(info.Dimensions))
                    info.Dimensions = $"{info.Image.PixelWidth} x {info.Image.PixelHeight}";
                break;

            case PreviewKind.Text:
                using (var stream = entry.OpenEntryStream())
                {
                    info.TextContent = ReadTextHead(stream);
                }
                break;

            case PreviewKind.Video:
            case PreviewKind.Audio:
                string tempPath = Path.Combine(_tempDir,
                    SanitizeFileName(archivePath.GetHashCode().ToString("X") + "_" + Path.GetFileName(entry.Key)));
                if (!File.Exists(tempPath))
                {
                    using (var stream = entry.OpenEntryStream())
                    using (var fs = File.Create(tempPath))
                    {
                        stream.CopyTo(fs);
                    }
                    PruneTempDir(tempPath);
                }
                info.TempMediaPath = tempPath;
                break;
        }
    }

    private void LoadFromZip(PreviewInfo info, string zipPath, string entryPath)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var entry = zip.GetEntry(entryPath) ??
                    zip.Entries.FirstOrDefault(e =>
                        e.FullName.Replace('\\', '/').Equals(entryPath, StringComparison.OrdinalIgnoreCase));
        if (entry == null) return;

        info.SizeBytes = entry.Length;
        info.Modified = entry.LastWriteTime.DateTime;

        string cacheKey = zipPath + "!" + entry.FullName;

        switch (info.Kind)
        {
            case PreviewKind.Image:
                if (TryGetCachedImage(cacheKey, out var cached))
                {
                    info.Image = cached;
                }
                else
                {
                    using var stream = entry.Open();
                    using var ms = new MemoryStream();
                    stream.CopyTo(ms);
                    ms.Position = 0;
                    var (rw, rh) = GetActualImageSizeFromStream(ms);
                    ms.Position = 0;
                    var bmp = DecodeImage(ms, rw, rh);
                    if (bmp != null)
                    {
                        info.Image = bmp;
                        info.Dimensions = rw > 0
                            ? $"{rw} x {rh}"
                            : $"{bmp.PixelWidth} x {bmp.PixelHeight}";
                        AddToCache(cacheKey, bmp, (long)bmp.PixelWidth * bmp.PixelHeight * 4);
                    }
                }
                if (info.Image != null && string.IsNullOrEmpty(info.Dimensions))
                    info.Dimensions = $"{info.Image.PixelWidth} x {info.Image.PixelHeight}";
                break;

            case PreviewKind.Text:
                using (var stream = entry.Open())
                {
                    info.TextContent = ReadTextHead(stream);
                }
                break;

            case PreviewKind.Video:
            case PreviewKind.Audio:
                string tempPath = Path.Combine(_tempDir,
                    SanitizeFileName(zipPath.GetHashCode().ToString("X") + "_" + entry.Name));
                if (!File.Exists(tempPath))
                {
                    entry.ExtractToFile(tempPath, overwrite: true);
                    PruneTempDir(tempPath);
                }
                info.TempMediaPath = tempPath;
                break;
        }
    }

    private static string SanitizeFileName(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        return name;
    }

    // ── 画像読み込み ────────────────────────────────────────
    // ── 実解像度取得（デコードせずメタデータのみ読む） ────────────────
    // DecodePixelWidthによるリサイズ前の本来のピクセルサイズを返す
    private static (int w, int h) GetActualImageSize(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var decoder = BitmapDecoder.Create(fs,
                BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile,
                BitmapCacheOption.None);
            if (decoder.Frames.Count > 0)
            {
                var frame = decoder.Frames[0];
                return (frame.PixelWidth, frame.PixelHeight);
            }
        }
        catch { }
        return (0, 0);
    }

    private static (int w, int h) GetActualImageSizeFromStream(Stream stream)
    {
        try
        {
            long pos = stream.Position;
            var decoder = BitmapDecoder.Create(stream,
                BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile,
                BitmapCacheOption.None);
            stream.Position = pos;  // 巻き戻して後続のDecodeImageでも使えるように
            if (decoder.Frames.Count > 0)
            {
                var frame = decoder.Frames[0];
                return (frame.PixelWidth, frame.PixelHeight);
            }
        }
        catch { }
        return (0, 0);
    }

    private BitmapImage? LoadImage(string path, string cacheKey)
    {
        if (TryGetCachedImage(cacheKey, out var cached)) return cached;

        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        if (!_settings.UseHardwareAcceleration)
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        var (rw, rh) = GetActualImageSize(path);
        ApplyDecodeSize(bmp, rw, rh);
        bmp.UriSource = new Uri(path, UriKind.Absolute);
        bmp.EndInit();
        bmp.Freeze();

        long sizeEstimate = (long)bmp.PixelWidth * bmp.PixelHeight * 4;
        AddToCache(cacheKey, bmp, sizeEstimate);
        return bmp;
    }

    /// <summary>
    /// デコード解像度を指定する。従来どおり長辺を maxDim に合わせるが、縦長画像
    /// （例: 1000x30000）で幅基準にすると高さが巨大になりメモリを食い潰すため、
    /// 縦長のときは高さ基準にする。
    /// </summary>
    private void ApplyDecodeSize(BitmapImage bmp, int rw, int rh)
    {
        int maxDim = Math.Max(_settings.ImageMaxWidth, _settings.ImageMaxHeight) * 2;
        if (rh > rw && rw > 0) bmp.DecodePixelHeight = maxDim;
        else bmp.DecodePixelWidth = maxDim;
    }

    private BitmapImage? DecodeImage(Stream stream, int rw, int rh)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            ApplyDecodeSize(bmp, rw, rh);
            bmp.StreamSource = stream;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    // ── キャッシュ管理 ─────────────────────────────────────
    private bool TryGetCachedImage(string key, out BitmapImage image)
    {
        lock (_cacheLock)
        {
            if (_imageCache.TryGetValue(key, out var entry))
            {
                _lru.Remove(key);
                _lru.AddFirst(key);
                image = entry.Image;
                return true;
            }
        }
        image = null!;
        return false;
    }

    private void AddToCache(string key, BitmapImage image, long sizeBytes)
    {
        long maxBytes = (long)_settings.ImageCacheMaxMiB * 1024 * 1024;
        if (sizeBytes > maxBytes) return;

        lock (_cacheLock)
        {
            if (_imageCache.TryGetValue(key, out var existing))
            {
                _cacheBytes -= existing.Size;
                _lru.Remove(key);
            }

            _imageCache[key] = (image, sizeBytes);
            _lru.AddFirst(key);
            _cacheBytes += sizeBytes;

            while (_cacheBytes > maxBytes && _lru.Count > 0)
            {
                var lastKey = _lru.Last!.Value;
                _lru.RemoveLast();
                if (_imageCache.TryGetValue(lastKey, out var old))
                {
                    _cacheBytes -= old.Size;
                    _imageCache.Remove(lastKey);
                }
            }
        }
    }

    // ── テキスト読み込み ────────────────────────────────────
    private string LoadTextHead(string path)
    {
        using var fs = File.OpenRead(path);
        return ReadTextHead(fs);
    }

    private string ReadTextHead(Stream stream)
    {
        int maxBytes = Math.Max(1, _settings.TextReadKiB) * 1024;
        var buffer = new byte[maxBytes];
        int read = 0;
        // Read() は要求より少なく返すことがあるため、上限まで／終端まで繰り返す
        while (read < maxBytes)
        {
            int n = stream.Read(buffer, read, maxBytes - read);
            if (n <= 0) break;
            read += n;
        }
        if (read <= 0) return "";
        bool truncated = false;
        if (read == maxBytes)
        {
            try { truncated = stream.ReadByte() != -1; } catch { }
        }

        Encoding enc = Encoding.UTF8;
        int skip = 0;
        if (read >= 3 && buffer[0] == 0xEF && buffer[1] == 0xBB && buffer[2] == 0xBF)
        {
            enc = Encoding.UTF8; skip = 3;
        }
        else if (read >= 2 && buffer[0] == 0xFF && buffer[1] == 0xFE)
        {
            enc = Encoding.Unicode; skip = 2;
        }
        else if (read >= 2 && buffer[0] == 0xFE && buffer[1] == 0xFF)
        {
            enc = Encoding.BigEndianUnicode; skip = 2;
        }
        else
        {
            enc = LooksLikeUtf8(buffer, read) ? Encoding.UTF8 : Encoding.GetEncoding(932);
        }

        string text;
        try { text = enc.GetString(buffer, skip, read - skip); }
        catch { text = Encoding.UTF8.GetString(buffer, 0, read); }
        if (truncated)
            text += "\n\n… （読み込みサイズ上限のため以降を省略。設定で変更できます）";
        return text;
    }

    private static bool LooksLikeUtf8(byte[] buf, int len)
    {
        int i = 0;
        while (i < len)
        {
            byte b = buf[i];
            if (b < 0x80) { i++; continue; }
            int extra;
            if ((b & 0xE0) == 0xC0) extra = 1;
            else if ((b & 0xF0) == 0xE0) extra = 2;
            else if ((b & 0xF8) == 0xF0) extra = 3;
            else return false;
            if (i + extra >= len) return true;
            for (int j = 1; j <= extra; j++)
                if ((buf[i + j] & 0xC0) != 0x80) return false;
            i += extra + 1;
        }
        return true;
    }

    // ── アニメーション画像判定（WebP / GIF / APNG） ─────────
    /// <summary>
    /// 拡張子に応じてアニメーション画像かどうかを判定する。
    /// WebPはRIFFチャンクを直接スキャン（高速）、GIF/PNG(APNG)はWICデコーダの
    /// フレーム数で判定する（複数フレーム = アニメーション）。
    /// </summary>
    private static bool IsAnimatedImageFile(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        try
        {
            if (ext == ".webp") return IsAnimatedWebpFile(path);
            if (ext == ".gif" || ext == ".png")
            {
                using var fs = File.OpenRead(path);
                var decoder = BitmapDecoder.Create(fs,
                    BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                return decoder.Frames.Count > 1;
            }
        }
        catch { }
        return false;
    }

    // ── アニメーションWebP判定 ────────────────────────────
    /// <summary>
    /// WebPファイルにANIMチャンクが含まれているかチェックする。
    /// WebPフォーマット: RIFF????WEBP の後にチャンクが続く。
    /// ANIMチャンクが存在すればアニメーション。
    /// </summary>
    private static bool IsAnimatedWebpFile(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            // 最低でも12バイト（RIFFヘッダ）必要
            if (fs.Length < 12) return false;
            var header = new byte[12];
            if (fs.Read(header, 0, 12) < 12) return false;
            // RIFF????WEBP チェック
            if (header[0] != 'R' || header[1] != 'I' || header[2] != 'F' || header[3] != 'F') return false;
            if (header[8] != 'W' || header[9] != 'E' || header[10] != 'B' || header[11] != 'P') return false;

            // チャンクをスキャンして ANIM を探す（先頭から最大64KBまで）
            long scanLimit = Math.Min(fs.Length, 65536);
            var chunkHeader = new byte[8];
            while (fs.Position + 8 <= scanLimit)
            {
                if (fs.Read(chunkHeader, 0, 8) < 8) break;
                string chunkId = System.Text.Encoding.ASCII.GetString(chunkHeader, 0, 4);
                uint chunkSize = (uint)(chunkHeader[4] | chunkHeader[5] << 8 |
                                        chunkHeader[6] << 16 | chunkHeader[7] << 24);
                if (chunkId == "ANIM") return true;
                // 奇数サイズのチャンクはパディングバイトあり
                long skip = chunkSize + (chunkSize % 2);
                fs.Seek(skip, SeekOrigin.Current);
            }
            return false;
        }
        catch { return false; }
    }
}
