using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace QTBarExtension.Models;

public class TabEntry
{
    public string Path  { get; set; } = "";
    public string Label { get; set; } = "";
    public bool   Locked { get; set; }
}

/// <summary>終了時に復元するExplorerウィンドウ1つ分のタブ状態。</summary>
public class SessionWindow
{
    public long           Hwnd        { get; set; }
    public int            ActiveIndex { get; set; }
    public List<TabEntry> Tabs        { get; set; } = [];
    public DateTime       ClosedAt    { get; set; }
    public bool           Crashed     { get; set; }
}

public class TabGroup
{
    public Guid          Id       { get; set; } = Guid.NewGuid();
    public string        Name     { get; set; } = "グループ";
    public string        Color    { get; set; } = "#5B9BD5";
    public List<TabEntry> Tabs    { get; set; } = [];
    public DateTime      LastUsed { get; set; } = DateTime.Now;
}

public class HistoryItem
{
    public string   Path      { get; set; } = "";
    public DateTime VisitedAt { get; set; } = DateTime.Now;
}

public class AppSettings
{
    public List<TabGroup>    TabGroups        { get; set; } = [];
    public List<HistoryItem> History          { get; set; } = [];
    // 前回のタブ状態（アプリ再起動時にタブを1つへ戻さず復元するため）
    public List<SessionWindow> Session        { get; set; } = [];
    // Explorerの異常終了で消え、開き直し待ちのタブ状態
    public List<SessionWindow> Recovery       { get; set; } = [];
    // 最近閉じた/消えたウィンドウ（トレイメニューから手動復元）
    public List<SessionWindow> ClosedWindows  { get; set; } = [];
    // Explorerの異常終了・再起動後にウィンドウとタブを自動で開き直す
    public bool              AutoRestoreAfterCrash { get; set; } = true;
    public int               MaxHistory       { get; set; } = 200;
    // 注意：自動起動の実際の有効/無効はレジストリ（Core.StartupRegistration）が正であり、
    // このフラグはUIから参照/更新されない。settings.jsonの後方互換性のためフィールドのみ残置。
    public bool              StartWithWindows { get; set; } = true;
    // タブバー自体の表示/非表示（デフォルトON）。OFFにすると全Explorerウィンドウで
    // タブバーを非表示にし、ShellViewを元の位置（フルサイズ）に戻す。
    public bool               ShowTabBar      { get; set; } = true;
    public int               BarHeight        { get; set; } = 30;
    public string            Theme            { get; set; } = "system";
    public string            NewTabAction     { get; set; } = "duplicate";
    public bool CtrlClickNewTab      { get; set; } = true;
    public bool MiddleClickCloseTab  { get; set; } = true;
    public bool CloseExplorerOnLast  { get; set; } = false;
    public bool EnableShiftWheelHorizontalScroll { get; set; } = true;
    public bool EnableFullNameTooltip { get; set; } = true;
    public PreviewSettings Preview { get; set; } = new();
    // ── サブフォルダメニュー設定 ──────────────────────────
    public SubFolderMenuSettings SubFolderMenu { get; set; } = new();
}

public static class SettingsStore
{
    private static readonly string _dir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                     "QTBarExtension");
    private static readonly string _path = Path.Combine(_dir, "settings.json");
    private static readonly JsonSerializerOptions _opts = new()
    {
        WriteIndented = true,
        Converters    = { new JsonStringEnumConverter() },
    };

    private static string BakPath => _path + ".bak";

    private static AppSettings? TryRead(string path)
    {
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), _opts);
        }
        catch { }
        return null;
    }

    public static AppSettings Load()
    {
        var s = TryRead(_path);
        if (s != null) return s;

        // 読み込めない場合（破損・書き込み途中のクラッシュ等）: 壊れたファイルを退避してバックアップから復元する。
        // 退避せずに既定値で起動すると、次の保存で設定が上書きされ初期化されてしまう。
        if (File.Exists(_path))
        {
            try { File.Move(_path, _path + ".corrupt-" + DateTime.Now.ToString("yyyyMMdd-HHmmss")); } catch { }
        }
        s = TryRead(BakPath);
        return s ?? CreateDefault();
    }

    public static void Save(AppSettings s)
    {
        Directory.CreateDirectory(_dir);
        string tmp = _path + ".tmp";
        // 一時ファイルへ書いてから置き換える（書き込み中に落ちても settings.json が壊れない）
        File.WriteAllText(tmp, JsonSerializer.Serialize(s, _opts));
        if (File.Exists(_path))
        {
            try { File.Copy(_path, BakPath, overwrite: true); } catch { }
            File.Move(tmp, _path, overwrite: true);
        }
        else
        {
            File.Move(tmp, _path);
        }
    }

    public static void AddHistory(AppSettings s, string path)
    {
        s.History.RemoveAll(h => h.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
        s.History.Insert(0, new HistoryItem { Path = path });
        if (s.History.Count > s.MaxHistory)
            s.History.RemoveRange(s.MaxHistory, s.History.Count - s.MaxHistory);
    }

    private static AppSettings CreateDefault()
    {
        var s = new AppSettings();
        s.TabGroups.Add(new TabGroup
        {
            Name  = "よく使うフォルダ",
            Color = "#5B9BD5",
            Tabs  =
            [
                new() { Path = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) },
                new() { Path = Environment.GetFolderPath(Environment.SpecialFolder.Desktop) },
                new() { Path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads") },
            ]
        });
        return s;
    }
}
