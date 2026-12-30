using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using QTBarExtension.Models;

namespace QTBarExtension.UI;

/// <summary>
/// 設定ダイアログ（とグループ編集ダイアログ）のライト/ダーク対応。
/// 標準テンプレートは配色を変えられないため、ダーク時だけ各コントロールのスタイルを差し替える。
/// ライト時はWPF標準の見た目のまま。
/// </summary>
internal static class SettingsTheme
{
    /// <summary>設定を持たないダイアログ用。App起動時に設定する。</summary>
    public static AppSettings? Current { get; set; }

    public static bool IsDark(AppSettings s) =>
        s.Theme == "dark" || (s.Theme == "system" && IsSystemDark());

    /// <summary>ウィンドウにテーマを適用する。表示中に呼び直すと切り替わる。</summary>
    public static void Apply(Window window, bool dark)
    {
        var res = (ResourceDictionary)XamlReader.Parse(dark ? DarkXaml() : LightXaml);
        window.Resources.MergedDictionaries.Clear();
        window.Resources.MergedDictionaries.Add(res);

        if (dark)
        {
            window.Background = Frozen("#202020");
            window.Foreground = Frozen("#F0F0F0");
        }
        else
        {
            window.ClearValue(Control.BackgroundProperty);
            window.ClearValue(Control.ForegroundProperty);
        }

        // タイトルバーもテーマに合わせる（HWND生成前なら生成後に適用）
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != IntPtr.Zero) SetTitleBar(hwnd, dark);
        else window.SourceInitialized += (_, _) => SetTitleBar(new WindowInteropHelper(window).Handle, dark);
    }

    private static void SetTitleBar(IntPtr hwnd, bool dark)
    {
        int value = dark ? 1 : 0;
        DwmSetWindowAttribute(hwnd, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref value, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private static SolidColorBrush Frozen(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    private static bool IsSystemDark()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int v) return v == 0;
        }
        catch { }
        return false;
    }

    private const string Open =
        "<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
        "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>";

    private const string LightXaml = Open +
        "<SolidColorBrush x:Key='MutedBrush' Color='#696969'/>" +
        "<SolidColorBrush x:Key='DangerBrush' Color='#8B0000'/>" +
        "</ResourceDictionary>";

    private static string DarkXaml() => Open + @"
<SolidColorBrush x:Key='MutedBrush' Color='#A0A0A0'/>
<SolidColorBrush x:Key='DangerBrush' Color='#FF7B7B'/>

<Style TargetType='Button'>
  <Setter Property='Foreground' Value='#F0F0F0'/>
  <Setter Property='Background' Value='#333333'/>
  <Setter Property='BorderBrush' Value='#555555'/>
  <Setter Property='BorderThickness' Value='1'/>
  <Setter Property='Padding' Value='4,2'/>
  <Setter Property='Template'><Setter.Value>
    <ControlTemplate TargetType='Button'>
      <Border x:Name='Bd' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
              BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='3' Padding='{TemplateBinding Padding}'>
        <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center' RecognizesAccessKey='True'/>
      </Border>
      <ControlTemplate.Triggers>
        <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Bd' Property='Background' Value='#444444'/></Trigger>
        <Trigger Property='IsPressed' Value='True'><Setter TargetName='Bd' Property='Background' Value='#505050'/></Trigger>
        <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Bd' Property='BorderBrush' Value='#4CA0E0'/></Trigger>
        <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.45'/></Trigger>
      </ControlTemplate.Triggers>
    </ControlTemplate>
  </Setter.Value></Setter>
</Style>

<Style TargetType='TextBox'>
  <Setter Property='Foreground' Value='#F0F0F0'/>
  <Setter Property='Background' Value='#2B2B2B'/>
  <Setter Property='BorderBrush' Value='#555555'/>
  <Setter Property='BorderThickness' Value='1'/>
  <Setter Property='CaretBrush' Value='#F0F0F0'/>
  <Setter Property='SelectionBrush' Value='#0078D4'/>
  <Setter Property='Template'><Setter.Value>
    <ControlTemplate TargetType='TextBox'>
      <Border x:Name='Bd' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
              BorderThickness='{TemplateBinding BorderThickness}' Padding='{TemplateBinding Padding}'>
        <ScrollViewer x:Name='PART_ContentHost' VerticalAlignment='{TemplateBinding VerticalContentAlignment}'/>
      </Border>
      <ControlTemplate.Triggers>
        <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Bd' Property='BorderBrush' Value='#4CA0E0'/></Trigger>
        <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.45'/></Trigger>
      </ControlTemplate.Triggers>
    </ControlTemplate>
  </Setter.Value></Setter>
</Style>

<Style TargetType='CheckBox'>
  <Setter Property='Foreground' Value='#F0F0F0'/>
  <Setter Property='Template'><Setter.Value>
    <ControlTemplate TargetType='CheckBox'>
      <Grid Background='Transparent'>
        <Grid.ColumnDefinitions><ColumnDefinition Width='Auto'/><ColumnDefinition Width='*'/></Grid.ColumnDefinitions>
        <Border x:Name='Box' Width='15' Height='15' Background='#2B2B2B' BorderBrush='#808080' BorderThickness='1'
                CornerRadius='2' VerticalAlignment='Center'>
          <Path x:Name='Mark' Data='M 2,6 L 5,9 L 11,3' Stroke='White' StrokeThickness='2' Visibility='Collapsed'/>
        </Border>
        <ContentPresenter Grid.Column='1' Margin='6,0,0,0' VerticalAlignment='Center' RecognizesAccessKey='True'/>
      </Grid>
      <ControlTemplate.Triggers>
        <Trigger Property='IsChecked' Value='True'>
          <Setter TargetName='Box' Property='Background' Value='#0078D4'/>
          <Setter TargetName='Box' Property='BorderBrush' Value='#0078D4'/>
          <Setter TargetName='Mark' Property='Visibility' Value='Visible'/>
        </Trigger>
        <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Box' Property='BorderBrush' Value='#4CA0E0'/></Trigger>
        <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.45'/></Trigger>
      </ControlTemplate.Triggers>
    </ControlTemplate>
  </Setter.Value></Setter>
</Style>

<Style TargetType='ComboBox'>
  <Setter Property='Foreground' Value='#F0F0F0'/>
  <Setter Property='Template'><Setter.Value>
    <ControlTemplate TargetType='ComboBox'>
      <Grid>
        <ToggleButton Focusable='False' ClickMode='Press'
                      IsChecked='{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}'>
          <ToggleButton.Template>
            <ControlTemplate TargetType='ToggleButton'>
              <Border x:Name='Bd' Background='#2B2B2B' BorderBrush='#555555' BorderThickness='1' CornerRadius='3'>
                <Path Data='M 0,0 L 4,4 L 8,0' Stroke='#C0C0C0' StrokeThickness='1.5'
                      HorizontalAlignment='Right' VerticalAlignment='Center' Margin='0,0,8,0'/>
              </Border>
              <ControlTemplate.Triggers>
                <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Bd' Property='Background' Value='#383838'/></Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
          </ToggleButton.Template>
        </ToggleButton>
        <ContentPresenter IsHitTestVisible='False' Margin='6,3,22,3' VerticalAlignment='Center'
                          Content='{TemplateBinding SelectionBoxItem}'
                          ContentTemplate='{TemplateBinding SelectionBoxItemTemplate}'/>
        <Popup x:Name='PART_Popup' Placement='Bottom' IsOpen='{TemplateBinding IsDropDownOpen}'
               AllowsTransparency='True' Focusable='False'>
          <Border Background='#2B2B2B' BorderBrush='#555555' BorderThickness='1'
                  MinWidth='{Binding ActualWidth, RelativeSource={RelativeSource TemplatedParent}}'
                  MaxHeight='{TemplateBinding MaxDropDownHeight}'>
            <ScrollViewer VerticalScrollBarVisibility='Auto'>
              <ItemsPresenter KeyboardNavigation.DirectionalNavigation='Contained'/>
            </ScrollViewer>
          </Border>
        </Popup>
      </Grid>
    </ControlTemplate>
  </Setter.Value></Setter>
</Style>

<Style TargetType='ComboBoxItem'>
  <Setter Property='Foreground' Value='#F0F0F0'/>
  <Setter Property='Template'><Setter.Value>
    <ControlTemplate TargetType='ComboBoxItem'>
      <Border x:Name='Bd' Background='Transparent' Padding='6,3'><ContentPresenter/></Border>
      <ControlTemplate.Triggers>
        <Trigger Property='IsHighlighted' Value='True'><Setter TargetName='Bd' Property='Background' Value='#404040'/></Trigger>
      </ControlTemplate.Triggers>
    </ControlTemplate>
  </Setter.Value></Setter>
</Style>

<Style TargetType='TabControl'>
  <Setter Property='Background' Value='#202020'/>
  <Setter Property='BorderBrush' Value='#454545'/>
  <Setter Property='Foreground' Value='#F0F0F0'/>
</Style>

<Style TargetType='TabItem'>
  <Setter Property='Foreground' Value='#C0C0C0'/>
  <Setter Property='Template'><Setter.Value>
    <ControlTemplate TargetType='TabItem'>
      <Border x:Name='Bd' Background='#2B2B2B' BorderBrush='#454545' BorderThickness='1,1,1,0' Padding='10,4' Margin='0,0,1,1'>
        <ContentPresenter ContentSource='Header' HorizontalAlignment='Center'/>
      </Border>
      <ControlTemplate.Triggers>
        <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Bd' Property='Background' Value='#383838'/></Trigger>
        <Trigger Property='IsSelected' Value='True'>
          <Setter TargetName='Bd' Property='Background' Value='#454545'/>
          <Setter TargetName='Bd' Property='BorderBrush' Value='#0078D4'/>
          <Setter Property='Foreground' Value='#FFFFFF'/>
        </Trigger>
      </ControlTemplate.Triggers>
    </ControlTemplate>
  </Setter.Value></Setter>
</Style>

<Style TargetType='GroupBox'>
  <Setter Property='Foreground' Value='#F0F0F0'/>
  <Setter Property='Template'><Setter.Value>
    <ControlTemplate TargetType='GroupBox'>
      <Border BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='4'>
        <DockPanel>
          <ContentPresenter DockPanel.Dock='Top' ContentSource='Header' Margin='6,4,6,0'/>
          <ContentPresenter Margin='{TemplateBinding Padding}'/>
        </DockPanel>
      </Border>
    </ControlTemplate>
  </Setter.Value></Setter>
</Style>

<Style TargetType='ListBox'>
  <Setter Property='Foreground' Value='#F0F0F0'/>
  <Setter Property='Background' Value='#2B2B2B'/>
  <Setter Property='BorderBrush' Value='#555555'/>
  <Setter Property='BorderThickness' Value='1'/>
  <Setter Property='Template'><Setter.Value>
    <ControlTemplate TargetType='ListBox'>
      <Border Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
              BorderThickness='{TemplateBinding BorderThickness}'>
        <ScrollViewer HorizontalScrollBarVisibility='{TemplateBinding ScrollViewer.HorizontalScrollBarVisibility}'
                      VerticalScrollBarVisibility='Auto'>
          <ItemsPresenter/>
        </ScrollViewer>
      </Border>
    </ControlTemplate>
  </Setter.Value></Setter>
</Style>

<Style TargetType='ListBoxItem'>
  <Setter Property='Foreground' Value='#F0F0F0'/>
  <Setter Property='Template'><Setter.Value>
    <ControlTemplate TargetType='ListBoxItem'>
      <Border x:Name='Bd' Background='Transparent' Padding='{TemplateBinding Padding}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}'><ContentPresenter/></Border>
      <ControlTemplate.Triggers>
        <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Bd' Property='Background' Value='#404040'/></Trigger>
        <Trigger Property='IsSelected' Value='True'><Setter TargetName='Bd' Property='Background' Value='#0F5A94'/></Trigger>
      </ControlTemplate.Triggers>
    </ControlTemplate>
  </Setter.Value></Setter>
</Style>

<Style x:Key='DarkThumb' TargetType='Thumb'>
  <Setter Property='Template'><Setter.Value>
    <ControlTemplate TargetType='Thumb'><Border Background='#606060' CornerRadius='4' Margin='2'/></ControlTemplate>
  </Setter.Value></Setter>
</Style>

<Style TargetType='ScrollBar'>
  <Setter Property='Background' Value='#252525'/>
  <Setter Property='Width' Value='12'/>
  <Setter Property='MinWidth' Value='12'/>
  <Setter Property='Template'><Setter.Value>
    <ControlTemplate TargetType='ScrollBar'>
      <Border Background='{TemplateBinding Background}'>
        <Track x:Name='PART_Track' IsDirectionReversed='True'>
          <Track.Thumb><Thumb Style='{StaticResource DarkThumb}'/></Track.Thumb>
        </Track>
      </Border>
    </ControlTemplate>
  </Setter.Value></Setter>
  <Style.Triggers>
    <Trigger Property='Orientation' Value='Horizontal'>
      <Setter Property='Width' Value='Auto'/>
      <Setter Property='MinWidth' Value='0'/>
      <Setter Property='Height' Value='12'/>
      <Setter Property='Template'><Setter.Value>
        <ControlTemplate TargetType='ScrollBar'>
          <Border Background='{TemplateBinding Background}'>
            <Track x:Name='PART_Track'>
              <Track.Thumb><Thumb Style='{StaticResource DarkThumb}'/></Track.Thumb>
            </Track>
          </Border>
        </ControlTemplate>
      </Setter.Value></Setter>
    </Trigger>
  </Style.Triggers>
</Style>
</ResourceDictionary>";
}
