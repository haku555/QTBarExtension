using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;

namespace QTBarExtension.UI;

/// <summary>
/// ライト/ダーク対応のContextMenuを生成する。
/// 標準テンプレートは配色を変えられないため、ContextMenu / MenuItem / Separator の
/// ControlTemplate を差し替える。サブメニュー（入れ子のMenuItem）にも対応。
/// </summary>
internal static class MenuTheme
{
    private const string Ns =
        "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
        "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"";

    public static ContextMenu Create(bool dark)
    {
        string bg     = dark ? "#2B2B2B" : "#F9F9F9";
        string border = dark ? "#454545" : "#C8C8C8";
        string fg     = dark ? "#F0F0F0" : "#0A0A0A";
        string muted  = dark ? "#7A7A7A" : "#A0A0A0";
        string hover  = dark ? "#404040" : "#E3E3E3";
        string sep    = dark ? "#4A4A4A" : "#D0D0D0";

        string Fill(string s) => s
            .Replace("@BG", bg).Replace("@BORDER", border).Replace("@FG", fg)
            .Replace("@MUTED", muted).Replace("@HOVER", hover).Replace("@SEP", sep);

        var menuStyle = (Style)XamlReader.Parse(Fill($@"
<Style {Ns} TargetType=""ContextMenu"">
  <Setter Property=""Foreground"" Value=""@FG""/>
  <Setter Property=""HasDropShadow"" Value=""True""/>
  <Setter Property=""Template"">
    <Setter.Value>
      <ControlTemplate TargetType=""ContextMenu"">
        <Border Background=""@BG"" BorderBrush=""@BORDER"" BorderThickness=""1"" Padding=""2"">
          <ItemsPresenter KeyboardNavigation.DirectionalNavigation=""Cycle""/>
        </Border>
      </ControlTemplate>
    </Setter.Value>
  </Setter>
</Style>"));

        var itemStyle = (Style)XamlReader.Parse(Fill($@"
<Style {Ns} TargetType=""MenuItem"">
  <Setter Property=""Foreground"" Value=""@FG""/>
  <Setter Property=""Template"">
    <Setter.Value>
      <ControlTemplate TargetType=""MenuItem"">
        <Border x:Name=""Bd"" Background=""Transparent"" Padding=""6,5,6,5"">
          <Grid>
            <Grid.ColumnDefinitions>
              <ColumnDefinition Width=""22""/>
              <ColumnDefinition Width=""*""/>
              <ColumnDefinition Width=""18""/>
            </Grid.ColumnDefinitions>
            <ContentPresenter ContentSource=""Icon"" VerticalAlignment=""Center"" HorizontalAlignment=""Left""/>
            <ContentPresenter Grid.Column=""1"" ContentSource=""Header"" RecognizesAccessKey=""True""
                              VerticalAlignment=""Center"" Margin=""2,0,12,0""/>
            <Path x:Name=""Arrow"" Grid.Column=""2"" Visibility=""Collapsed"" Data=""M 0 0 L 4 4 L 0 8 Z""
                  Fill=""{{TemplateBinding Foreground}}"" VerticalAlignment=""Center"" HorizontalAlignment=""Right""/>
            <Popup x:Name=""PART_Popup"" Placement=""Right"" HorizontalOffset=""-2"" VerticalOffset=""-3""
                   IsOpen=""{{TemplateBinding IsSubmenuOpen}}"" AllowsTransparency=""True"" Focusable=""False""
                   PopupAnimation=""None"">
              <Border Background=""@BG"" BorderBrush=""@BORDER"" BorderThickness=""1"" Padding=""2"">
                <ItemsPresenter KeyboardNavigation.DirectionalNavigation=""Cycle""/>
              </Border>
            </Popup>
          </Grid>
        </Border>
        <ControlTemplate.Triggers>
          <Trigger Property=""Role"" Value=""SubmenuHeader"">
            <Setter TargetName=""Arrow"" Property=""Visibility"" Value=""Visible""/>
          </Trigger>
          <Trigger Property=""IsHighlighted"" Value=""True"">
            <Setter TargetName=""Bd"" Property=""Background"" Value=""@HOVER""/>
          </Trigger>
          <Trigger Property=""IsEnabled"" Value=""False"">
            <Setter Property=""Foreground"" Value=""@MUTED""/>
          </Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value>
  </Setter>
</Style>"));

        var sepStyle = (Style)XamlReader.Parse(Fill($@"
<Style {Ns} TargetType=""Separator"">
  <Setter Property=""Template"">
    <Setter.Value>
      <ControlTemplate TargetType=""Separator"">
        <Border Height=""1"" Margin=""6,3,6,3"" Background=""@SEP""/>
      </ControlTemplate>
    </Setter.Value>
  </Setter>
</Style>"));

        var menu = new ContextMenu { Style = menuStyle };
        menu.Resources[typeof(MenuItem)]            = itemStyle;
        menu.Resources[typeof(Separator)]           = sepStyle;
        menu.Resources[MenuItem.SeparatorStyleKey]  = sepStyle;
        return menu;
    }
}
