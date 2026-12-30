using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using QTBarExtension.Models;
using QTBarExtension.Services;

namespace QTBarExtension.UI;

/// <summary>「タブグループ」ページ。左でグループを選び、右で名前・色・フォルダを編集する（変更は即保存）。</summary>
public partial class SettingsWindow
{
    private ListBox    _groupList   = null!;
    private Grid       _groupDetail = null!;
    private TabItem    _groupsTab   = null!;

    /// <summary>「タブグループ」ページを表示する（タブバーのメニューから呼ばれる）。</summary>
    public void SelectGroupsTab() => _groupsTab.IsSelected = true;

    private TabItem MakeGroupsTab()
    {
        var root = new Grid { Margin = new Thickness(8) };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
        root.ColumnDefinitions.Add(new ColumnDefinition());

        // 左: グループ一覧
        var left = new DockPanel { Margin = new Thickness(0, 0, 10, 0) };
        var add = GroupButton("＋ 新しいグループ", () =>
        {
            var dlg = new GroupEditDialog(null) { Owner = this };
            if (dlg.ShowDialog() != true || dlg.Result == null) return;
            _settings.TabGroups.Add(dlg.Result);
            SaveGroups(dlg.Result);
        });
        add.Margin = new Thickness(0, 0, 0, 6);
        DockPanel.SetDock(add, Dock.Top);
        left.Children.Add(add);

        var order = new UniformRow(
            GroupButton("▲ 上へ", () => MoveGroup(-1)),
            GroupButton("▼ 下へ", () => MoveGroup(+1)));
        DockPanel.SetDock(order.Panel, Dock.Bottom);
        left.Children.Add(order.Panel);

        _groupList = new ListBox();
        ScrollViewer.SetHorizontalScrollBarVisibility(_groupList, ScrollBarVisibility.Disabled);
        _groupList.SelectionChanged += (_, e) =>
        {
            if (e.OriginalSource == _groupList) ShowGroupDetail();
        };
        EnableGroupDrag();
        left.Children.Add(_groupList);
        root.Children.Add(left);

        // 右: 選択中グループの編集
        _groupDetail = new Grid();
        Grid.SetColumn(_groupDetail, 1);
        root.Children.Add(_groupDetail);

        FillGroupList(_settings.TabGroups.FirstOrDefault());
        return _groupsTab = new TabItem { Header = "タブグループ", Content = root };
    }

    private const string GroupDragFormat = "QTBarExtension.TabGroup";
    private TabGroup? _pressedGroup;
    private Point     _pressedPoint;

    /// <summary>グループ一覧をドラッグ＆ドロップで並べ替える。挿入位置は線で示す。</summary>
    private void EnableGroupDrag()
    {
        _groupList.AllowDrop = true;

        _groupList.PreviewMouseLeftButtonDown += (_, e) =>
        {
            _pressedGroup = ItemAt(e.OriginalSource)?.Tag as TabGroup;
            _pressedPoint = e.GetPosition(_groupList);
        };
        _groupList.PreviewMouseLeftButtonUp += (_, _) => _pressedGroup = null;

        _groupList.PreviewMouseMove += (_, e) =>
        {
            if (_pressedGroup is not { } g || e.LeftButton != MouseButtonState.Pressed) return;
            var d = e.GetPosition(_groupList) - _pressedPoint;
            if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            _pressedGroup = null;
            DragDrop.DoDragDrop(_groupList, new DataObject(GroupDragFormat, g), DragDropEffects.Move);
            ClearInsertLine();
        };

        _groupList.DragOver += (_, e) =>
        {
            e.Handled = true;
            if (!e.Data.GetDataPresent(GroupDragFormat)) { e.Effects = DragDropEffects.None; return; }
            e.Effects = DragDropEffects.Move;
            ShowInsertLine(InsertIndex(e));
        };
        _groupList.DragLeave += (_, _) => ClearInsertLine();

        _groupList.Drop += (_, e) =>
        {
            e.Handled = true;
            ClearInsertLine();
            if (e.Data.GetData(GroupDragFormat) is not TabGroup g) return;
            int from = _settings.TabGroups.IndexOf(g), to = InsertIndex(e);
            if (from < 0) return;
            if (to > from) to--; // 自分を抜いた分だけ前にずれる
            if (to == from) return;
            _settings.TabGroups.RemoveAt(from);
            _settings.TabGroups.Insert(to, g);
            // ドロップ処理の終了後に一覧を作り直す
            Dispatcher.BeginInvoke(() => SaveGroups(g));
        };
    }

    private ListBoxItem? ItemAt(object source) =>
        source is DependencyObject d
            ? ItemsControl.ContainerFromElement(_groupList, d) as ListBoxItem : null;

    /// <summary>カーソル位置から挿入先（0～件数）を求める。</summary>
    private int InsertIndex(DragEventArgs e)
    {
        for (int i = 0; i < _groupList.Items.Count; i++)
        {
            var item = (ListBoxItem)_groupList.Items[i];
            if (e.GetPosition(item).Y < item.ActualHeight / 2) return i;
        }
        return _groupList.Items.Count;
    }

    private void ShowInsertLine(int index)
    {
        ClearInsertLine();
        int count = _groupList.Items.Count;
        if (count == 0) return;
        var item = (ListBoxItem)_groupList.Items[Math.Min(index, count - 1)];
        item.BorderBrush     = new SolidColorBrush(Color.FromRgb(0, 120, 212));
        item.BorderThickness = index < count ? new Thickness(0, 2, 0, 0) : new Thickness(0, 0, 0, 2);
    }

    private void ClearInsertLine()
    {
        foreach (ListBoxItem item in _groupList.Items)
        {
            item.ClearValue(Control.BorderBrushProperty);
            item.ClearValue(Control.BorderThicknessProperty);
        }
    }

    private TabGroup? SelectedGroup => (_groupList.SelectedItem as ListBoxItem)?.Tag as TabGroup;

    private void SaveGroups(TabGroup? select)
    {
        _save();
        _refresh();
        FillGroupList(select);
    }

    private void FillGroupList(TabGroup? select)
    {
        _groupList.Items.Clear();
        foreach (var g in _settings.TabGroups)
        {
            var item = new ListBoxItem { Tag = g, Padding = new Thickness(6, 5, 6, 5), Content = GroupRow(g) };
            _groupList.Items.Add(item);
            if (g == select) item.IsSelected = true;
        }
        ShowGroupDetail();
    }

    private static UIElement GroupRow(TabGroup g)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new Border
        {
            Width = 12, Height = 12, CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(GroupEditDialog.HexToColor(g.Color)),
            Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
        });
        row.Children.Add(new TextBlock
        {
            Text = g.Name, MaxWidth = 110, TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = g.Name,
        });
        row.Children.Add(new TextBlock { Text = $"  ({g.Tabs.Count})", Opacity = 0.6 });
        return row;
    }

    private void MoveGroup(int delta)
    {
        if (SelectedGroup is not { } g) return;
        if (MoveItem(_settings.TabGroups, g, delta)) SaveGroups(g);
    }

    private static bool MoveItem<T>(List<T> list, T item, int delta)
    {
        int from = list.IndexOf(item), to = from + delta;
        if (from < 0 || to < 0 || to >= list.Count) return false;
        list.RemoveAt(from);
        list.Insert(to, item);
        return true;
    }

    private void ShowGroupDetail()
    {
        _groupDetail.Children.Clear();
        if (SelectedGroup is not { } g)
        {
            _groupDetail.Children.Add(new TextBlock
            {
                Text = "グループがありません。\n「＋ 新しいグループ」で作成するか、\nタブバーの右クリックで今のタブを保存できます。",
                Margin = new Thickness(8), Opacity = 0.7, TextWrapping = TextWrapping.Wrap,
            });
            return;
        }

        var panel = new DockPanel();
        void AddTop(FrameworkElement el) { DockPanel.SetDock(el, Dock.Top); panel.Children.Add(el); }

        // 名前
        AddTop(Caption("グループ名"));
        var name = new TextBox { Text = g.Name, Padding = new Thickness(4, 3, 4, 3), Margin = new Thickness(0, 0, 0, 8) };
        void CommitName()
        {
            string n = name.Text.Trim();
            if (n.Length == 0 || n == g.Name) return;
            g.Name = n;
            _save(); _refresh();
            // 一覧の表示だけ差し替える（作り直すと入力中のフォーカスが失われる）
            foreach (ListBoxItem item in _groupList.Items)
                if (item.Tag == g) item.Content = GroupRow(g);
        }
        name.TextChanged += (_, _) => CommitName();
        AddTop(name);

        // 色
        AddTop(Caption("色"));
        var colors = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        foreach (var (label, hex) in GroupEditDialog.Colors)
        {
            bool current = hex.Equals(g.Color, StringComparison.OrdinalIgnoreCase);
            var swatch = new Border
            {
                Width = 24, Height = 24, CornerRadius = new CornerRadius(12),
                Margin = new Thickness(0, 0, 6, 4), Cursor = Cursors.Hand,
                Background = new SolidColorBrush(GroupEditDialog.HexToColor(hex)),
                ToolTip = label.Split(' ')[1],
                Child = new TextBlock
                {
                    Text = current ? "✓" : "", Foreground = Brushes.White, FontWeight = FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
            };
            swatch.MouseLeftButtonUp += (_, _) => { g.Color = hex; SaveGroups(g); };
            colors.Children.Add(swatch);
        }
        AddTop(colors);

        AddTop(Caption("フォルダ（上から順にタブになります。ここへドラッグ＆ドロップでも追加できます）"));

        // 下部の操作
        var actions = new UniformRow(
            GroupButton("グループを複製", () =>
            {
                var copy = new TabGroup
                {
                    Name = g.Name + " のコピー", Color = g.Color,
                    Tabs = g.Tabs.Select(t => new TabEntry { Path = t.Path, Label = t.Label, Locked = t.Locked }).ToList(),
                };
                _settings.TabGroups.Insert(_settings.TabGroups.IndexOf(g) + 1, copy);
                SaveGroups(copy);
            }),
            GroupButton("グループを削除", () =>
            {
                if (MessageBox.Show(this, $"グループ「{g.Name}」を削除しますか？", "確認",
                        MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
                _settings.TabGroups.Remove(g);
                SaveGroups(_settings.TabGroups.FirstOrDefault());
            }));
        ((Button)actions.Panel.Children[1]).SetResourceReference(Control.ForegroundProperty, "DangerBrush");
        DockPanel.SetDock(actions.Panel, Dock.Bottom);
        panel.Children.Add(actions.Panel);

        var addFolder = GroupButton("＋ フォルダを追加...", () =>
        {
            using var dlg = new System.Windows.Forms.FolderBrowserDialog();
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                AddFolders(g, [dlg.SelectedPath]);
        });
        addFolder.Margin = new Thickness(0, 6, 0, 0);
        DockPanel.SetDock(addFolder, Dock.Bottom);
        panel.Children.Add(addFolder);

        // フォルダ一覧
        var rows = new StackPanel();
        foreach (var entry in g.Tabs) rows.Children.Add(FolderRow(g, entry));
        if (g.Tabs.Count == 0)
            rows.Children.Add(new TextBlock { Text = "フォルダがありません", Margin = new Thickness(8), Opacity = 0.6 });

        var drop = new Border
        {
            BorderThickness = new Thickness(1), Background = Brushes.Transparent,
            BorderBrush = new SolidColorBrush(Color.FromArgb(120, 128, 128, 128)),
            CornerRadius = new CornerRadius(3), AllowDrop = true,
            Child = new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
        };
        drop.DragOver += (_, e) =>
        {
            e.Effects = !ShellDragData.HasData(e.Data) ? DragDropEffects.None
                : e.AllowedEffects.HasFlag(DragDropEffects.Copy) ? DragDropEffects.Copy
                : e.AllowedEffects & DragDropEffects.Link;
            e.Handled = true;
        };
        drop.Drop += (_, e) =>
        {
            e.Handled = true;
            var folders = ShellDragData.GetFolders(e.Data);
            // ドロップ処理の終了後に画面を作り直す
            Dispatcher.BeginInvoke(() => AddFolders(g, folders));
        };
        panel.Children.Add(drop);

        _groupDetail.Children.Add(panel);
    }

    private UIElement FolderRow(TabGroup g, TabEntry entry)
    {
        var row = new DockPanel { Margin = new Thickness(6, 3, 4, 3) };

        Button Small(string text, string tip, Action click)
        {
            var b = GroupButton(text, click);
            b.Width = 26; b.Height = 24; b.Padding = new Thickness(0);
            b.Margin = new Thickness(3, 0, 0, 0); b.ToolTip = tip;
            DockPanel.SetDock(b, Dock.Right);
            row.Children.Add(b);
            return b;
        }
        Small("×", "グループから外す", () => { g.Tabs.Remove(entry); SaveGroups(g); });
        Small("▼", "下へ", () => { if (MoveItem(g.Tabs, entry, +1)) SaveGroups(g); });
        Small("▲", "上へ", () => { if (MoveItem(g.Tabs, entry, -1)) SaveGroups(g); });

        var text = new StackPanel { ToolTip = ShellHelper.UrlToLocalPath(entry.Path) };
        text.Children.Add(new TextBlock
        {
            Text = "📁 " + (entry.Label.Length > 0 ? entry.Label : ShellHelper.GetDisplayName(entry.Path)),
            FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis,
        });
        if (!ShellHelper.IsVirtual(entry.Path))
            text.Children.Add(new TextBlock
            {
                Text = ShellHelper.UrlToLocalPath(entry.Path), FontSize = 10, Opacity = 0.6,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        row.Children.Add(text);
        return row;
    }

    private void AddFolders(TabGroup g, IEnumerable<string> folders)
    {
        foreach (var f in folders)
        {
            bool exists = g.Tabs.Any(t => ShellHelper.UrlToLocalPath(t.Path)
                .Equals(f, StringComparison.OrdinalIgnoreCase));
            if (!exists) g.Tabs.Add(new TabEntry { Path = f });
        }
        SaveGroups(g);
    }

    private static TextBlock Caption(string text) => new()
    {
        Text = text, FontSize = 11, Opacity = 0.7,
        Margin = new Thickness(0, 0, 0, 3), TextWrapping = TextWrapping.Wrap,
    };

    private static Button GroupButton(string text, Action click)
    {
        var b = new Button { Content = text, Padding = new Thickness(8, 4, 8, 4) };
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>ボタン2つを等幅で横に並べる。</summary>
    private sealed class UniformRow
    {
        public System.Windows.Controls.Primitives.UniformGrid Panel { get; } =
            new() { Rows = 1, Margin = new Thickness(0, 6, 0, 0) };

        public UniformRow(Button first, Button second)
        {
            first.Margin  = new Thickness(0, 0, 3, 0);
            second.Margin = new Thickness(3, 0, 0, 0);
            Panel.Children.Add(first);
            Panel.Children.Add(second);
        }
    }
}
