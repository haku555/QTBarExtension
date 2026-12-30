using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using QTBarExtension.Models;
using QTBarExtension.Services;

namespace QTBarExtension.UI;

/// <summary>「履歴」ページ。日付ごとに表示し、クリックでタブとして開く。</summary>
public partial class SettingsWindow
{
    private TabItem MakeHistoryTab()
    {
        var root = new DockPanel { Margin = new Thickness(8) };

        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var clear = GroupButton("すべてクリア", () => { });
        clear.Margin = new Thickness(6, 0, 0, 0);
        DockPanel.SetDock(clear, Dock.Right);
        top.Children.Add(clear);
        var search = new TextBox { Padding = new Thickness(4, 3, 4, 3), ToolTip = "名前やパスで絞り込み" };
        top.Children.Add(search);
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);

        var hint = Caption("");
        DockPanel.SetDock(hint, Dock.Top);
        root.Children.Add(hint);

        var list = new ListBox { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        root.Children.Add(list);

        void Fill()
        {
            list.Items.Clear();
            string q = search.Text.Trim();
            var hits = _settings.History
                .Where(h => q.Length == 0
                    || ShellHelper.UrlToLocalPath(h.Path).Contains(q, StringComparison.OrdinalIgnoreCase))
                .ToList();

            hint.Text = hits.Count == 0
                ? (_settings.History.Count == 0 ? "履歴はありません" : "一致する履歴はありません")
                : $"{hits.Count}件　クリックでタブに開きます（右クリックでその他の操作）";

            foreach (var day in hits.GroupBy(h => h.VisitedAt.Date))
            {
                string title = day.Key == DateTime.Today ? "今日"
                    : day.Key == DateTime.Today.AddDays(-1) ? "昨日"
                    : day.Key.ToString("yyyy/MM/dd (ddd)");
                list.Items.Add(new ListBoxItem
                {
                    Content = new TextBlock { Text = title, FontWeight = FontWeights.Bold, FontSize = 11 },
                    Padding = new Thickness(6, 8, 6, 3), Focusable = false, IsHitTestVisible = false,
                });
                foreach (var h in day) list.Items.Add(HistoryRow(h, Fill));
            }
        }

        search.TextChanged += (_, _) => Fill();
        clear.Click += (_, _) =>
        {
            if (MessageBox.Show(this, "履歴をすべて削除しますか？", "確認",
                    MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            _settings.History.Clear();
            _save();
            Fill();
        };
        root.Loaded += (_, _) => Fill(); // ページを表示するたびに最新にする

        return new TabItem { Header = "履歴", Content = root };
    }

    private ListBoxItem HistoryRow(HistoryItem h, Action refill)
    {
        string path = ShellHelper.UrlToLocalPath(h.Path);
        var row = new DockPanel();

        var remove = GroupButton("×", () => { _settings.History.Remove(h); _save(); refill(); });
        remove.Width = 24; remove.Height = 22; remove.Padding = new Thickness(0);
        remove.ToolTip = "この履歴を削除";
        remove.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(remove, Dock.Right);
        row.Children.Add(remove);

        var time = new TextBlock
        {
            Text = h.VisitedAt.ToString("HH:mm"), FontSize = 11, Opacity = 0.6,
            Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        DockPanel.SetDock(time, Dock.Right);
        row.Children.Add(time);

        var text = new StackPanel();
        text.Children.Add(new TextBlock
        {
            Text = "📁 " + ShellHelper.GetDisplayName(h.Path),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        text.Children.Add(new TextBlock
        {
            Text = path, FontSize = 10, Opacity = 0.6, TextTrimming = TextTrimming.CharacterEllipsis,
        });
        row.Children.Add(text);

        var item = new ListBoxItem
        {
            Content = row, Cursor = Cursors.Hand, ToolTip = path,
            Padding = new Thickness(8, 4, 4, 4),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        // ×ボタンのクリックはボタン側で処理済みになるため、ここには来ない
        item.MouseLeftButtonUp += (_, _) => OpenHistory(path, newWindow: false);
        item.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) OpenHistory(path, newWindow: false);
        };

        var menu = MenuTheme.Create(SettingsTheme.IsDark(_settings));
        void Add(string header, Action action)
        {
            var m = new MenuItem { Header = header };
            m.Click += (_, _) => action();
            menu.Items.Add(m);
        }
        Add("タブで開く",             () => OpenHistory(path, newWindow: false));
        Add("新しいウィンドウで開く", () => OpenHistory(path, newWindow: true));
        Add("パスをコピー",           () => { try { Clipboard.SetText(path); } catch { } });
        item.ContextMenu = menu;
        return item;
    }

    private void OpenHistory(string path, bool newWindow)
    {
        if (!ShellHelper.IsVirtual(path) && !Directory.Exists(path))
        {
            MessageBox.Show(this, $"フォルダが見つかりません。\n{path}", "QTBarExtension");
            return;
        }
        if (newWindow) ExplorerLauncher.OpenFolderInFront(path);
        else QTBarExtension.App.OpenInTab(path);
    }
}
