using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using QTBarExtension.Core;
using QTBarExtension.Models;
using QTBarExtension.Services;
using QTBarExtension.UI;

namespace QTBarExtension;

public partial class App : Application
{
    private ExplorerWatcher?                        _watcher;
    private readonly Dictionary<IntPtr, OverlayBar> _bars = [];
    private AppSettings                             _settings = new();
    private System.Windows.Forms.NotifyIcon?        _trayIcon;
    private System.Windows.Forms.ToolStripMenuItem? _autoStartItem;
    private SettingsWindow?                          _settingsWindow;

    // フォルダビュー拡張（Shift+ホイール横スクロール / フルネームツールチップ）
    private ExplorerViewEnhancer? _viewEnhancer;
    // ファイルプレビュー（画像/動画/音声/テキスト）
    private PreviewHoverService?  _previewService;
    // サブフォルダメニュー
    private SubFolderMenuService? _subFolderMenuService;
    // Explorer異常終了時のタブ復元
    private TabRecovery?     _recovery;
    private DispatcherTimer? _windowCheckTimer;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        CrashLogger.Install(this);
        SessionEnding += (_, _) => _sessionEnding = true;

        _settings = SettingsStore.Load();
        SettingsTheme.Current = _settings;
        _recovery = new TabRecovery(_settings, SaveSettings,
            msg => _trayIcon?.ShowBalloonTip(4000, "QTBarExtension", msg, System.Windows.Forms.ToolTipIcon.Info));
        SetupTrayIcon();

        _watcher = new ExplorerWatcher();
        _watcher.WindowAppeared += info => Dispatcher.InvokeAsync(() => EnsureBar(info));
        _watcher.WindowMoved    += info => Dispatcher.InvokeAsync(() => OnMoved(info));
        _watcher.WindowClosed   += hwnd => Dispatcher.InvokeAsync(() => OnClosed(hwnd));
        _watcher.WindowHidden   += hwnd => Dispatcher.InvokeAsync(() => OnHidden(hwnd));
        _watcher.WindowFocused  += info => Dispatcher.InvokeAsync(() =>
        {
            if (_bars.TryGetValue(info.MainHwnd, out var bar))
                bar.PositionToExplorer();
        });

        foreach (var (_, info) in _watcher.Windows)
            Dispatcher.InvokeAsync(() => EnsureBar(info));

        // Explorerが落ちると破棄イベントが届かないことがあるため、定期的にも確認する
        _windowCheckTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _windowCheckTimer.Tick += (_, _) =>
        {
            foreach (var hwnd in new List<IntPtr>(_bars.Keys))
            {
                if (NativeMethods.IsWindow(hwnd)) continue;
                _watcher?.Forget(hwnd);
                OnClosed(hwnd);
            }
        };
        _windowCheckTimer.Start();

        // フォルダビュー拡張機能の開始
        _viewEnhancer = new ExplorerViewEnhancer(_settings);
        _viewEnhancer.Start();

        // プレビュー機能の開始
        _previewService = new PreviewHoverService(_settings);
        _previewService.Start();

        // サブフォルダメニュー機能の開始
        _subFolderMenuService = new SubFolderMenuService(_settings, _previewService.Provider);
        _subFolderMenuService.Start();
    }

    private void EnsureBar(ExplorerWindowInfo info)
    {
        if (_bars.TryGetValue(info.MainHwnd, out var existing))
        {
            // 最小化からの復帰など: バー(タブ状態)は破棄せず、隠れていれば再表示するだけ
            if (info.IsVisible && existing.Visibility != Visibility.Visible)
                existing.RefreshTabBarVisibility();
            return;
        }
        if (!NativeMethods.IsWindow(info.MainHwnd)) return;
        _recovery?.Track(info.MainHwnd);
        var bar = new OverlayBar(info, _settings, SaveSettings, _ => { });
        _bars[info.MainHwnd] = bar;
        if (_subFolderMenuService != null)
            bar.SetSubFolderMenuService(_subFolderMenuService);
        bar.Show();
        bar.RefreshTabBarVisibility();
    }

    private void OnMoved(ExplorerWindowInfo info)
    {
        if (!_bars.TryGetValue(info.MainHwnd, out var bar)) return;
        if (info.IsVisible)
        {
            bar.ShowBar();
            bar.RepushShellView();
        }
        else
        {
            bar.HideBar();
        }
    }

    // 最小化など: タブ状態を保持したままバーだけ隠す（Closeすると復帰時にタブが1つに戻る）
    private void OnHidden(IntPtr hwnd)
    {
        if (_bars.TryGetValue(hwnd, out var bar)) bar.HideBar();
    }

    private bool _sessionEnding;

    private void OnClosed(IntPtr hwnd)
    {
        if (!_bars.TryGetValue(hwnd, out var bar)) return;
        _bars.Remove(hwnd);
        // ログオフ/シャットダウン時はタブ状態を残す。それ以外は「閉じた」か「異常終了」かを判定する
        if (!_sessionEnding) _ = _recovery?.OnWindowGoneAsync(hwnd);
        // Explorerごと破棄されたバーは Close が失敗することがある
        try { bar.Close(); }
        catch (Exception ex) { CrashLogger.Write("OverlayBar.Close", ex); }
    }

    private void SaveSettings() => SettingsStore.Save(_settings);

    /// <summary>
    /// 設定ウィンドウを表示する。既に開いている場合は新規生成せず、
    /// 既存のウィンドウを前面に出してアクティブ化するだけにする（二重起動防止）。
    /// </summary>
    /// <summary>タブバーのメニューから設定を開く。</summary>
    public static void OpenSettings(bool groups = false)
    {
        // メニューが閉じてから開く（閉じる処理でExplorerが前面に戻るため）
        if (Current is App app)
            app.Dispatcher.BeginInvoke(() =>
            {
                app.ShowSettingsWindow();
                if (groups) app._settingsWindow?.SelectGroupsTab();
            }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    /// <summary>直近に使ったExplorerのタブとして開く。タブバーがなければ新しいウィンドウで開く。</summary>
    public static void OpenInTab(string path)
    {
        if (Current is not App app) return;
        var windows = ExplorerLauncher.CabinetsInZOrder()
            .Where(h => app._settings.ShowTabBar && app._bars.ContainsKey(h))
            .ToList();
        if (windows.Count == 0)
        {
            ExplorerLauncher.OpenFolderInFront(path);
            return;
        }
        // 最小化されていないウィンドウを優先する
        int i = windows.FindIndex(h => !QTBarExtension.Core.NativeMethods.IsIconic(h));
        var hwnd = windows[Math.Max(i, 0)];
        ExplorerLauncher.ForceForeground(hwnd);
        app._bars[hwnd].AddTab(path);
    }

    private void ShowSettingsWindow()
    {
        if (_settingsWindow != null)
        {
            if (_settingsWindow.WindowState == WindowState.Minimized)
                _settingsWindow.WindowState = WindowState.Normal;
            BringToFront(_settingsWindow);
            return;
        }

        TrackSettingsWindow(new SettingsWindow(_settings, SaveSettings,
            () => { foreach (var b in _bars.Values) { b.RebuildTabStrip(); } },
            _previewService?.Provider));
    }

    /// <summary>
    /// 設定ウィンドウのインスタンスを追跡対象として登録する。
    /// Reload()による内部的な作り直し（Reopenedイベント）にも追従する。
    /// </summary>
    private void TrackSettingsWindow(SettingsWindow win)
    {
        _settingsWindow = win;
        win.Closed   += (_, _) => { if (_settingsWindow == win) _settingsWindow = null; };
        win.Reopened += next => TrackSettingsWindow(next);
        win.Show();
        BringToFront(win);
    }

    /// <summary>ウィンドウを最前面に出してアクティブ化する（Explorerの背面に隠れないように）。</summary>
    internal static void BringToFront(Window win)
    {
        // 一瞬Topmostにして全ウィンドウの前へ出し、その後解除する
        win.Topmost = true;
        win.Activate();
        // Explorerが前面のままだとActivateだけでは切り替わらないことがある
        SetForegroundWindow(new System.Windows.Interop.WindowInteropHelper(win).Handle);
        win.Topmost = false;
        win.Focus();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private void SetupTrayIcon()
    {
        _trayIcon = new System.Windows.Forms.NotifyIcon
        {
            Text    = "QTBarExtension",
            Visible = true,
            Icon    = LoadAppIcon(),
        };
        var menu = new System.Windows.Forms.ContextMenuStrip();

        var settingsItem = new System.Windows.Forms.ToolStripMenuItem("設定");
        settingsItem.Click += (_, _) => Dispatcher.InvokeAsync(ShowSettingsWindow);

        var shortcutItem = new System.Windows.Forms.ToolStripMenuItem("デスクトップにショートカットを作成");
        shortcutItem.Click += (_, _) => CreateDesktopShortcut();

        _autoStartItem = new System.Windows.Forms.ToolStripMenuItem("Windows起動時に自動実行")
        {
            CheckOnClick = true,
            Checked      = StartupRegistration.IsEnabled(),
        };
        _autoStartItem.Click += (_, _) =>
        {
            try
            {
                if (_autoStartItem.Checked)
                    StartupRegistration.Enable();
                else
                    StartupRegistration.Disable();
            }
            catch (Exception ex)
            {
                _autoStartItem.Checked = StartupRegistration.IsEnabled();
                System.Windows.Forms.MessageBox.Show(
                    $"自動実行設定の変更に失敗しました。\n{ex.Message}",
                    "QTBarExtension",
                    System.Windows.Forms.MessageBoxButtons.OK,
                    System.Windows.Forms.MessageBoxIcon.Warning);
            }
        };

        var restoreMenu = new System.Windows.Forms.ToolStripMenuItem("閉じた/消えたタブを復元");
        restoreMenu.DropDownItems.Add("（なし）"); // サブメニューの矢印を出すための仮項目
        restoreMenu.DropDownOpening += (_, _) =>
        {
            restoreMenu.DropDownItems.Clear();
            foreach (var w in _settings.ClosedWindows)
            {
                var entry = w;
                var item  = new System.Windows.Forms.ToolStripMenuItem(TabRecovery.Describe(entry));
                item.Click += (_, _) => Dispatcher.InvokeAsync(() => _recovery?.Restore(entry));
                restoreMenu.DropDownItems.Add(item);
            }
            if (restoreMenu.DropDownItems.Count == 0)
                restoreMenu.DropDownItems.Add(new System.Windows.Forms.ToolStripMenuItem("（なし）") { Enabled = false });
        };

        var autoRestoreItem = new System.Windows.Forms.ToolStripMenuItem("Explorer異常終了時にタブを自動復元")
        {
            CheckOnClick = true,
            Checked      = _settings.AutoRestoreAfterCrash,
        };
        autoRestoreItem.Click += (_, _) =>
        {
            _settings.AutoRestoreAfterCrash = autoRestoreItem.Checked;
            SaveSettings();
        };

        var exitItem = new System.Windows.Forms.ToolStripMenuItem("終了");
        exitItem.Click += (_, _) => Dispatcher.InvokeAsync(Shutdown);

        menu.Items.Add(settingsItem);
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add(restoreMenu);
        menu.Items.Add(autoRestoreItem);
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add(shortcutItem);
        menu.Items.Add(_autoStartItem);
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add(exitItem);
        _trayIcon.ContextMenuStrip  = menu;
        _trayIcon.DoubleClick += (_, _) => Dispatcher.InvokeAsync(ShowSettingsWindow);
    }

    /// <summary>
    /// 設定ウィンドウ（一般タブ）の「Windowsスタートアップ時に自動起動」チェックボックスから
    /// 呼び出され、トレイ右クリックメニュー側の「Windows起動時に自動実行」のチェック状態を
    /// 現在のレジストリ実態（StartupRegistration.IsEnabled）に同期させる。
    /// 設定側→トレイ側の一方向だが、トレイ側→設定側は設定ウィンドウを開き直す際に
    /// IsEnabled()を再読込することで自然に反映される。
    /// </summary>
    public static void SyncAutoStartMenuState()
    {
        if (Current is App app && app._autoStartItem != null)
        {
            app._autoStartItem.Checked = StartupRegistration.IsEnabled();
        }
    }

    /// <summary>
    /// 設定ウィンドウ（一般タブ）の「タブバーを表示する」チェックボックスから呼び出され、
    /// 現在存在する全Explorerウィンドウのタブバーに対して表示/非表示を即座に反映する。
    /// AppSettings.ShowTabBarは呼び出し側で既に更新済みである前提。
    /// </summary>
    public static void ApplyTabBarVisibility()
    {
        if (Current is App app)
        {
            foreach (var bar in app._bars.Values)
                bar.RefreshTabBarVisibility();
        }
    }

    /// <summary>
    /// アプリ/トレイアイコンを読み込む。
    /// 1) exe隣の icon/QTBarExtension.ico
    /// 2) アセンブリ埋め込みリソース
    /// 3) 実行ファイル自身のアイコン（ApplicationIconで埋め込み済み）
    /// 4) 最終フォールバックとしてシステムアイコン
    /// </summary>
    private static System.Drawing.Icon LoadAppIcon()
    {
        try
        {
            // Environment.ProcessPath は PublishSingleFile 時でも .exe 本体のパスを返す
            string? exeDir = Path.GetDirectoryName(
                Environment.ProcessPath ?? System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName ?? "");
            if (exeDir != null)
            {
                string iconPath = Path.Combine(exeDir, "icon", "QTBarExtension.ico");
                if (File.Exists(iconPath))
                    return new System.Drawing.Icon(iconPath);
            }
        }
        catch { }

        try
        {
            var uri = new Uri("pack://application:,,,/QTBarExtension;component/icon/QTBarExtension.ico",
                               UriKind.Absolute);
            var streamInfo = System.Windows.Application.GetResourceStream(uri);
            if (streamInfo != null)
                return new System.Drawing.Icon(streamInfo.Stream);
        }
        catch { }

        try
        {
            string? exePath = Environment.ProcessPath ?? System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName;
            if (exePath != null)
            {
                var extracted = System.Drawing.Icon.ExtractAssociatedIcon(exePath);
                if (extracted != null)
                    return extracted;
            }
        }
        catch { }

        return System.Drawing.SystemIcons.Application;
    }

    private void CreateDesktopShortcut()
    {
        try
        {
            string? exePath = Environment.ProcessPath ?? System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName;
            if (exePath == null) return;

            string desktop      = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string shortcutPath = Path.Combine(desktop, "QTBarExtension.lnk");

            ShortcutHelper.CreateShortcut(
                shortcutPath: shortcutPath,
                targetPath:   exePath,
                workingDir:   Path.GetDirectoryName(exePath) ?? "",
                iconPath:     Path.Combine(Path.GetDirectoryName(exePath) ?? "", "icon", "QTBarExtension.ico"),
                description:  "QTBarExtension - Explorerタブ拡張");

            _trayIcon?.ShowBalloonTip(3000, "QTBarExtension",
                "デスクトップにショートカットを作成しました。",
                System.Windows.Forms.ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            System.Windows.Forms.MessageBox.Show(
                $"ショートカットの作成に失敗しました。\n{ex.Message}",
                "QTBarExtension",
                System.Windows.Forms.MessageBoxButtons.OK,
                System.Windows.Forms.MessageBoxIcon.Warning);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _windowCheckTimer?.Stop();
        _subFolderMenuService?.Dispose();
        _previewService?.Dispose();
        _viewEnhancer?.Dispose();
        _trayIcon?.Dispose();
        _watcher?.Dispose();
        SaveSettings();
        base.OnExit(e);
    }
}
