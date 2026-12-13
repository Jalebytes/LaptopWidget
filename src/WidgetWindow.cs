// The widget window: layout (XAML), Windows 11 Mica + light/dark theme, and the refresh logic.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using ShapePath = System.Windows.Shapes.Path;

namespace LaptopWidget
{
    public class WidgetWindow : Window
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static readonly Color Green = Color.FromRgb(0x2E, 0xCC, 0x71);
        static readonly Color Amber = Color.FromRgb(0xF3, 0x9C, 0x12);
        static readonly Color Red = Color.FromRgb(0xE7, 0x4C, 0x3C);
        const string Deg = "°C";

        readonly Sampler _sampler;
        readonly WeatherService _weather = new WeatherService();
        Settings _settings;
        readonly Dictionary<string, FrameworkElement> _ui = new Dictionary<string, FrameworkElement>();
        readonly DispatcherTimer _timer;
        bool _micaOk, _blink, _light;
        string _themeKey;
        int _tick;
        Brush _charge, _plugged, _discharge;
        SolidColorBrush _batLine, _loadLine, _diskLine, _ioLine;   // _ioLine: disk read (solid) and write (dashed)
        Color _fallback;
        Snapshot _last;
        Point? _hover;                      // mouse position over the plot, if any
        readonly string _testDir;
        readonly int _testSec;

        const string Xaml = @"
<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
        xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
        x:Name='Card' Padding='10,7,10,10' Background='{DynamicResource CardBg}'>
 <StackPanel>
  <!-- header: one slim line across the top - local time and date | outdoor weather (details in the tooltip) -->
  <DockPanel x:Name='Header' Margin='2,0,2,6'>
    <TextBlock x:Name='ClockText' Text='--:--' FontSize='15' FontWeight='SemiBold' DockPanel.Dock='Left' VerticalAlignment='Center'/>
    <TextBlock x:Name='DateText' Text='' FontSize='10' Opacity='0.65' DockPanel.Dock='Left' VerticalAlignment='Center' Margin='6,2,0,0'/>
    <StackPanel x:Name='WeatherBox' Orientation='Horizontal' HorizontalAlignment='Right' VerticalAlignment='Center'>
      <TextBlock x:Name='WeatherIcon' Text='' FontFamily='Segoe UI Symbol' FontSize='12' VerticalAlignment='Center' Margin='0,0,4,0'/>
      <TextBlock x:Name='OutTempText' Text='--' FontSize='13' FontWeight='SemiBold' VerticalAlignment='Center'/>
      <TextBlock x:Name='OutDetailText' Text='' FontSize='10' Opacity='0.65' VerticalAlignment='Center' Margin='6,1,0,0'/>
    </StackPanel>
  </DockPanel>
  <!-- cards flow top to bottom (vertical layout) or left to right (horizontal); when they'd run off the screen
       they wrap into a second column / row -->
  <WrapPanel x:Name='Flow' Orientation='Vertical' ItemWidth='248' Margin='0,0,-8,0'>

    <!-- CPU: median of all cores; click to show each core -->
    <Border x:Name='CpuRow' CornerRadius='8' Background='{DynamicResource PanelBg}' BorderBrush='{DynamicResource PanelLine}' BorderThickness='1'
            Padding='9,5' Margin='0,0,0,5' Cursor='Hand' ToolTip='Click to show / hide each core'>
      <StackPanel>
        <DockPanel>
          <Ellipse x:Name='CpuDot' Width='8' Height='8' Fill='#888888' VerticalAlignment='Center' DockPanel.Dock='Left' Margin='0,0,7,0'/>
          <TextBlock Text='CPU' FontSize='10' FontWeight='SemiBold' Opacity='0.75' VerticalAlignment='Center' DockPanel.Dock='Left'/>
          <TextBlock x:Name='CpuChevron' Text='&#9656;' FontSize='10' Opacity='0.55' VerticalAlignment='Center' DockPanel.Dock='Left' Margin='5,0,0,0'/>
          <Border x:Name='CpuPill' CornerRadius='7' Padding='7,1' Background='#888888' DockPanel.Dock='Right' VerticalAlignment='Center' Margin='8,0,0,0'>
            <TextBlock x:Name='CpuStatus' Text='WAIT' FontSize='9.5' FontWeight='Bold' Foreground='#101010'/>
          </Border>
          <TextBlock x:Name='CpuTempText' Text='--.- &#176;C' FontSize='17' FontWeight='SemiBold' HorizontalAlignment='Right' VerticalAlignment='Center'/>
        </DockPanel>
        <!-- collapsed: load and throttling; a warning line when an app keeps the CPU busy -->
        <DockPanel Margin='15,2,0,0'>
          <TextBlock Text='Load ' FontSize='11' Opacity='0.7' DockPanel.Dock='Left' VerticalAlignment='Center'/>
          <TextBlock x:Name='LoadText' Text='--' FontSize='13' FontWeight='SemiBold' DockPanel.Dock='Left' VerticalAlignment='Center'/>
          <TextBlock x:Name='ThrottleText' Text='' FontSize='10' FontWeight='SemiBold' HorizontalAlignment='Right' VerticalAlignment='Center'/>
        </DockPanel>
        <TextBlock x:Name='FlagText' Margin='15,3,0,0' FontSize='10' FontWeight='SemiBold' Foreground='#F39C12' TextTrimming='CharacterEllipsis' Visibility='Collapsed'/>
        <StackPanel x:Name='CoreBox' Visibility='Collapsed' Margin='0,7,0,0'>
          <UniformGrid x:Name='CoreGrid' Columns='4'/>
          <TextBlock x:Name='CpuDetail' FontSize='9' Opacity='0.55' Margin='0,4,0,0' TextWrapping='Wrap'/>
          <TextBlock x:Name='ThrottleDetail' FontSize='9' Opacity='0.7' Margin='0,2,0,0' TextWrapping='Wrap'/>
          <TextBlock Text='TOP CPU USERS' FontSize='9' FontWeight='SemiBold' Opacity='0.7' Margin='0,7,0,2'/>
          <StackPanel x:Name='TopCpuList'/>
        </StackPanel>
      </StackPanel>
    </Border>

    <!-- battery: temperature, charge % and state; click for volts / amps / watts and health -->
    <Border x:Name='BatCard' CornerRadius='8' Background='{DynamicResource PanelBg}' BorderBrush='{DynamicResource PanelLine}' BorderThickness='1'
            Padding='9,5' Margin='0,0,0,5' Visibility='Collapsed' Cursor='Hand' ToolTip='Click to show / hide details'>
      <StackPanel>
        <DockPanel>
          <Ellipse x:Name='BatDot' Width='8' Height='8' Fill='#60CDFF' VerticalAlignment='Center' DockPanel.Dock='Left' Margin='0,0,7,0'/>
          <TextBlock Text='BATTERY' FontSize='10' FontWeight='SemiBold' Opacity='0.75' VerticalAlignment='Center' DockPanel.Dock='Left'/>
          <TextBlock x:Name='BatChevron' Text='&#9656;' FontSize='10' Opacity='0.55' VerticalAlignment='Center' DockPanel.Dock='Left' Margin='5,0,0,0'/>
          <Border x:Name='BatPill' CornerRadius='7' Padding='7,1' Background='#888888' DockPanel.Dock='Right' VerticalAlignment='Center' Margin='8,0,0,0'>
            <TextBlock x:Name='BatStatus' Text='--' FontSize='9.5' FontWeight='Bold' Foreground='#101010'/>
          </Border>
          <TextBlock x:Name='BatTempText' Text='' FontSize='17' FontWeight='SemiBold' HorizontalAlignment='Right' VerticalAlignment='Center'/>
        </DockPanel>
        <DockPanel Margin='15,2,0,0'>
          <TextBlock x:Name='BatPctText' Text='--%' FontSize='13' FontWeight='SemiBold' DockPanel.Dock='Left' VerticalAlignment='Center'/>
          <Grid x:Name='BatLevelTrack' Width='42' Height='6' Margin='7,0,0,0' DockPanel.Dock='Left' VerticalAlignment='Center'>
            <Border CornerRadius='3' Background='{DynamicResource TrackBg}'/>
            <Border x:Name='BatLevelFill' CornerRadius='3' Background='#2ECC71' HorizontalAlignment='Left' Width='0'/>
          </Grid>
          <TextBlock x:Name='PwrHeader' Text='' FontSize='10' FontWeight='SemiBold' HorizontalAlignment='Right' VerticalAlignment='Center'/>
        </DockPanel>
        <StackPanel x:Name='BatDetail' Visibility='Collapsed' Margin='0,8,0,0'>
          <UniformGrid Columns='3'>
            <StackPanel><TextBlock x:Name='PwrV' Text='--' FontSize='15' FontWeight='SemiBold'/><TextBlock Text='volts' FontSize='9' Opacity='0.6'/></StackPanel>
            <StackPanel><TextBlock x:Name='PwrA' Text='--' FontSize='15' FontWeight='SemiBold'/><TextBlock Text='amps' FontSize='9' Opacity='0.6'/></StackPanel>
            <StackPanel><TextBlock x:Name='PwrW' Text='--' FontSize='15' FontWeight='SemiBold'/><TextBlock Text='watts' FontSize='9' Opacity='0.6'/></StackPanel>
          </UniformGrid>
          <DockPanel Margin='0,8,0,2'>
            <TextBlock Text='Max charge vs. design' FontSize='10.5' FontWeight='SemiBold' DockPanel.Dock='Left'/>
            <TextBlock x:Name='BatHealthText' Text='--' FontSize='10.5' FontWeight='SemiBold' HorizontalAlignment='Right'/>
          </DockPanel>
          <Grid x:Name='BatHealthTrack' Height='6'>
            <Border CornerRadius='3' Background='{DynamicResource TrackBg}'/>
            <Border x:Name='BatHealthFill' CornerRadius='3' Background='#2ECC71' HorizontalAlignment='Left' Width='0'/>
          </Grid>
          <TextBlock x:Name='BatHealthDetail' Text='' FontSize='9' Opacity='0.55' Margin='0,3,0,0' TextWrapping='Wrap'/>
        </StackPanel>
      </StackPanel>
    </Border>

    <!-- disk (SSD): temperature with the custom thresholds; click for model, limit and wear -->
    <Border x:Name='DiskCard' CornerRadius='8' Background='{DynamicResource PanelBg}' BorderBrush='{DynamicResource PanelLine}' BorderThickness='1'
            Padding='9,5' Margin='0,0,0,5' Visibility='Collapsed' Cursor='Hand' ToolTip='Click to show / hide details'>
      <StackPanel>
        <DockPanel>
          <Ellipse x:Name='DiskDot' Width='8' Height='8' Fill='#FF8FAB' VerticalAlignment='Center' DockPanel.Dock='Left' Margin='0,0,7,0'/>
          <TextBlock Text='DISK' FontSize='10' FontWeight='SemiBold' Opacity='0.75' VerticalAlignment='Center' DockPanel.Dock='Left'/>
          <TextBlock x:Name='DiskChevron' Text='&#9656;' FontSize='10' Opacity='0.55' VerticalAlignment='Center' DockPanel.Dock='Left' Margin='5,0,0,0'/>
          <Border x:Name='DiskPill' CornerRadius='7' Padding='7,1' Background='#888888' DockPanel.Dock='Right' VerticalAlignment='Center' Margin='8,0,0,0'>
            <TextBlock x:Name='DiskStatus' Text='--' FontSize='9.5' FontWeight='Bold' Foreground='#101010'/>
          </Border>
          <TextBlock x:Name='DiskTempText' Text='--.- &#176;C' FontSize='17' FontWeight='SemiBold' HorizontalAlignment='Right' VerticalAlignment='Center'/>
        </DockPanel>
        <StackPanel x:Name='DiskDetail' Visibility='Collapsed' Margin='15,4,0,0'>
          <Grid x:Name='DiskIoBox' Margin='0,0,0,3'>
            <Grid.ColumnDefinitions><ColumnDefinition/><ColumnDefinition/></Grid.ColumnDefinitions>
            <StackPanel>
              <TextBlock x:Name='DiskReadText' Text='--' FontSize='15' FontWeight='SemiBold'/>
              <TextBlock Text='read MB/s' FontSize='9' Opacity='0.6'/>
            </StackPanel>
            <StackPanel Grid.Column='1'>
              <TextBlock x:Name='DiskWriteText' Text='--' FontSize='15' FontWeight='SemiBold'/>
              <TextBlock Text='write MB/s' FontSize='9' Opacity='0.6'/>
            </StackPanel>
          </Grid>
          <TextBlock x:Name='DiskInfo' FontSize='9.5' Opacity='0.7' TextWrapping='Wrap'/>
        </StackPanel>
      </StackPanel>
    </Border>

    <!-- Wi-Fi: name and connection speed; click for live download / upload and details -->
    <Border x:Name='WifiCard' CornerRadius='8' Background='{DynamicResource PanelBg}' BorderBrush='{DynamicResource PanelLine}' BorderThickness='1'
            Padding='9,5' Margin='0,0,0,5' Visibility='Collapsed' Cursor='Hand' ToolTip='Click to show / hide connection and router details'>
      <StackPanel>
        <DockPanel>
          <Ellipse x:Name='WifiDot' Width='8' Height='8' Fill='#9FA8FF' VerticalAlignment='Center' DockPanel.Dock='Left' Margin='0,0,7,0'/>
          <TextBlock Text='WI-FI' FontSize='10' FontWeight='SemiBold' Opacity='0.75' VerticalAlignment='Center' DockPanel.Dock='Left'/>
          <TextBlock x:Name='WifiChevron' Text='&#9656;' FontSize='10' Opacity='0.55' VerticalAlignment='Center' DockPanel.Dock='Left' Margin='5,0,0,0'/>
          <TextBlock x:Name='WifiUnit' Text='Mbps' FontSize='10' Opacity='0.6' DockPanel.Dock='Right' VerticalAlignment='Bottom' Margin='3,0,0,3'/>
          <TextBlock x:Name='WifiSpeedText' Text='--' FontSize='15' FontWeight='SemiBold' HorizontalAlignment='Right' VerticalAlignment='Center'
                     ToolTip='Download and upload: what this laptop is using right now over Wi-Fi (not a speed test)'/>
        </DockPanel>
        <DockPanel Margin='15,1,0,0'>
          <TextBlock x:Name='WifiBars' FontSize='11' FontFamily='Segoe UI Symbol' DockPanel.Dock='Right' Margin='6,0,0,0' Opacity='0.85'/>
          <TextBlock x:Name='WifiNameText' Text='--' FontSize='12' FontWeight='SemiBold' TextTrimming='CharacterEllipsis'/>
        </DockPanel>
        <StackPanel x:Name='WifiDetail' Visibility='Collapsed' Margin='15,5,0,0'>
          <Grid Margin='0,0,0,3'>
            <Grid.ColumnDefinitions><ColumnDefinition/><ColumnDefinition/></Grid.ColumnDefinitions>
            <StackPanel>
              <TextBlock x:Name='WifiDownText' Text='--' FontSize='15' FontWeight='SemiBold'/>
              <TextBlock Text='receive Mbps, link speed' FontSize='9' Opacity='0.6'/>
            </StackPanel>
            <StackPanel Grid.Column='1'>
              <TextBlock x:Name='WifiUpText' Text='--' FontSize='15' FontWeight='SemiBold'/>
              <TextBlock Text='send Mbps, link speed' FontSize='9' Opacity='0.6'/>
            </StackPanel>
          </Grid>
          <TextBlock x:Name='WifiInfo' FontSize='9.5' Opacity='0.7' TextWrapping='Wrap'/>
        </StackPanel>
      </StackPanel>
    </Border>

    <Border x:Name='ChartCard' CornerRadius='8' Background='{DynamicResource PanelBg}' BorderBrush='{DynamicResource PanelLine}' BorderThickness='1' Padding='7,5,7,3' Margin='0,0,0,5'>
      <StackPanel>
        <DockPanel>
          <TextBlock Text='5 MIN' FontSize='10' FontWeight='SemiBold' Opacity='0.75' DockPanel.Dock='Left' ToolTip='Last 5 minutes, one point every 5 seconds'/>
          <TextBlock Text='click a line to hide or show it' FontSize='9' Opacity='0.45' HorizontalAlignment='Right' VerticalAlignment='Center'/>
        </DockPanel>
        <!-- one entry per line; click to hide / show it (remembered). Swatches use exactly the line colours. -->
        <WrapPanel x:Name='Legend' Margin='0,3,0,0'/>
        <Canvas x:Name='Plot' Height='100' Margin='0,4,0,0' ClipToBounds='True' Background='Transparent'/>
        <TextBlock x:Name='CpuNote' FontSize='9' Opacity='0.65' TextWrapping='Wrap' Margin='0,2,0,2' Text='Reading CPU sensors...'/>
      </StackPanel>
    </Border>


    <Border x:Name='MemCard' CornerRadius='8' Background='{DynamicResource PanelBg}' BorderBrush='{DynamicResource PanelLine}' BorderThickness='1' Padding='9,6'>
      <StackPanel>
        <TextBlock Text='&#9632; MEMORY' FontSize='10' FontWeight='SemiBold' Opacity='0.75'/>
        <DockPanel Margin='0,4,0,2'>
          <TextBlock Text='RAM' FontSize='11' FontWeight='SemiBold' DockPanel.Dock='Left'/>
          <TextBlock x:Name='RamText' Text='--' FontSize='11' HorizontalAlignment='Right'/>
        </DockPanel>
        <Grid x:Name='RamTrack' Height='6'>
          <Border CornerRadius='3' Background='{DynamicResource TrackBg}'/>
          <Border x:Name='RamFill' CornerRadius='3' Background='#2ECC71' HorizontalAlignment='Left' Width='0'/>
        </Grid>
        <Border x:Name='TopHeader' Background='Transparent' Cursor='Hand' Margin='0,6,0,1' ToolTip='Click to show / hide'>
          <TextBlock x:Name='TopHeaderText' Text='&#9656; TOP RAM USERS' FontSize='9' Opacity='0.7'/>
        </Border>
        <StackPanel x:Name='TopList' Visibility='Collapsed'>
          <DockPanel><TextBlock x:Name='Top1Name' Text='--' FontSize='10.5' DockPanel.Dock='Left'/><TextBlock x:Name='Top1Val' FontSize='10.5' Opacity='0.85' HorizontalAlignment='Right'/></DockPanel>
          <DockPanel><TextBlock x:Name='Top2Name' FontSize='10.5' DockPanel.Dock='Left'/><TextBlock x:Name='Top2Val' FontSize='10.5' Opacity='0.85' HorizontalAlignment='Right'/></DockPanel>
          <DockPanel><TextBlock x:Name='Top3Name' FontSize='10.5' DockPanel.Dock='Left'/><TextBlock x:Name='Top3Val' FontSize='10.5' Opacity='0.85' HorizontalAlignment='Right'/></DockPanel>
        </StackPanel>
        <DockPanel Margin='0,6,0,2'>
          <TextBlock x:Name='DiskLabel' Text='Storage' FontSize='11' FontWeight='SemiBold' DockPanel.Dock='Left'/>
          <TextBlock x:Name='DiskText' Text='--' FontSize='11' HorizontalAlignment='Right'/>
        </DockPanel>
        <Grid x:Name='DiskTrack' Height='6'>
          <Border CornerRadius='3' Background='{DynamicResource TrackBg}'/>
          <Border x:Name='DiskFill' CornerRadius='3' Background='#2ECC71' HorizontalAlignment='Left' Width='0'/>
        </Grid>
      </StackPanel>
    </Border>

  </WrapPanel>
 </StackPanel>
</Border>";

        public WidgetWindow(Sampler sampler, Settings settings, string testDir, int testSec, CsvLog log, bool startHidden)
        {
            _sampler = sampler; _settings = settings; _log = log;
            _weather.Enabled = settings.WeatherEnabled;
            if (_log != null) _log.Weather = () => _weather.Latest;
            _testDir = testDir; _testSec = testSec;

            Title = "Laptop Widget";
            SizeToContent = SizeToContent.WidthAndHeight;   // 270 px wide per column
            WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = false; Background = Brushes.Transparent;
            Topmost = true; ShowInTaskbar = false;   // one icon: the tray icon
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            SetResourceReference(ForegroundProperty, "Fg");
            foreach (string k in new[] { "Fg", "CardBg", "PanelBg", "PanelLine", "TrackBg" }) Resources[k] = Brushes.Transparent;

            var card = (Border)XamlReader.Parse(Xaml);
            var root = new Grid();
            root.Children.Add(card);
            _grip = MakeGrip();
            root.Children.Add(_grip);
            PlaceGrip();
            Content = root;
            foreach (string n in new[] { "Card", "Header", "ClockText", "DateText", "WeatherBox", "WeatherIcon", "OutTempText", "OutDetailText", "CpuRow", "CpuDot", "CpuChevron", "CpuPill", "CpuStatus", "CpuTempText", "CoreBox", "CoreGrid", "CpuDetail",
                     "BatCard", "BatDot", "BatChevron", "BatPill", "BatStatus", "BatTempText", "BatPctText", "BatLevelTrack", "BatLevelFill",
                     "BatDetail", "BatHealthText", "BatHealthTrack", "BatHealthFill", "BatHealthDetail",
                     "Legend", "Plot", "CpuNote", "ChartCard", "MemCard",
                     "WifiCard", "WifiDot", "WifiChevron", "WifiUnit", "WifiSpeedText", "WifiBars", "WifiNameText", "WifiDetail", "WifiDownText", "WifiUpText", "WifiInfo",
                     "DiskCard", "DiskDot", "DiskChevron", "DiskPill", "DiskStatus", "DiskTempText", "DiskDetail", "DiskIoBox", "DiskReadText", "DiskWriteText", "DiskInfo",
                     "LoadText", "ThrottleText", "FlagText", "ThrottleDetail", "TopCpuList",
                     "PwrHeader", "PwrV", "PwrA", "PwrW", "RamText", "RamTrack", "RamFill", "TopHeader", "TopHeaderText", "TopList",
                     "Top1Name", "Top1Val", "Top2Name", "Top2Val", "Top3Name", "Top3Val", "DiskLabel", "DiskText", "DiskTrack", "DiskFill" })
                _ui[n] = n == "Card" ? card : (FrameworkElement)card.FindName(n);

            // every card is 240 px wide with an 8 px gap to the next column
            _flow = (WrapPanel)card.FindName("Flow");
            foreach (UIElement child in _flow.Children)
            {
                var fe = child as FrameworkElement;
                if (fe != null) fe.Margin = new Thickness(fe.Margin.Left, fe.Margin.Top, 8, fe.Margin.Bottom);
            }

            // position: start in the bottom-right corner; afterwards stay on screen, snap to edges, and keep the
            // side it is anchored to in place when it grows or shrinks (fold-outs, a second column)
            Rect wa = SystemParameters.WorkArea;
            ApplyLayout();
            ApplySize();
            Left = wa.Right - 260 - Gap; Top = wa.Bottom - 600;
            ContentRendered += (s, e) => { Rect w = WorkArea(); Left = w.Right - ActualWidth - Gap; Top = w.Bottom - ActualHeight - Gap; ClampToScreen(); };
            SizeChanged += (s, e) =>
            {
                if (_resizing) return;   // the resize grip places the window itself, in one move per frame
                if (e.PreviousSize.Width > 0 && e.PreviousSize.Height > 0)
                {
                    if (_anchorRight && e.WidthChanged) Left -= e.NewSize.Width - e.PreviousSize.Width;
                    if (_anchorBottom && e.HeightChanged) Top -= e.NewSize.Height - e.PreviousSize.Height;
                }
                ClampToScreen();
            };
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (s, e) => Dispatcher.BeginInvoke(new Action(() => { UpdateMaxHeight(); ClampToScreen(); }));

            // fold-outs: each CPU core, and the top RAM users
            _ui["CpuRow"].MouseLeftButtonDown += (s, e) => { e.Handled = true; Toggle("CoreBox", T("CpuChevron"), ""); };
            _ui["BatCard"].MouseLeftButtonDown += (s, e) => { e.Handled = true; Toggle("BatDetail", T("BatChevron"), ""); };
            _ui["DiskCard"].MouseLeftButtonDown += (s, e) => { e.Handled = true; Toggle("DiskDetail", T("DiskChevron"), ""); };
            _ui["WifiCard"].MouseLeftButtonDown += (s, e) => { e.Handled = true; Toggle("WifiDetail", T("WifiChevron"), ""); };
            _ui["TopHeader"].MouseLeftButtonDown += (s, e) => { e.Handled = true; Toggle("TopList", T("TopHeaderText"), " TOP RAM USERS"); };
            MouseLeftButtonDown += (s, e) =>
            {
                try { DragMove(); } catch { }
                SnapToEdges();   // DragMove returns when the mouse button is released
            };

            // hover over the plot: show the value and time of the nearest point
            var plot = _ui["Plot"];
            plot.MouseMove += (s, e) => { _hover = e.GetPosition(plot); if (_last != null) UpdatePlot(_last); };
            plot.MouseLeave += (s, e) => { _hover = null; if (_last != null) UpdatePlot(_last); };
            plot.SizeChanged += (s, e) => { if (_last != null) UpdatePlot(_last); };   // resized: redraw right away

            // right-click menu
            var menu = new ContextMenu();
            var miThresholds = new MenuItem { Header = "Thresholds (temperature, CPU load)..." };
            miThresholds.Click += (s, e) => ShowThresholds();
            // layout: cards stacked (wrapping into a second column) or side by side (wrapping into a second row)
            var miVertical = new MenuItem { Header = "Vertical layout", IsCheckable = true, IsChecked = !_settings.Horizontal };
            var miHorizontal = new MenuItem { Header = "Horizontal layout", IsCheckable = true, IsChecked = _settings.Horizontal };
            miVertical.Click += (s, e) => { SetLayout(false); miVertical.IsChecked = true; miHorizontal.IsChecked = false; };
            miHorizontal.Click += (s, e) => { SetLayout(true); miVertical.IsChecked = false; miHorizontal.IsChecked = true; };
            var miTop = new MenuItem { Header = "Always on top", IsCheckable = true, IsChecked = true };
            miTop.Click += (s, e) => { Topmost = miTop.IsChecked; _pinnedByAlert = false; };   // the user's choice ends an alert's pin
            _miTop = miTop;
            var miBat = new MenuItem { Header = "Battery sensor info" };
            miBat.Click += (s, e) => MessageBox.Show(this, (_last != null ? "Source: " + _last.BatSource + "\n\n" : "") + _sampler.BatteryProbeLog,
                                                     "Battery temperature detection", MessageBoxButton.OK, MessageBoxImage.Information);
            var miHide = new MenuItem { Header = "Hide (keeps running in the tray)" };
            miHide.Click += (s, e) => HideWidget();
            var miClose = new MenuItem { Header = "Quit" };
            miClose.Click += (s, e) => Quit();
            // cards: tick to show, untick to hide (remembered)
            var miCards = new MenuItem { Header = "Cards" };
            foreach (var c in Cards)
            {
                string key = c.Item1;
                var mi = new MenuItem { Header = c.Item2, IsCheckable = true, IsChecked = !_settings.IsCardHidden(key), StaysOpenOnClick = true };
                mi.Click += (s2, e2) => { _settings.SetCardHidden(key, !mi.IsChecked); SaveSettings(); if (_last != null) ApplyCardVisibility(_last); UpdateLayout(); ClampToScreen(); };
                miCards.Items.Add(mi);
            }
            // size presets (the corner grip resizes freely between the minimum and maximum)
            var miSize = new MenuItem { Header = "Size" };
            for (int i = 0; i < Settings.Presets.Length; i++)
            {
                double[] pr = Settings.Presets[i];
                var mi = new MenuItem { Header = Settings.PresetNames[i] + "  (" + pr[0] + " px cards, " + pr[1] + " px chart)" };
                mi.Click += (s2, e2) => { _settings.CardWidth = pr[0]; _settings.PlotHeight = pr[1]; ApplySize(); SaveSettings(); UpdateLayout(); SnapToEdges(); };
                miSize.Items.Add(mi);
            }
            var miWeather = new MenuItem { Header = "Outdoor weather (uses the internet)", IsCheckable = true, IsChecked = _settings.WeatherEnabled };
            miWeather.Click += (s2, e2) => SetWeather(miWeather.IsChecked);
            _miWeather = miWeather;
            menu.Items.Add(miThresholds); menu.Items.Add(miBat); menu.Items.Add(new Separator());
            menu.Items.Add(miCards); menu.Items.Add(miSize); menu.Items.Add(miWeather); menu.Items.Add(new Separator());
            menu.Items.Add(miVertical); menu.Items.Add(miHorizontal); menu.Items.Add(new Separator());
            menu.Items.Add(miTop); menu.Items.Add(miHide); menu.Items.Add(miClose);
            ContextMenu = menu;

            SourceInitialized += OnSourceInitialized;
            ApplyTheme();

            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _timer.Tick += (s, e) => Refresh();
            _timer.Start();
            Closed += (s, e) => { _timer.Stop(); _weather.Dispose(); if (_tray != null) _tray.Dispose(); Application.Current.Shutdown(); };
            // closing the window (Alt+F4) hides it to the tray instead of quitting
            Closing += (s, e) => { if (!_quitting && _tray != null) { e.Cancel = true; HideWidget(); } };
            if (_testDir == null) _tray = new TrayIcon(this);
            // after sleep the laptop may be somewhere else: refresh location and weather on wake
            Microsoft.Win32.SystemEvents.PowerModeChanged += (s, e) =>
            {
                if (e.Mode == Microsoft.Win32.PowerModes.Resume) _weather.RefreshNow();
                if (e.Mode == Microsoft.Win32.PowerModes.Suspend) RefreshLog();   // going to sleep: save the log file as it is now
            };

            if (_testDir != null)
            {
                var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Max(1, _testSec)) };
                t.Tick += (s, e) => { t.Stop(); WriteTestOutput(); Quit(); };
                t.Start();
            }
            if (startHidden) Loaded += (s, e) => Dispatcher.BeginInvoke(new Action(HideWidget), DispatcherPriority.ApplicationIdle);
            Show();
        }

        // ---------------- tray / background ----------------
        readonly CsvLog _log;
        TrayIcon _tray;
        bool _quitting;

        public Settings CurrentSettings { get { return _settings; } }
        MenuItem _miWeather;
        /// weather on / off (off = no location or weather requests, no network connections at all)
        public void SetWeather(bool on)
        {
            _settings.WeatherEnabled = on;
            if (_miWeather != null) _miWeather.IsChecked = on;
            _weather.Enabled = on;
            SaveSettings();
            UpdateHeader();
        }
        public bool WeatherOn { get { return _settings.WeatherEnabled; } }

        public string LogFolder { get { return _log != null ? _log.Folder : null; } }
        /// bring last-24h.csv up to date (before opening the folder, going to sleep)
        public void RefreshLog() { if (_log != null) _log.Refresh(); }

        public void ShowWidget()
        {
            if (!IsVisible) Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            ClampToScreen();
        }
        public void HideWidget()
        {
            // an alert pinned the widget on top: hiding it ends that, back to the user's own setting
            if (_pinnedByAlert) { _pinnedByAlert = false; Topmost = _topBeforePin; _miTop.IsChecked = _topBeforePin; }
            Hide();
        }

        // ---------------- critical alerts ----------------
        readonly CriticalAlerts _alerts = new CriticalAlerts();
        AlertPopup _popup;
        MenuItem _miTop;
        bool _pinnedByAlert, _topBeforePin;
        int _alertCount;
        string _lastAlertText;

        void CheckAlerts(Snapshot d)
        {
            bool fire;
            var items = _alerts.Check(d, _settings, _weather.Latest, out fire);
            if (!fire || items.Count == 0) return;
            // the reading(s) that just became critical first
            if (_popup == null || _popup.IsClosing)
            {
                _popup = new AlertPopup(_light);
                _popup.Clicked += OpenFromAlert;
                var p = _popup;
                _popup.Closed += (s, e) => { if (_popup == p) _popup = null; };
                if (_testDir != null) _popup.ContentRendered += (s, e) => SaveAlertPicture(p);
            }
            _popup.ShowItems(items);
            _alertCount++;
            _lastAlertText = _popup.Text;
        }

        /// clicking the pop-up: show the widget and keep it on top until the user unticks "Always on top" or hides it
        public void OpenFromAlert()
        {
            if (!_pinnedByAlert) { _topBeforePin = Topmost; _pinnedByAlert = true; }
            ShowWidget();
            Topmost = true; _miTop.IsChecked = true;
        }

        void SaveAlertPicture(AlertPopup p)
        {
            try
            {
                var el = (FrameworkElement)p.Content;
                var dpi = VisualTreeHelper.GetDpi(el);
                var bmp = new RenderTargetBitmap((int)Math.Ceiling(el.ActualWidth * dpi.DpiScaleX) + 20, (int)Math.Ceiling(el.ActualHeight * dpi.DpiScaleY) + 20,
                                                 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
                bmp.Render(el);
                var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
                Directory.CreateDirectory(_testDir);
                using (var fs = File.Create(System.IO.Path.Combine(_testDir, "alert.png"))) enc.Save(fs);
            }
            catch (Exception ex) { File.WriteAllText(System.IO.Path.Combine(_testDir, "alert-error.txt"), ex.ToString()); }
        }
        public void ToggleWidget() { if (IsVisible) HideWidget(); else ShowWidget(); }
        public void Quit() { _quitting = true; Close(); }
        public void OpenThresholds() { ShowWidget(); ShowThresholds(); }
        public void SetLayoutFromTray(bool horizontal) { SetLayout(horizontal); }
        public void SaveSettings() { if (_testDir != null) return; try { _settings.Save(); } catch { } }   // self-tests never change the real settings

        // ---------------- screen fitting: clamp, snap, second column ----------------
        const double Gap = 8;           // distance kept from the screen edges
        const double SnapDistance = 24; // within this many px of an edge, snap to it
        WrapPanel _flow;
        bool _anchorRight = true, _anchorBottom = true;

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

        /// work area (screen minus taskbar) of the monitor the widget is on, in WPF units
        Rect WorkArea()
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            var src = PresentationSource.FromVisual(this);
            if (hwnd == IntPtr.Zero || src == null || src.CompositionTarget == null) return SystemParameters.WorkArea;
            var mi = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(MONITORINFO)) };
            if (!GetMonitorInfo(MonitorFromWindow(hwnd, 2 /* nearest */), ref mi)) return SystemParameters.WorkArea;
            Matrix m = src.CompositionTarget.TransformFromDevice;   // device pixels -> WPF units (handles display scaling)
            Point tl = m.Transform(new Point(mi.rcWork.Left, mi.rcWork.Top)), br = m.Transform(new Point(mi.rcWork.Right, mi.rcWork.Bottom));
            return new Rect(tl, br);
        }

        double HeaderHeight() { var h = _ui["Header"]; return h.ActualHeight > 0 ? h.ActualHeight + h.Margin.Bottom : 26; }

        /// vertical layout: the cards wrap into a second column when one column would be taller than the screen;
        /// horizontal layout: they wrap into a second row when one row would be wider than the screen
        void UpdateMaxHeight()
        {
            Rect w = WorkArea();
            if (_settings.Horizontal)
            {
                double maxW = w.Width - 2 * Gap - 20 + 8;    // 20 = side padding; the flow's -8 px margin gives the gap back
                if (Math.Abs(_flow.MaxWidth - maxW) > 0.5) _flow.MaxWidth = Math.Max(250, maxW);
                if (!double.IsPositiveInfinity(_flow.MaxHeight)) _flow.MaxHeight = double.PositiveInfinity;
            }
            else
            {
                double max = w.Height - 2 * Gap - 17 - HeaderHeight();   // 17 = top + bottom padding; the header strip sits above the cards
                if (Math.Abs(_flow.MaxHeight - max) > 0.5) _flow.MaxHeight = Math.Max(200, max);
                if (!double.IsPositiveInfinity(_flow.MaxWidth)) _flow.MaxWidth = double.PositiveInfinity;
            }
        }

        /// switch between stacked cards and side-by-side cards; remembered in the settings
        void ApplyLayout()
        {
            _flow.Orientation = _settings.Horizontal ? Orientation.Horizontal : Orientation.Vertical;
            foreach (UIElement child in _flow.Children)
            {
                var fe = child as FrameworkElement;
                // side by side, each card keeps its own height (top-aligned) instead of stretching to the row
                if (fe != null) fe.VerticalAlignment = _settings.Horizontal ? VerticalAlignment.Top : VerticalAlignment.Stretch;
            }
            UpdateMaxHeight();
        }

        void SetLayout(bool horizontal)
        {
            if (_settings.Horizontal == horizontal) return;
            _settings.Horizontal = horizontal;
            SaveSettings();
            ApplyLayout();
            UpdateLayout();
            SnapToEdges();   // re-snap to the nearest edges with the new shape
        }

        /// never past the screen edges (keeping a small gap)
        void ClampToScreen()
        {
            if (ActualWidth <= 0) return;
            UpdateMaxHeight();
            Rect w = WorkArea();
            double left = Math.Max(w.Left + Gap, Math.Min(Left, w.Right - ActualWidth - Gap));
            double top = Math.Max(w.Top + Gap, Math.Min(Top, w.Bottom - ActualHeight - Gap));
            if (Math.Abs(left - Left) > 0.5) Left = left;
            if (Math.Abs(top - Top) > 0.5) Top = top;
        }

        /// after a drag: snap to any edge that's close, stay on screen, and remember which side to grow away from
        void SnapToEdges()
        {
            Rect w = WorkArea();
            UpdateMaxHeight();
            UpdateLayout();
            if (Left - w.Left < SnapDistance + Gap) Left = w.Left + Gap;
            else if (w.Right - (Left + ActualWidth) < SnapDistance + Gap) Left = w.Right - ActualWidth - Gap;
            if (Top - w.Top < SnapDistance + Gap) Top = w.Top + Gap;
            else if (w.Bottom - (Top + ActualHeight) < SnapDistance + Gap) Top = w.Bottom - ActualHeight - Gap;
            ClampToScreen();
            _anchorRight = Left + ActualWidth / 2 > (w.Left + w.Right) / 2;
            _anchorBottom = Top + ActualHeight / 2 > (w.Top + w.Bottom) / 2;
            PlaceGrip();
        }

        // ---------------- Wi-Fi card ----------------
        static readonly Brush WifiBrush = new SolidColorBrush(Color.FromRgb(0x9F, 0xA8, 0xFF));

        void UpdateWifi(Snapshot d)
        {
            WifiInfo w = d.Wifi;
            if (w == null || !w.HasAdapter) return;   // no Wi-Fi adapter: the card stays hidden
            if (!w.Connected)
            {
                T("WifiSpeedText").Text = "off"; _ui["WifiUnit"].Visibility = Visibility.Collapsed;
                T("WifiNameText").Text = "not connected"; T("WifiBars").Text = "";
                T("WifiDownText").Text = "--"; T("WifiUpText").Text = "--";
                T("WifiInfo").Text = w.Adapter ?? "";
                return;
            }
            // collapsed: live download / upload
            _ui["WifiUnit"].Visibility = Visibility.Visible;
            T("WifiSpeedText").Text = "↓ " + (w.DownMbps.HasValue ? Calc.Mbps(w.DownMbps.Value) : "--") + "   ↑ " + (w.UpMbps.HasValue ? Calc.Mbps(w.UpMbps.Value) : "--");
            T("WifiSpeedText").Foreground = WifiBrush;
            T("WifiNameText").Text = w.Name ?? "Wi-Fi network";
            T("WifiNameText").ToolTip = w.NameFromWindows ? "Windows' name for this network (normally the Wi-Fi name)" : "Wi-Fi network name";
            if (w.Signal.HasValue)
            {
                int bars = Calc.SignalBars(w.Signal.Value);
                T("WifiBars").Text = new string('▮', bars) + new string('▯', 4 - bars);
                T("WifiBars").ToolTip = "Signal " + w.Signal.Value + "%" + (w.Rssi.HasValue ? " (" + w.Rssi.Value + " dBm)" : "");
            }
            else T("WifiBars").Text = "";

            // unfolded: the connection speed both ways, then the connection and the router
            double? rx = w.LinkRxMbps ?? w.LinkMbps;
            T("WifiDownText").Text = rx.HasValue ? Calc.Mbps(rx.Value) : "--";
            T("WifiUpText").Text = w.LinkTxMbps.HasValue ? Calc.Mbps(w.LinkTxMbps.Value) : "--";
            T("WifiDownText").Foreground = WifiBrush; T("WifiUpText").Foreground = WifiBrush;
            var info = new List<string>();
            info.Add("link speed = the most this connection allows right now (not your internet speed)");
            var conn = new List<string>();
            if (w.Signal.HasValue) conn.Add("signal " + w.Signal.Value + "%" + (w.Rssi.HasValue ? " (" + w.Rssi.Value + " dBm)" : ""));
            if (w.Band != null) conn.Add(w.Band);
            if (w.Channel.HasValue) conn.Add("channel " + w.Channel.Value);
            if (w.Router != null && w.Router.WidthMHz.HasValue) conn.Add(w.Router.WidthMHz.Value + " MHz wide");
            if (conn.Count > 0) info.Add(string.Join(" · ", conn));
            var link = new List<string>();
            if (w.Generation != null) link.Add("connected with " + w.Generation);
            if (w.Security != null) link.Add(w.Security);
            if (link.Count > 0) info.Add(string.Join(" · ", link));
            if (w.Router != null)
            {
                var r = w.Router; var rp = new List<string>();
                string who = r.Maker != null && r.Model != null && r.Model.IndexOf(r.Maker, StringComparison.OrdinalIgnoreCase) < 0 ? r.Maker + " " + r.Model : (r.Model ?? r.Maker);
                if (r.Generation != null) rp.Add(r.Generation);
                if (r.Streams.HasValue) rp.Add(r.Streams.Value + (r.Streams.Value == 1 ? " antenna stream" : " antenna streams"));
                if (r.MaxWidthMHz.HasValue) rp.Add("up to " + r.MaxWidthMHz.Value + " MHz");
                if (who != null) info.Add("router: " + who);
                if (rp.Count > 0) info.Add((who != null ? "it supports " : "router supports ") + string.Join(" · ", rp));
                if (who == null) info.Add("router model: not broadcast by this router");
            }
            if (w.DetailsBlocked)
                info.Add("Windows hides the signal, send speed, band and router details unless Location is on for desktop apps (Settings > Privacy & security > Location)");
            if (w.Adapter != null) info.Add("adapter: " + w.Adapter);
            T("WifiInfo").Text = string.Join("\n", info);
        }

        // ---------------- cards on / off (right-click > Cards) ----------------
        static readonly Tuple<string, string, string>[] Cards =
        {
            Tuple.Create("cpu", "CPU", "CpuRow"), Tuple.Create("bat", "Battery", "BatCard"), Tuple.Create("disk", "Disk", "DiskCard"),
            Tuple.Create("wifi", "Wi-Fi", "WifiCard"),
            Tuple.Create("chart", "Chart", "ChartCard"), Tuple.Create("mem", "Memory and storage", "MemCard")
        };

        /// a card shows when the user hasn't switched it off and it has something to show
        void ApplyCardVisibility(Snapshot d)
        {
            foreach (var c in Cards)
            {
                bool has = c.Item1 == "bat" ? d.BatteryOk : c.Item1 == "disk" ? (d.DiskTemp.HasValue || d.DiskReadMBs.HasValue)
                         : c.Item1 == "wifi" ? (d.Wifi != null && d.Wifi.HasAdapter) : true;
                var v = has && !_settings.IsCardHidden(c.Item1) ? Visibility.Visible : Visibility.Collapsed;
                if (_ui[c.Item3].Visibility != v) _ui[c.Item3].Visibility = v;
            }
        }

        // ---------------- resizing: corner grip -> wider cards and a taller chart ----------------
        Thumb _grip;
        bool? _unfolded;   // whether the cards were last unfolded because the widget is wide

        Thumb MakeGrip()
        {
            var t = new Thumb { Width = 16, Height = 16, Margin = new Thickness(1), Opacity = 0.5, Focusable = false,
                                ToolTip = "Drag to resize: wider cards, taller chart. Wide enough and the cards unfold.",
                                RenderTransformOrigin = new Point(0.5, 0.5) };
            t.Template = (ControlTemplate)XamlReader.Parse(
                "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Thumb'>" +
                "<Border Background='Transparent'><Path Data='M 13,4 L 4,13 M 13,8.5 L 8.5,13 M 13,12.5 L 12.5,13' Stroke='{TemplateBinding Foreground}' " +
                "StrokeThickness='1.4' StrokeStartLineCap='Round' StrokeEndLineCap='Round'/></Border></ControlTemplate>");
            t.SetResourceReference(ForegroundProperty, "Fg");
            t.MouseEnter += (s, e) => t.Opacity = 0.95;
            t.MouseLeave += (s, e) => t.Opacity = 0.5;
            // smooth resizing: follow the real mouse position on screen (not the grip, which moves with the window), apply it
            // once per screen frame, and move + resize the window in a single step so the anchored corner stays still
            t.DragStarted += (s, e) => BeginResize();
            t.DragCompleted += (s, e) => EndResize();
            t.Cursor = Cursors.SizeNWSE;
            return t;
        }

        /// grip on the corner opposite the sides the widget is snapped to (bottom-right snapped -> top-left grip)
        void PlaceGrip()
        {
            if (_grip == null) return;
            bool left = _anchorRight, top = _anchorBottom;
            _grip.HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            _grip.VerticalAlignment = top ? VerticalAlignment.Top : VerticalAlignment.Bottom;
            _grip.RenderTransform = new ScaleTransform(left ? -1 : 1, top ? -1 : 1);
            _grip.Cursor = left == top ? Cursors.SizeNWSE : Cursors.SizeNESW;
        }

        /// card width, chart height, and unfolding the cards when the widget is wide (folding them again when it isn't)
        void ApplySize()
        {
            _flow.ItemWidth = _settings.CardWidth + 8;
            _ui["Plot"].Height = _settings.PlotHeight;
            bool wide = Calc.ShouldUnfold(_settings.CardWidth);
            if (_unfolded != wide && (_unfolded.HasValue || wide))
            {
                SetFold("CoreBox", T("CpuChevron"), "", wide);
                SetFold("BatDetail", T("BatChevron"), "", wide);
                SetFold("DiskDetail", T("DiskChevron"), "", wide);
                SetFold("WifiDetail", T("WifiChevron"), "", wide);
                SetFold("TopList", T("TopHeaderText"), " TOP RAM USERS", wide);
            }
            _unfolded = wide;   // (the chart redraws itself when its size changes)
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct POINT { public int X, Y; }
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        bool _resizing;
        Point _dragStart;
        Rect _rect0;                            // window position and size when the drag started (WPF units)
        double _w0, _h0, _per, _frameW, _frameH, _lastW, _lastH;

        Point? _fakeCursor;   // self-test only: a simulated mouse position

        Point CursorWpf()
        {
            if (_fakeCursor.HasValue) return _fakeCursor.Value;
            POINT p; GetCursorPos(out p);
            var src = PresentationSource.FromVisual(this);
            return src != null && src.CompositionTarget != null ? src.CompositionTarget.TransformFromDevice.Transform(new Point(p.X, p.Y)) : new Point(p.X, p.Y);
        }

        void BeginResize()
        {
            var content = (FrameworkElement)Content;
            _resizing = true;
            _dragStart = CursorWpf();
            _w0 = _settings.CardWidth; _h0 = _settings.PlotHeight; _lastW = _w0; _lastH = _h0;
            _per = Calc.Columns(_flow.ActualWidth, _flow.ItemWidth);   // columns (or cards per row) share the width change
            _rect0 = new Rect(Left, Top, ActualWidth, ActualHeight);
            _frameW = ActualWidth - content.ActualWidth; _frameH = ActualHeight - content.ActualHeight;
            SizeToContent = SizeToContent.Manual;
            CompositionTarget.Rendering += ResizeFrame;
        }

        void ResizeFrame(object sender, EventArgs e)
        {
            Point p = CursorWpf();
            // the grip sits on the corner away from the anchored side, so the widget grows toward it
            double dx = (_grip.HorizontalAlignment == HorizontalAlignment.Left ? -1 : 1) * (p.X - _dragStart.X);
            double dy = (_grip.VerticalAlignment == VerticalAlignment.Top ? -1 : 1) * (p.Y - _dragStart.Y);
            double w = Math.Round(Math.Max(Settings.MinCardWidth, Math.Min(Settings.MaxCardWidth, _w0 + dx / _per)));
            double h = Math.Round(Math.Max(Settings.MinPlotHeight, Math.Min(Settings.MaxPlotHeight, _h0 + dy)));
            if (w == _lastW && h == _lastH) return;   // nothing changed since the last frame
            _lastW = w; _lastH = h;
            _settings.CardWidth = w; _settings.PlotHeight = h;
            var swp = System.Diagnostics.Stopwatch.StartNew();
            ApplySize();
            _tApply += swp.Elapsed.TotalMilliseconds;

            // the size the content wants now, then one move + resize that keeps the anchored corner where it was
            var content = (FrameworkElement)Content;
            content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            _tMeasure += swp.Elapsed.TotalMilliseconds;
            double W = content.DesiredSize.Width + _frameW, H = content.DesiredSize.Height + _frameH;
            double left = _anchorRight ? _rect0.Right - W : _rect0.Left, top = _anchorBottom ? _rect0.Bottom - H : _rect0.Top;
            Rect wa = WorkArea();
            left = Math.Max(wa.Left + Gap, Math.Min(left, wa.Right - W - Gap));
            top = Math.Max(wa.Top + Gap, Math.Min(top, wa.Bottom - H - Gap));
            var src = PresentationSource.FromVisual(this);
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (src == null || src.CompositionTarget == null || hwnd == IntPtr.Zero) return;
            Matrix m = src.CompositionTarget.TransformToDevice;
            Point tl = m.Transform(new Point(left, top)), br = m.Transform(new Point(left + W, top + H));
            SetWindowPos(hwnd, IntPtr.Zero, (int)Math.Round(tl.X), (int)Math.Round(tl.Y), (int)Math.Round(br.X - tl.X), (int)Math.Round(br.Y - tl.Y),
                         0x0004 /*NOZORDER*/ | 0x0010 /*NOACTIVATE*/);
            _tMove += swp.Elapsed.TotalMilliseconds;
        }
        double _tApply, _tMeasure, _tMove;   // self-test timing (cumulative ms)

        void EndResize()
        {
            if (!_resizing) return;
            CompositionTarget.Rendering -= ResizeFrame;
            _resizing = false;
            SizeToContent = SizeToContent.WidthAndHeight;
            SaveSettings();
            SnapToEdges();
        }

        void SetFold(string box, TextBlock header, string label, bool open)
        {
            _ui[box].Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            header.Text = (open ? "▾" : "▸") + label;
        }

        void Toggle(string box, TextBlock header, string label)
        {
            var el = _ui[box];
            bool show = el.Visibility != Visibility.Visible;
            el.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            header.Text = (show ? "▾" : "▸") + label;
        }

        void ShowThresholds()
        {
            var dlg = new ThresholdsDialog(_settings, _light, _fallback) { Owner = this };
            if (dlg.ShowDialog() == true)
            {
                _settings = dlg.Result;
                try { _settings.Save(); }
                catch (Exception ex) { MessageBox.Show(this, "Could not save the settings: " + ex.Message, "Laptop Widget"); }
                Refresh();
            }
        }

        // ---------------- theme: Mica backdrop + light/dark colours ----------------
        void OnSourceInitialized(object sender, EventArgs e)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            try
            {
                HwndSource.FromHwnd(hwnd).CompositionTarget.BackgroundColor = Colors.Transparent;
                Native.ExtendFrame(hwnd);
                Native.SetDwm(hwnd, Native.DWMWA_WINDOW_CORNER_PREFERENCE, 2);
                _micaOk = _testDir == null && Native.SetDwm(hwnd, Native.DWMWA_SYSTEMBACKDROP_TYPE, 2) == 0;
            }
            catch { _micaOk = false; }
            _themeKey = null;
            ApplyTheme();
        }

        static SolidColorBrush B(byte a, byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromArgb(a, r, g, b)); x.Freeze(); return x; }

        public static bool SystemUsesLightTheme()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    if (k != null) return Convert.ToInt32(k.GetValue("AppsUseLightTheme", 0)) == 1;
            }
            catch { }
            return false;
        }

        void ApplyTheme()
        {
            bool light = SystemUsesLightTheme();
            string key = light + "/" + _micaOk;
            if (key == _themeKey) return;
            _themeKey = key; _light = light;

            if (light)
            {
                Resources["Fg"] = B(255, 0x1B, 0x1B, 0x1B);
                Resources["PanelBg"] = B(0xB3, 0xFF, 0xFF, 0xFF);
                Resources["PanelLine"] = B(0x0F, 0, 0, 0);
                Resources["TrackBg"] = B(0x1F, 0, 0, 0);
                _fallback = Color.FromRgb(0xF3, 0xF3, 0xF3);
                _charge = B(255, 0x0F, 0x7B, 0x0F); _plugged = B(255, 0x00, 0x5F, 0xB8); _discharge = B(255, 0x9D, 0x5D, 0x00);
                _batLine = B(255, 0x00, 0x67, 0xC0);
                _loadLine = B(255, 0x7E, 0x3F, 0xB5);
                _diskLine = B(255, 0xC2, 0x18, 0x5B);
                _ioLine = B(255, 0x0F, 0x76, 0x6E);
            }
            else
            {
                Resources["Fg"] = Brushes.White;
                Resources["PanelBg"] = B(0x0D, 0xFF, 0xFF, 0xFF);
                Resources["PanelLine"] = B(0x12, 0xFF, 0xFF, 0xFF);
                Resources["TrackBg"] = B(0x26, 0xFF, 0xFF, 0xFF);
                _fallback = Color.FromRgb(0x20, 0x20, 0x20);
                _charge = B(255, 0x6C, 0xCB, 0x5F); _plugged = B(255, 0x60, 0xCD, 0xFF); _discharge = B(255, 0xFC, 0xE1, 0x00);
                _batLine = B(255, 0x60, 0xCD, 0xFF);
                _loadLine = B(255, 0xC7, 0x92, 0xEA);
                _diskLine = B(255, 0xFF, 0x8F, 0xAB);
                _ioLine = B(255, 0x5E, 0xEA, 0xD4);
            }
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero) Native.SetDwm(hwnd, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, light ? 0 : 1);
            // Mica draws the backdrop; without it use a solid matte colour of the theme
            Resources["CardBg"] = _micaOk ? (Brush)Brushes.Transparent : new SolidColorBrush(_fallback);
        }

        // ---------------- colours ----------------
        static Color Mix(Color a, Color b, double t, byte alpha)
        {
            t = Math.Max(0.0, Math.Min(1.0, t));
            return Color.FromArgb(alpha, (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
        }
        /// green below (elevated - 5), green -> amber up to halfway, amber -> red at (critical + 5)
        static Color HeatColor(double c, double elevated, double critical, byte alpha = 255)
        {
            double mid = (elevated + critical) / 2;
            if (c <= elevated - 5) return Mix(Green, Green, 0, alpha);
            if (c <= mid) return Mix(Green, Amber, (c - (elevated - 5)) / (mid - (elevated - 5)), alpha);
            return Mix(Amber, Red, (c - mid) / ((critical + 5) - mid), alpha);
        }
        Color CpuColor(double c) { return HeatColor(c, _settings.CpuElevated, _settings.CpuCritical); }
        Color BatColor(double c) { return HeatColor(c, _settings.BatElevated, _settings.BatCritical); }
        Color DiskColor(double c) { return HeatColor(c, _settings.DiskElevated, _settings.DiskCritical); }
        /// colour for text: a little darker on the light theme so it stays readable
        Brush TextBrush(Color c) { return new SolidColorBrush(_light ? Mix(c, Colors.Black, 0.28, 255) : c); }
        static string Level(double c, double elevated, double critical) { return c >= critical ? "CRITICAL" : c >= elevated ? "ELEVATED" : "NORMAL"; }

        static string F(double v, string fmt) { return v.ToString(fmt, Inv); }
        TextBlock T(string n) { return (TextBlock)_ui[n]; }

        void SetStatus(string pill, string status, Color color, string level)
        {
            var p = (Border)_ui[pill];
            p.Background = new SolidColorBrush(color);
            T(status).Text = level;
            p.Opacity = level == "CRITICAL" ? (_blink ? 1.0 : 0.45) : 1.0;
        }

        // ---------------- refresh (twice a second) ----------------
        void Refresh()
        {
            if (++_tick % 4 == 0) ApplyTheme();   // follow light/dark changes every 2 s
            _blink = !_blink;
            Snapshot d = _sampler.Latest;
            if (d == null) return;
            _last = d;

            // CPU: median of all cores in the latest 5 s step (same value as the newest plot point)
            if (d.CpuTemp.HasValue)
            {
                double c = d.CpuTemp.Value; Color col = CpuColor(c);
                _ui["CpuNote"].Visibility = Visibility.Collapsed;
                T("CpuTempText").Text = F(c, "0.0") + " " + Deg;
                T("CpuTempText").Foreground = TextBrush(col);
                ((Ellipse)_ui["CpuDot"]).Fill = new SolidColorBrush(col);
                SetStatus("CpuPill", "CpuStatus", col, Level(c, _settings.CpuElevated, _settings.CpuCritical));
                UpdateCores(d);
                T("CpuDetail").Text = "median of " + d.CoreCount + " cores · 5 s steps" +
                                      (d.CpuPackage.HasValue ? "  ·  package " + F(d.CpuPackage.Value, "0") + " " + Deg : "") +
                                      (d.AvgClockMHz.HasValue ? "  ·  " + F(d.AvgClockMHz.Value / 1000, "0.00") + " GHz avg" : "") +
                                      (d.PackageWatts.HasValue ? "  ·  " + F(d.PackageWatts.Value, "0.0") + " W" : "");
            }
            else
            {
                T("CpuTempText").Text = "--.- " + Deg;
                T("CpuTempText").ClearValue(TextBlock.ForegroundProperty);
                var p = (Border)_ui["CpuPill"]; p.Background = new SolidColorBrush(Color.FromRgb(0x88, 0x88, 0x88)); p.Opacity = 0.6;
                T("CpuStatus").Text = "NO DATA";
                _ui["CpuNote"].Visibility = Visibility.Visible;
                T("CpuNote").Text = !d.IsAdmin ? "CPU and battery temperatures need administrator rights. Restart the widget and click Yes."
                                  : !d.PawnIoInstalled ? "CPU and battery temperatures need the PawnIO driver. Install it from pawnio.eu, then restart the widget."
                                  : d.LibErr != null ? "Could not start LibreHardwareMonitor: " + d.LibErr
                                  : "Reading CPU sensors...";
            }

            // battery card: shown whenever there is a battery; its temperature part only when a sensor was found

            bool showBat = d.BatTemp.HasValue;
            Visibility bv = showBat ? Visibility.Visible : Visibility.Collapsed;
            _ui["BatTempText"].Visibility = bv; _ui["BatPill"].Visibility = bv;
            ((Ellipse)_ui["BatDot"]).Fill = _batLine;
            if (showBat)
            {
                double bt = d.BatTemp.Value; Color col = BatColor(bt);
                T("BatTempText").Text = F(bt, "0.0") + " " + Deg;
                T("BatTempText").Foreground = TextBrush(col);
                SetStatus("BatPill", "BatStatus", col, Level(bt, _settings.BatElevated, _settings.BatCritical));
            }
            _ui["BatCard"].ToolTip = "Click to show / hide details\nTemperature source: " + d.BatSource;

            // disk (SSD): temperature with its own thresholds; fold-out: read / write speed, model, limit, wear
            bool showDisk = d.DiskTemp.HasValue, showIo = d.DiskReadMBs.HasValue;

            Visibility dv = showDisk ? Visibility.Visible : Visibility.Collapsed;
            _ui["DiskTempText"].Visibility = dv; _ui["DiskPill"].Visibility = dv;
            ((Ellipse)_ui["DiskDot"]).Fill = _diskLine;
            if (showDisk)
            {
                double dt = d.DiskTemp.Value; Color col = DiskColor(dt);
                T("DiskTempText").Text = F(dt, "0") + " " + Deg;
                T("DiskTempText").Foreground = TextBrush(col);
                SetStatus("DiskPill", "DiskStatus", col, Level(dt, _settings.DiskElevated, _settings.DiskCritical));
            }
            _ui["DiskIoBox"].Visibility = showIo ? Visibility.Visible : Visibility.Collapsed;
            if (showIo)
            {
                T("DiskReadText").Text = Mbs(d.DiskReadMBs.Value); T("DiskReadText").Foreground = _ioLine;
                T("DiskWriteText").Text = Mbs(d.DiskWriteMBs.Value); T("DiskWriteText").Foreground = _ioLine;
            }
            T("DiskInfo").Text = (d.DiskModel ?? "system disk") + (showIo ? " (" + (d.DiskIoName ?? "") + ")" : "") +
                (showIo ? "\nspeeds this second; the chart shows 5-second averages" : "") +
                (d.DiskTempLimit.HasValue ? "\nslows itself down above " + F(d.DiskTempLimit.Value, "0") + " " + Deg : "") +
                (d.DiskWear.HasValue ? "\nwear: " + F(d.DiskWear.Value, "0") + "% of rated write endurance used" : "") +
                (!showDisk ? "\ntemperature needs administrator rights" : "");

            UpdateWifi(d);
            ApplyCardVisibility(d);
            CheckAlerts(d);
            UpdateHeader();
            UpdateLegend(d);
            UpdatePlot(d);
            UpdateLoad(d);
            UpdateMemory(d);
            UpdatePower(d);
        }

        /// CPU load colour from the user's load thresholds (green -> amber at ELEVATED -> red at CRITICAL)
        Color LoadColor(double pct) { return HeatColor(pct, _settings.LoadElevated, _settings.LoadCritical); }

        /// header: local time and date (in the user's regional format), outdoor temperature and humidity
        void UpdateHeader()
        {
            DateTime now = DateTime.Now;
            CultureInfo cul = CultureInfo.CurrentCulture;
            T("ClockText").Text = now.ToString(cul.DateTimeFormat.ShortTimePattern, cul);
            T("DateText").Text = now.ToString("ddd d MMM", cul);

            _ui["WeatherBox"].Visibility = _settings.WeatherEnabled ? Visibility.Visible : Visibility.Collapsed;
            if (!_settings.WeatherEnabled) return;
            WeatherInfo w = _weather.Latest;
            if (w == null || w.Updated == default(DateTime))
            {
                T("WeatherIcon").Text = "";
                T("OutTempText").Text = "--";
                T("OutDetailText").Text = w != null && w.Error != null ? "weather unavailable" : "weather...";
                _ui["WeatherBox"].ToolTip = w != null ? w.Error : "Getting your location and the weather...";
                return;
            }
            string[] desc = WeatherService.Describe(w.Code, w.IsDay);
            T("WeatherIcon").Text = desc[0];
            T("OutTempText").Text = F(w.TempC, "0") + " " + Deg;
            T("OutDetailText").Text = "💧" + F(w.Humidity, "0") + "%";   // droplet = humidity; the place is in the tooltip
            _ui["WeatherBox"].ToolTip =
                desc[1] + ", " + F(w.TempC, "0.0") + " " + Deg + " (feels like " + F(w.FeelsLikeC, "0.0") + " " + Deg + "), humidity " + F(w.Humidity, "0") + "%\n" +
                (w.Place != null ? w.Place + (string.IsNullOrEmpty(w.Region) ? "" : ", " + w.Region) + "\n" : "") +
                "Location: " + w.LocationSource + "\n" +
                "Weather: Open-Meteo, nearest grid point · updated " + w.Updated.ToString("HH:mm") + " (every 15 min)" +
                (w.Error != null ? "\nLast refresh failed: " + w.Error : "");
        }

        static string Minutes(TimeSpan t)
        {
            return t.TotalMinutes >= 1 ? ((int)t.TotalMinutes) + " min" : ((int)t.TotalSeconds) + " s";
        }

        void UpdateLoad(Snapshot d)
        {
            // collapsed: load %
            if (d.CpuLoad.HasValue)
            {
                double l = d.CpuLoad.Value;
                T("LoadText").Text = F(l, "0") + "%";
                T("LoadText").Foreground = TextBrush(LoadColor(l));
            }

            // collapsed: throttling status over the last 30 s; expanded: reasons and how it's detected
            TextBlock th = T("ThrottleText");
            if (d.ThrottleSource == null)
            {
                th.Text = ""; T("ThrottleDetail").Text = "Throttling: can't be detected here (needs admin, PawnIO and an Intel CPU or LibreHardwareMonitor's temperature limit).";
            }
            else
            {
                if (d.ThrottleThermalPct > 0) { th.Text = "⚠ Thermal throttling " + F(d.ThrottleThermalPct, "0") + "%"; th.Foreground = TextBrush(Red); }
                else if (d.ThrottlePowerPct > 0) { th.Text = "⚠ Power-limited " + F(d.ThrottlePowerPct, "0") + "%"; th.Foreground = TextBrush(Amber); }
                else { th.Text = "✓ Not throttling"; th.Foreground = TextBrush(Green); }
                T("ThrottleDetail").Text = (d.ThrottleReasons != null
                        ? "Throttled in the last 30 s: " + d.ThrottleReasons + " (thermal " + F(d.ThrottleThermalPct, "0") + "%, power " + F(d.ThrottlePowerPct, "0") + "% of the time)"
                        : "No throttling in the last 30 s") +
                    "\nDetected from: " + d.ThrottleSource;
            }
            T("ThrottleText").ToolTip = "Share of the last 30 seconds the CPU was held below its requested speed";

            // collapsed: warning for apps that keep the CPU busy
            var flag = T("FlagText");
            if (d.FlaggedApps.Length > 0)
            {
                AppCpu a = d.FlaggedApps[0];
                flag.Text = "⚠ " + a.Name + " high CPU " + Minutes(a.HighFor) + " · " + F(a.AvgPercent, "0") + "%" +
                            (d.FlaggedApps.Length > 1 ? "  +" + (d.FlaggedApps.Length - 1) + " more" : "");
                flag.ToolTip = string.Join("\n", d.FlaggedApps.Select(x => x.Name + ": high for " + Minutes(x.HighFor) + ", 2-min average " + F(x.AvgPercent, "0") + "% of the CPU"));
                flag.Visibility = Visibility.Visible;
            }
            else flag.Visibility = Visibility.Collapsed;

            // expanded: top CPU users (name, % of the whole CPU), flagged apps marked
            var list = (StackPanel)_ui["TopCpuList"];
            while (list.Children.Count < 5)
            {
                var row = new DockPanel { Margin = new Thickness(0, 1, 0, 1), LastChildFill = true };
                var pct = new TextBlock { FontSize = 10.5, Opacity = 0.85, Margin = new Thickness(6, 0, 0, 0) };
                DockPanel.SetDock(pct, Dock.Right);
                row.Children.Add(pct);
                row.Children.Add(new TextBlock { FontSize = 10.5, TextTrimming = TextTrimming.CharacterEllipsis });
                list.Children.Add(row);
            }
            // show flagged apps even if they aren't in the top 5 right now
            var rows = d.TopCpu.Concat(d.FlaggedApps.Where(f => !d.TopCpu.Any(t => t.Name == f.Name))).Take(5).ToArray();
            for (int i = 0; i < 5; i++)
            {
                var row = (DockPanel)list.Children[i];
                if (i >= rows.Length) { row.Visibility = Visibility.Collapsed; continue; }
                row.Visibility = Visibility.Visible;
                AppCpu a = rows[i];
                var pct = (TextBlock)row.Children[0]; var name = (TextBlock)row.Children[1];
                // svchost only hosts Windows services: name the busiest one instead of the process count
                name.Text = (a.Flagged ? "⚠ " : (i + 1) + ". ") + a.Name +
                            (a.MainDetail != null ? ": " + a.MainDetail : (a.Count > 1 ? "  (x" + a.Count + ")" : ""));
                name.ClearValue(TextBlock.ForegroundProperty);
                string svcTip = a.Detail != null ? "Windows services in svchost using the CPU: " + a.Detail : null;
                if (a.Flagged) { name.Foreground = TextBrush(Amber); row.ToolTip = "High CPU for " + Minutes(a.HighFor) + ", 2-min average " + F(a.AvgPercent, "0") + "%" + (svcTip != null ? "\n" + svcTip : ""); }
                else row.ToolTip = svcTip;
                pct.Text = F(a.Percent, a.Percent < 10 ? "0.0" : "0") + "%";
                pct.Foreground = (Brush)Resources["Fg"];
            }
        }

        void UpdateCores(Snapshot d)
        {
            var grid = (UniformGrid)_ui["CoreGrid"];
            if (grid.Children.Count != d.Cores.Length)
            {
                grid.Children.Clear();
                grid.Columns = Math.Min(4, Math.Max(1, d.Cores.Length));
                foreach (var kv in d.Cores)
                {
                    var cell = new StackPanel { Margin = new Thickness(0, 0, 4, 2) };
                    cell.Children.Add(new TextBlock { FontSize = 9, Opacity = 0.6 });
                    cell.Children.Add(new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold });
                    grid.Children.Add(cell);
                }
            }
            for (int i = 0; i < d.Cores.Length; i++)
            {
                var cell = (StackPanel)grid.Children[i];
                ((TextBlock)cell.Children[0]).Text = "Core " + d.Cores[i].Key;
                var v = (TextBlock)cell.Children[1];
                v.Text = F(d.Cores[i].Value, "0") + "°";
                v.Foreground = TextBrush(CpuColor(d.Cores[i].Value));
            }
        }

        void UpdateMemory(Snapshot d)
        {
            SetBar(d.RamUsedGB, d.RamTotalGB, T("RamText"), _ui["RamTrack"], (Border)_ui["RamFill"]);
            SetBar(d.DiskUsedGB, d.DiskTotalGB, T("DiskText"), _ui["DiskTrack"], (Border)_ui["DiskFill"]);
            for (int i = 0; i < 3; i++)
            {
                TextBlock name = T("Top" + (i + 1) + "Name"), val = T("Top" + (i + 1) + "Val");
                if (i < d.TopApps.Length)
                {
                    AppMem a = d.TopApps[i];
                    name.Text = (i + 1) + ". " + a.Name + (a.Count > 1 ? "  (x" + a.Count + ")" : "");
                    val.Text = a.Bytes >= 1073741824 ? F(a.Bytes / 1073741824.0, "0.00") + " GB" : F(a.Bytes / 1048576.0, "0") + " MB";
                }
                else { name.Text = ""; val.Text = ""; }
            }
            if (d.DiskName != null) T("DiskLabel").Text = "Storage (" + d.DiskName + ")";
        }

        static void SetBar(double used, double total, TextBlock text, FrameworkElement track, Border fill)
        {
            if (total <= 0) return;
            double frac = Math.Max(0.0, Math.Min(1.0, used / total));
            text.Text = F(used, "0.0") + " / " + F(total, "0") + " GB  (" + F(100 * frac, "0") + "%)";
            fill.Width = frac * track.ActualWidth;
            Color col = frac < 0.6 ? Green : frac < 0.8 ? Mix(Green, Amber, (frac - 0.6) / 0.2, 255) : Mix(Amber, Red, (frac - 0.8) / 0.15, 255);
            fill.Background = new SolidColorBrush(col);
        }

        void UpdatePower(Snapshot d)
        {
            if (!d.BatteryOk) return;   // no battery (or it could not be read): the battery card is hidden

            // collapsed line: charge % with a level bar, and the power state
            if (d.Percent.HasValue)
            {
                double pct = d.Percent.Value;
                T("BatPctText").Text = F(pct, "0") + "%";
                var lvl = (Border)_ui["BatLevelFill"];
                lvl.Width = pct / 100 * _ui["BatLevelTrack"].ActualWidth;
                lvl.Background = new SolidColorBrush(pct <= 15 ? Red : pct <= 30 ? Amber : Green);
            }
            double amps, watts;
            TextBlock hdr = T("PwrHeader");
            if (d.Charging || (d.OnAC && d.ChargeW > 0)) { hdr.Text = "▲ Charging"; hdr.Foreground = _charge; amps = d.ChargeA; watts = d.ChargeW; }
            else if (d.OnAC) { hdr.Text = "⚡ Plugged in · not charging"; hdr.Foreground = _plugged; amps = 0; watts = 0; }
            else { hdr.Text = "▼ Discharging"; hdr.Foreground = _discharge; amps = d.DischargeA; watts = d.DischargeW; }

            // details: volts / amps / watts
            T("PwrV").Text = F(d.Voltage, "0.00");
            T("PwrA").Text = F(amps, "0.00");
            T("PwrW").Text = F(watts, "0.0");

            // details: how much the battery can hold now vs. its design (manufacturer-rated) capacity
            BatteryStatic info = d.BatteryInfo;
            if (info != null)
            {
                double h = info.HealthPct;
                T("BatHealthText").Text = F(h, "0.0") + "%";
                Color hc = h >= 80 ? Green : h >= 60 ? Amber : Red;
                T("BatHealthText").Foreground = TextBrush(hc);
                var hf = (Border)_ui["BatHealthFill"];
                hf.Width = Math.Min(1, h / 100) * _ui["BatHealthTrack"].ActualWidth;
                hf.Background = new SolidColorBrush(hc);
                string chem = info.Chemistry == "LiP" ? "lithium polymer" : info.Chemistry.StartsWith("LI", StringComparison.OrdinalIgnoreCase) ? "lithium-ion" : info.Chemistry;
                T("BatHealthDetail").Text = "holds " + F(info.FullWh, "0.0") + " Wh of its " + F(info.DesignWh, "0.0") + " Wh design" +
                                            (h > 100 ? " (above rating: normal for a healthy battery)" : "") +
                                            (string.IsNullOrEmpty(chem) ? "" : "  ·  " + chem) +
                                            "  ·  " + (info.Cycles.HasValue ? info.Cycles.Value + " cycles" : "cycle count not reported");
            }
            else { T("BatHealthText").Text = "n/a"; T("BatHealthDetail").Text = "this battery does not report its design capacity"; }
        }

        // ---------------- chart legend: one entry per line, click to hide / show it ----------------
        string _legendSig;
        static string Mbs(double v) { return Calc.MBs(v); }
        bool Shown(string line) { return !_settings.IsHidden(line); }

        void UpdateLegend(Snapshot d)
        {
            // (key, label, swatch, available, dashed)
            var items = new List<Tuple<string, string, Brush, bool, bool>>
            {
                Tuple.Create("cpu", "CPU", (Brush)HeatLegendBrush(), true, false),
                Tuple.Create("load", "load", (Brush)_loadLine, true, false),
                Tuple.Create("bat", "bat", (Brush)_batLine, d.BatTemp.HasValue, false),
                Tuple.Create("disk", "disk", (Brush)_diskLine, d.DiskTemp.HasValue, false),
                Tuple.Create("read", "read", (Brush)_ioLine, d.DiskReadMBs.HasValue, false),
                Tuple.Create("write", "write", (Brush)_ioLine, d.DiskReadMBs.HasValue, true),
            };
            string sig = _light + "|" + _settings.ChartHidden + "|" + string.Join(",", items.Where(i => i.Item4).Select(i => i.Item1));
            if (sig == _legendSig) return;
            _legendSig = sig;
            var panel = (WrapPanel)_ui["Legend"];
            panel.Children.Clear();
            foreach (var it in items.Where(i => i.Item4))
            {
                string key = it.Item1; bool on = Shown(key);
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 9, 1), Background = Brushes.Transparent,
                                           Cursor = Cursors.Hand, Opacity = on ? 1 : 0.4,
                                           ToolTip = (on ? "Hide " : "Show ") + LineName(key) + " on the chart" };
                if (it.Item5)
                    row.Children.Add(new Line { X1 = 0, Y1 = 1.5, X2 = 12, Y2 = 1.5, Stroke = it.Item3, StrokeThickness = 2.5, StrokeDashArray = new DoubleCollection { 1.6, 1 },
                                                Width = 12, Height = 3, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
                else
                    row.Children.Add(new Rectangle { Width = 12, Height = 3, RadiusX = 1, RadiusY = 1, Fill = it.Item3, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
                var label = new TextBlock { Text = it.Item2, FontSize = 10, Opacity = 0.8 };
                if (!on) label.TextDecorations = TextDecorations.Strikethrough;
                row.Children.Add(label);
                row.MouseLeftButtonDown += (s2, e2) =>
                {
                    e2.Handled = true;   // a click, not the start of dragging the widget
                    _settings.SetHidden(key, Shown(key));
                    SaveSettings();
                    _legendSig = null;
                    if (_last != null) { UpdateLegend(_last); UpdatePlot(_last); }
                };
                panel.Children.Add(row);
            }
        }

        static string LineName(string key)
        {
            switch (key)
            {
                case "cpu": return "CPU temperature"; case "load": return "CPU load"; case "bat": return "battery temperature";
                case "disk": return "disk temperature"; case "read": return "disk read speed"; case "write": return "disk write speed";
            }
            return key;
        }

        Brush HeatLegendBrush()
        {
            var b = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
            b.GradientStops.Add(new GradientStop(Color.FromRgb(0x2E, 0xCC, 0x71), 0));
            b.GradientStops.Add(new GradientStop(Color.FromRgb(0xF3, 0x9C, 0x12), 0.5));
            b.GradientStops.Add(new GradientStop(Color.FromRgb(0xE7, 0x4C, 0x3C), 1));
            return b;
        }

        // ---------------- plot: last 5 min, one point per 5 s step ----------------
        // CPU = heat-coloured line with shading, battery = theme-blue line; hover shows the nearest point
        void UpdatePlot(Snapshot d)
        {
            var cv = (Canvas)_ui["Plot"];
            double W = cv.ActualWidth, H = cv.ActualHeight;
            if (W <= 0 || H <= 0) return;
            cv.Children.Clear();
            const double L = 26, R = 28, Tp = 6, Bm = 14;   // right margin holds the CPU load axis (0-100 %)
            double pw = W - L - R, ph = H - Tp - Bm;
            double span = Sampler.StepSec * Sampler.PlotPoints;
            DateTime now = DateTime.Now;
            Brush fg = (Brush)Resources["Fg"];

            var hist = d.History.Where(p => (now - p.T).TotalSeconds <= span).ToList();
            bool vCpu = Shown("cpu"), vLoad = Shown("load"), vBat = Shown("bat"), vDisk = Shown("disk"), vRead = Shown("read"), vWrite = Shown("write");
            var cpu = new List<Point>(); var bat = new List<Point>(); var load = new List<Point>(); var disk = new List<Point>();   // (age seconds, value)
            var rd = new List<Point>(); var wr = new List<Point>();
            foreach (HistPoint p in hist)
            {
                double age = (now - p.T).TotalSeconds;
                if (vCpu && p.Cpu.HasValue) cpu.Add(new Point(age, p.Cpu.Value));
                if (vBat && p.Bat.HasValue) bat.Add(new Point(age, p.Bat.Value));
                if (vLoad && p.Load.HasValue) load.Add(new Point(age, p.Load.Value));
                if (vDisk && p.Disk.HasValue) disk.Add(new Point(age, p.Disk.Value));
                if (vRead && p.DiskRead.HasValue) rd.Add(new Point(age, p.DiskRead.Value));
                if (vWrite && p.DiskWrite.HasValue) wr.Add(new Point(age, p.DiskWrite.Value));
            }
            if (vLoad && load.Count == 0 && d.CpuLoad.HasValue) load.Add(new Point(0, d.CpuLoad.Value));
            if (vDisk && disk.Count == 0 && d.DiskTemp.HasValue) disk.Add(new Point(0, d.DiskTemp.Value));
            if (vCpu && cpu.Count == 0 && d.CpuTemp.HasValue) cpu.Add(new Point(0, d.CpuTemp.Value));   // before the first step: a dot at "now"
            if (vBat && bat.Count == 0 && d.BatTemp.HasValue) bat.Add(new Point(0, d.BatTemp.Value));
            if (vRead && rd.Count == 0 && d.DiskReadAvg.HasValue) rd.Add(new Point(0, d.DiskReadAvg.Value));
            if (vWrite && wr.Count == 0 && d.DiskWriteAvg.HasValue) wr.Add(new Point(0, d.DiskWriteAvg.Value));

            // disk speed has its own scale (MB/s, rounded up to a tidy number); it uses the right axis when load is hidden
            double ioMax = Calc.NiceMax(rd.Concat(wr).Select(p => p.Y).DefaultIfEmpty(0).Max());
            bool showIo = rd.Count > 0 || wr.Count > 0;

            // y range covers both lines, snapped to 5 degrees, at least 20 degrees tall
            var vals = cpu.Concat(bat).Concat(disk).Select(p => p.Y).ToList();   // all shown temperatures share the left axis
            double mn = vals.Count > 0 ? vals.Min() : 40, mx = vals.Count > 0 ? vals.Max() : 60;
            double lo = Math.Floor((mn - 3) / 5.0) * 5, hi = Math.Ceiling((mx + 3) / 5.0) * 5;
            if (hi - lo < 20) { double mid = (hi + lo) / 2; lo = Math.Floor((mid - 10) / 5.0) * 5; hi = lo + 20; }
            double step = hi - lo <= 30 ? 10 : hi - lo <= 60 ? 20 : 25;
            Func<double, double> yOf = c => Tp + ph * (1 - (c - lo) / (hi - lo));
            Func<double, double> xOf = age => L + pw * (1 - age / span);
            Func<double, double> yLoad = pct => Tp + ph * (1 - Math.Max(0, Math.Min(100, pct)) / 100);   // second y axis: CPU load %
            Func<double, double> yIo = v => Tp + ph * (1 - Math.Max(0, Math.Min(ioMax, v)) / ioMax);      // disk speed, MB/s

            // right axis: CPU load 0 / 50 / 100 % in the load colour; or disk speed when load is hidden
            if (vLoad || !showIo)
                foreach (double pct in new double[] { 0, 50, 100 })
                {
                    var t = new TextBlock { Text = F(pct, "0") + "%", FontSize = 9, Opacity = vLoad ? 0.75 : 0.3, Foreground = _loadLine, IsHitTestVisible = false };
                    Canvas.SetLeft(t, W - R + 3); Canvas.SetTop(t, yLoad(pct) - 7);
                    cv.Children.Add(t);
                }
            else
                foreach (double v in new[] { 0, ioMax / 2, ioMax })
                {
                    var t = new TextBlock { Text = Mbs(v), FontSize = 9, Opacity = 0.8, Foreground = _ioLine, IsHitTestVisible = false, ToolTip = "disk speed, MB/s" };
                    Canvas.SetLeft(t, W - R + 3); Canvas.SetTop(t, yIo(v) - 7);
                    cv.Children.Add(t);
                }
            if (showIo && vLoad)   // both on the right: say what the disk speed scale is
            {
                var t = new TextBlock { Text = "disk " + Mbs(ioMax) + " MB/s at top", FontSize = 8.5, Opacity = 0.8, Foreground = _ioLine, IsHitTestVisible = false };
                Canvas.SetLeft(t, L + 3); Canvas.SetTop(t, Tp - 2);
                cv.Children.Add(t);
            }

            if (vals.Count > 0 || !showIo)
                for (double g = Math.Ceiling(lo / step) * step; g <= hi; g += step)
                {
                    double y = yOf(g);
                    AddLine(cv, L, W - R, y, y, fg, 0.15, false);
                    AddText(cv, g.ToString(Inv) + "°", 0, y - 7, fg);
                }
            else   // no temperature shown: grid lines on the disk-speed scale instead, no °C labels
                foreach (double v in new[] { 0, ioMax / 2, ioMax }) AddLine(cv, L, W - R, yIo(v), yIo(v), fg, 0.15, false);
            // CPU elevated / critical thresholds, dashed
            if (vCpu && _settings.CpuElevated > lo && _settings.CpuElevated < hi) AddLine(cv, L, W - R, yOf(_settings.CpuElevated), yOf(_settings.CpuElevated), new SolidColorBrush(Amber), 0.7, true);
            if (vCpu && _settings.CpuCritical > lo && _settings.CpuCritical < hi) AddLine(cv, L, W - R, yOf(_settings.CpuCritical), yOf(_settings.CpuCritical), new SolidColorBrush(Red), 0.7, true);
            AddText(cv, "-5m", L - 2, Tp + ph + 1, fg);
            AddText(cv, "-2.5m", xOf(span / 2) - 12, Tp + ph + 1, fg);
            AddText(cv, "now", W - R - 18, Tp + ph + 1, fg);

            double yTop = yOf(hi), yBot = yOf(lo);
            // disk read (solid) and write (dashed): drawn first, underneath everything
            foreach (var io in new[] { Tuple.Create(rd, false), Tuple.Create(wr, true) })
            {
                if (io.Item1.Count == 0) continue;
                var P = io.Item1.Select(p => new Point(xOf(p.X), yIo(p.Y))).ToList();
                if (P.Count >= 2)
                {
                    var path = new ShapePath { Data = Geometry.Parse(Spline(P, Tp, Tp + ph)), Stroke = _ioLine, StrokeThickness = 1.4,
                                               StrokeLineJoin = PenLineJoin.Round, Opacity = 0.9, IsHitTestVisible = false };
                    if (io.Item2) path.StrokeDashArray = new DoubleCollection { 3, 2 };
                    cv.Children.Add(path);
                }
                if (!_hover.HasValue) AddDot(cv, P[P.Count - 1], _ioLine.Color, fg);
            }
            // CPU load (right axis): drawn first so the temperature lines stay on top
            if (load.Count > 0)
            {
                var P = load.Select(p => new Point(xOf(p.X), yLoad(p.Y))).ToList();
                if (P.Count >= 2)
                    cv.Children.Add(new ShapePath { Data = Geometry.Parse(Spline(P, Tp, Tp + ph)), Stroke = _loadLine, StrokeThickness = 1.5,
                                                    StrokeLineJoin = PenLineJoin.Round, Opacity = 0.9, IsHitTestVisible = false });
                if (!_hover.HasValue) AddDot(cv, P[P.Count - 1], _loadLine.Color, fg);
            }
            if (cpu.Count > 0)
            {
                var P = cpu.Select(p => new Point(xOf(p.X), yOf(p.Y))).ToList();
                if (P.Count >= 2)
                {
                    string line = Spline(P, Tp, Tp + ph);
                    cv.Children.Add(new ShapePath
                    {
                        Data = Geometry.Parse(line + " L " + F(P[P.Count - 1].X, "0.##") + "," + F(Tp + ph, "0.##") +
                                              " L " + F(P[0].X, "0.##") + "," + F(Tp + ph, "0.##") + " Z"),
                        Fill = HeatBrush(lo, hi, yTop, yBot, 0x60, 0x06)
                    });
                    cv.Children.Add(new ShapePath { Data = Geometry.Parse(line), Stroke = HeatBrush(lo, hi, yTop, yBot, 0xFF, 0xFF), StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round });
                }
                if (!_hover.HasValue) AddDot(cv, P[P.Count - 1], CpuColor(cpu[cpu.Count - 1].Y), fg);
            }
            if (bat.Count > 0)
            {
                var P = bat.Select(p => new Point(xOf(p.X), yOf(p.Y))).ToList();
                if (P.Count >= 2)
                    cv.Children.Add(new ShapePath { Data = Geometry.Parse(Spline(P, Tp, Tp + ph)), Stroke = _batLine, StrokeThickness = 1.8, StrokeLineJoin = PenLineJoin.Round });
                if (!_hover.HasValue) AddDot(cv, P[P.Count - 1], _batLine.Color, fg);
            }

            // disk (SSD) temperature: theme pink line on the temperature axis
            if (disk.Count > 0)
            {
                var P = disk.Select(p => new Point(xOf(p.X), yOf(p.Y))).ToList();
                if (P.Count >= 2)
                    cv.Children.Add(new ShapePath { Data = Geometry.Parse(Spline(P, Tp, Tp + ph)), Stroke = _diskLine, StrokeThickness = 1.6,
                                                    StrokeLineJoin = PenLineJoin.Round, IsHitTestVisible = false });
                if (!_hover.HasValue) AddDot(cv, P[P.Count - 1], _diskLine.Color, fg);
            }

            // hover: nearest 5 s point -> guide line, highlighted dots and a label with the time and values
            if (_hover.HasValue && hist.Count > 0)
            {
                HistPoint best = hist.OrderBy(p => Math.Abs(xOf((now - p.T).TotalSeconds) - _hover.Value.X)).First();
                double x = xOf((now - best.T).TotalSeconds);
                AddLine(cv, x, x, Tp, Tp + ph, fg, 0.35, true);
                if (vCpu && best.Cpu.HasValue) AddDot(cv, new Point(x, yOf(best.Cpu.Value)), CpuColor(best.Cpu.Value), fg);
                if (vBat && best.Bat.HasValue) AddDot(cv, new Point(x, yOf(best.Bat.Value)), _batLine.Color, fg);
                if (vDisk && best.Disk.HasValue) AddDot(cv, new Point(x, yOf(best.Disk.Value)), _diskLine.Color, fg);
                if (vLoad && best.Load.HasValue) AddDot(cv, new Point(x, yLoad(best.Load.Value)), _loadLine.Color, fg);
                if (vRead && best.DiskRead.HasValue) AddDot(cv, new Point(x, yIo(best.DiskRead.Value)), _ioLine.Color, fg);
                if (vWrite && best.DiskWrite.HasValue) AddDot(cv, new Point(x, yIo(best.DiskWrite.Value)), _ioLine.Color, fg);

                var box = new StackPanel();
                box.Children.Add(new TextBlock { Text = best.T.ToString("HH:mm:ss"), FontSize = 9.5, FontWeight = FontWeights.SemiBold, Foreground = fg });
                if (vCpu && best.Cpu.HasValue)
                    box.Children.Add(new TextBlock { Text = "CPU  " + F(best.Cpu.Value, "0.0") + " " + Deg, FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = TextBrush(CpuColor(best.Cpu.Value)) });
                if (vBat && best.Bat.HasValue)
                    box.Children.Add(new TextBlock { Text = "Battery  " + F(best.Bat.Value, "0.0") + " " + Deg, FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = TextBrush(BatColor(best.Bat.Value)) });
                if (vDisk && best.Disk.HasValue)
                    box.Children.Add(new TextBlock { Text = "Disk  " + F(best.Disk.Value, "0") + " " + Deg, FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = TextBrush(DiskColor(best.Disk.Value)) });
                if ((vRead || vWrite) && best.DiskRead.HasValue)
                    box.Children.Add(new TextBlock { Text = (vRead ? "Read " + Mbs(best.DiskRead.Value) : "") + (vRead && vWrite ? "  " : "") +
                                                            (vWrite ? "Write " + Mbs(best.DiskWrite ?? 0) : "") + " MB/s",
                                                     FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = _ioLine });
                // what was running: total CPU load and the busiest app at that moment
                if (vLoad && best.Load.HasValue)
                    box.Children.Add(new TextBlock { Text = "Load  " + F(best.Load.Value, "0") + "%", FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = _loadLine });
                if (best.Throttle != null)
                    box.Children.Add(new TextBlock { Text = "⚠ " + (best.Throttle == "thermal" ? "Thermal throttling" : "Power-limited"), FontSize = 9.5, FontWeight = FontWeights.SemiBold,
                                                     Foreground = TextBrush(best.Throttle == "thermal" ? Red : Amber) });
                if (best.TopApp != null)
                    box.Children.Add(new TextBlock { Text = "Top: " + best.TopApp + "  " + F(best.TopAppPct, best.TopAppPct < 10 ? "0.0" : "0") + "%", FontSize = 9.5, Opacity = 0.8, Foreground = fg,
                                                     MaxWidth = 150, TextTrimming = TextTrimming.CharacterEllipsis });
                var tip = new Border
                {
                    Child = box, Padding = new Thickness(6, 3, 6, 3), CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1),
                    Background = new SolidColorBrush(_light ? Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xF0, 0x2B, 0x2B, 0x2B)),
                    BorderBrush = new SolidColorBrush(_light ? Color.FromArgb(0x30, 0, 0, 0) : Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF))
                };
                tip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                double tx = x + 8 + tip.DesiredSize.Width <= W ? x + 8 : x - 8 - tip.DesiredSize.Width;
                Canvas.SetLeft(tip, Math.Max(0, tx)); Canvas.SetTop(tip, Tp);
                cv.Children.Add(tip);
            }
        }

        // Catmull-Rom spline through the points, written as cubic Beziers (control points clamped to the plot)
        static string Spline(List<Point> P, double top, double bottom)
        {
            int n = P.Count;
            var sb = new StringBuilder("M " + F(P[0].X, "0.##") + "," + F(P[0].Y, "0.##"));
            for (int i = 0; i < n - 1; i++)
            {
                Point p0 = P[Math.Max(i - 1, 0)], p1 = P[i], p2 = P[i + 1], p3 = P[Math.Min(i + 2, n - 1)];
                double c1x = p1.X + (p2.X - p0.X) / 6, c1y = Math.Max(top, Math.Min(bottom, p1.Y + (p2.Y - p0.Y) / 6));
                double c2x = p2.X - (p3.X - p1.X) / 6, c2y = Math.Max(top, Math.Min(bottom, p2.Y - (p3.Y - p1.Y) / 6));
                sb.Append(" C " + F(c1x, "0.##") + "," + F(c1y, "0.##") + " " + F(c2x, "0.##") + "," + F(c2y, "0.##") + " " + F(p2.X, "0.##") + "," + F(p2.Y, "0.##"));
            }
            return sb.ToString();
        }

        // vertical brush whose colour at each height is the CPU heat colour of that temperature
        Brush HeatBrush(double lo, double hi, double yTop, double yBottom, byte alphaTop, byte alphaBottom)
        {
            var b = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, StartPoint = new Point(0, yTop), EndPoint = new Point(0, yBottom) };
            for (int k = 0; k <= 6; k++)
            {
                double f = k / 6.0;
                b.GradientStops.Add(new GradientStop(HeatColor(hi - f * (hi - lo), _settings.CpuElevated, _settings.CpuCritical,
                                                               (byte)(alphaTop + (alphaBottom - alphaTop) * f)), f));
            }
            return b;
        }

        static void AddLine(Canvas cv, double x1, double x2, double y1, double y2, Brush stroke, double opacity, bool dashed)
        {
            var ln = new Line { X1 = x1, X2 = x2, Y1 = y1, Y2 = y2, Stroke = stroke, StrokeThickness = 1, Opacity = opacity, IsHitTestVisible = false };
            if (dashed) ln.StrokeDashArray = new DoubleCollection(new double[] { 3, 3 });
            cv.Children.Add(ln);
        }
        static void AddText(Canvas cv, string text, double x, double y, Brush fg)
        {
            var tb = new TextBlock { Text = text, FontSize = 9, Opacity = 0.55, Foreground = fg, IsHitTestVisible = false };
            Canvas.SetLeft(tb, x); Canvas.SetTop(tb, y);
            cv.Children.Add(tb);
        }
        static void AddDot(Canvas cv, Point pt, Color fill, Brush stroke)
        {
            var dot = new Ellipse { Width = 7, Height = 7, Fill = new SolidColorBrush(fill), Stroke = stroke, StrokeThickness = 1.2, IsHitTestVisible = false };
            Canvas.SetLeft(dot, pt.X - 3.5); Canvas.SetTop(dot, pt.Y - 3.5);
            cv.Children.Add(dot);
        }

        // ---------------- --test: write the state and pictures of the card, for automated checks ----------------
        void WriteTestOutput()
        {
            try
            {
                Directory.CreateDirectory(_testDir);
                Snapshot d = _sampler.Latest;
                var sb = new StringBuilder();
                sb.AppendLine("header=" + T("ClockText").Text + " | " + T("DateText").Text + " | " + T("WeatherIcon").Text + " " + T("OutTempText").Text + " | " + T("OutDetailText").Text);
                sb.AppendLine("weather tooltip=" + (_ui["WeatherBox"].ToolTip ?? "").ToString().Replace("\n", " | "));
                sb.AppendLine("cpu=" + T("CpuTempText").Text + " " + T("CpuStatus").Text);
                sb.AppendLine("cores=" + (d == null ? "" : string.Join("  ", d.Cores.Select(kv => kv.Key + ":" + F(kv.Value, "0")))));
                sb.AppendLine("battery=" + (d != null && d.BatTemp.HasValue ? T("BatTempText").Text + " " + T("BatStatus").Text : "hidden") +
                              " | source=" + (d == null ? "" : d.BatSource));
                sb.AppendLine("note=" + (_ui["CpuNote"].Visibility == Visibility.Visible ? T("CpuNote").Text : ""));
                sb.AppendLine("throttle=" + T("ThrottleText").Text + " | " + T("ThrottleDetail").Text.Replace("\n", " | "));
                sb.AppendLine("cpu detail=" + T("CpuDetail").Text);
                sb.AppendLine("flag=" + (_ui["FlagText"].Visibility == Visibility.Visible ? T("FlagText").Text : "(none)"));
                sb.AppendLine("load=" + T("LoadText").Text + " topcpu=" + (d == null ? "" : string.Join("  ", d.TopCpu.Select(a => a.Name + (a.Count > 1 ? "(x" + a.Count + ")" : "") + " " + F(a.Percent, "0.0") + "%" + (a.Detail != null ? " [" + a.Detail + "]" : "")))));
                if (d != null && d.History.Length > 0)
                {
                    HistPoint h = d.History[d.History.Length - 1];
                    sb.AppendLine("last point: load=" + (h.Load.HasValue ? F(h.Load.Value, "0") : "-") + "% top=" + h.TopApp + " " + F(h.TopAppPct, "0.0") + "%");
                }
                sb.AppendLine("wifi=" + T("WifiNameText").Text + " | " + T("WifiSpeedText").Text + " " + T("WifiUnit").Text + " | " + T("WifiBars").Text +
                              " | " + T("WifiDownText").Text + " / " + T("WifiUpText").Text + " | " + T("WifiInfo").Text.Replace("\n", " | ") +
                              " | card " + _ui["WifiCard"].Visibility);
                sb.AppendLine("battery card=" + T("BatPctText").Text + " " + T("PwrHeader").Text + " | health=" + T("BatHealthText").Text + " | " + T("BatHealthDetail").Text);
                sb.AppendLine("power=" + T("PwrHeader").Text + " " + T("PwrV").Text + "V " + T("PwrA").Text + "A " + T("PwrW").Text + "W");
                sb.AppendLine("thresholds=cpu " + _settings.CpuElevated + "/" + _settings.CpuCritical + " battery " + _settings.BatElevated + "/" + _settings.BatCritical +
                              " load " + _settings.LoadElevated + "/" + _settings.LoadCritical + " | layout=" + (_settings.Horizontal ? "horizontal" : "vertical"));
                if (d != null)
                {
                    sb.AppendLine("history=" + d.History.Length + " points; gaps=" + string.Join(",",
                        Enumerable.Range(1, Math.Max(0, d.History.Length - 1)).Select(i => F((d.History[i].T - d.History[i - 1].T).TotalSeconds, "0"))));
                    sb.AppendLine("admin=" + d.IsAdmin + " pawnio=" + d.PawnIoInstalled + " ec=" + d.HasEc + " libErr=" + d.LibErr + " ecErr=" + d.EcErr);
                }
                // critical alerts: how many fired, what the last one said, and the click -> on top -> hide behaviour
                sb.AppendLine("alerts=" + _alertCount + " popupOpen=" + (_popup != null && !_popup.IsClosing) +
                              (_popup != null ? " popup at " + F(_popup.Left, "0") + "," + F(_popup.Top, "0") + " " + F(_popup.ActualWidth, "0") + "x" + F(_popup.ActualHeight, "0") +
                                                " topmost=" + _popup.Topmost + " " + _popup.Status + " now=" + DateTime.Now.ToString("HH:mm:ss") +
                                                " | work area " + SystemParameters.WorkArea : ""));
                if (_lastAlertText != null) sb.AppendLine("alert text=" + _lastAlertText.Replace("\n", " || "));
                _miTop.IsChecked = false; Topmost = false; _pinnedByAlert = false;   // user had "Always on top" off
                OpenFromAlert();
                string afterClick = "topmost=" + Topmost + " menu=" + _miTop.IsChecked + " visible=" + IsVisible;
                HideWidget();
                string afterHide = "topmost=" + Topmost + " menu=" + _miTop.IsChecked + " visible=" + IsVisible;
                OpenFromAlert();
                _miTop.IsChecked = false; Topmost = false; _pinnedByAlert = false;   // = the user unticking it in the menu
                HideWidget();
                string afterUntick = "topmost=" + Topmost + " menu=" + _miTop.IsChecked;
                sb.AppendLine("pin test: after click " + afterClick + " | after hide " + afterHide + " | untick then hide " + afterUntick);
                ShowWidget();
                sb.AppendLine("--- battery detection log:");
                sb.Append(_sampler.BatteryProbeLog);
                File.WriteAllText(System.IO.Path.Combine(_testDir, "state.txt"), sb.ToString());

                SaveCard("card.png");
                Func<string> geo = () =>
                {
                    Rect w = WorkArea();
                    bool inside = Left >= w.Left - 0.5 && Top >= w.Top - 0.5 && Left + ActualWidth <= w.Right + 0.5 && Top + ActualHeight <= w.Bottom + 0.5;
                    return "window=" + F(Left, "0") + "," + F(Top, "0") + " " + F(ActualWidth, "0") + "x" + F(ActualHeight, "0") +
                           " | work area=" + F(w.Left, "0") + "," + F(w.Top, "0") + " " + F(w.Width, "0") + "x" + F(w.Height, "0") +
                           " | inside=" + inside + " | columns=" + Math.Round((ActualWidth - 20 + 8) / _flow.ItemWidth);
                };
                File.AppendAllText(System.IO.Path.Combine(_testDir, "geometry.txt"), "collapsed: " + geo() + "\r\n");
                // second picture: cores unfolded and the mouse hovering over the middle of the plot
                Toggle("CoreBox", T("CpuChevron"), "");
                Toggle("BatDetail", T("BatChevron"), "");
                UpdateLayout();
                if (d != null) UpdatePower(d);   // bars need the unfolded widths
                UpdateLayout();
                var plot = _ui["Plot"];
                _hover = new Point(plot.ActualWidth * 0.82, plot.ActualHeight / 2);
                if (d != null) UpdatePlot(d);
                UpdateLayout();
                Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.Background);   // let the resize settle
                File.AppendAllText(System.IO.Path.Combine(_testDir, "geometry.txt"), "unfolded:  " + geo() + "\r\n");
                // pushed off the screen: must come back inside
                Left = -400; Top = 5000; ClampToScreen();
                File.AppendAllText(System.IO.Path.Combine(_testDir, "geometry.txt"), "off-screen -> clamped: " + geo() + "\r\n");
                // dropped 15 px from the top-left corner: must snap to it (12 px gap)
                Rect wa2 = WorkArea(); Left = wa2.Left + 15; Top = wa2.Top + 15; SnapToEdges();
                File.AppendAllText(System.IO.Path.Combine(_testDir, "geometry.txt"), "near top-left -> snapped: " + geo() +
                                   " | anchors right=" + _anchorRight + " bottom=" + _anchorBottom + "\r\n");
                // dropped in the middle: no snapping
                Left = wa2.Left + wa2.Width / 2 - 100; Top = wa2.Top + 30; SnapToEdges();
                File.AppendAllText(System.IO.Path.Combine(_testDir, "geometry.txt"), "middle -> unchanged: " + geo() + "\r\n");
                SaveCard("card_hover.png");

                // chart with only the disk-speed lines (in memory only, never saved): toggles + MB/s right axis
                string hiddenBefore = _settings.ChartHidden;
                _settings.ChartHidden = "cpu,load,bat,disk";
                _ui["DiskDetail"].Visibility = Visibility.Visible; T("DiskChevron").Text = "▾";
                _legendSig = null;
                if (_last != null) { UpdateLegend(_last); UpdatePlot(_last); }
                UpdateLayout();
                SaveCard("card_io_only.png");

                // resized large with the memory card switched off (in memory only, never saved): wider cards,
                // taller chart, cards unfolded automatically; then back to the minimum size: folded again
                double w0 = _settings.CardWidth, h0 = _settings.PlotHeight; string hc0 = _settings.HiddenCards;
                _settings.ChartHidden = hiddenBefore; _legendSig = null;
                _settings.CardWidth = 380; _settings.PlotHeight = 220; _settings.HiddenCards = "mem";
                ApplySize(); if (_last != null) { ApplyCardVisibility(_last); UpdateLegend(_last); } UpdateLayout(); ClampToScreen(); UpdateLayout();
                _hover = null; Refresh(); UpdateLayout();
                var pc = (Canvas)_ui["Plot"];
                string plotInfo = " children=" + pc.Children.Count + " W=" + F(pc.ActualWidth, "0") + " H=" + F(pc.ActualHeight, "0") + " hist=" + (_last != null ? _last.History.Length : -1);
                SaveCard("card_large.png");
                string large = "large: window " + F(ActualWidth, "0") + "x" + F(ActualHeight, "0") + " plot " + F(_ui["Plot"].ActualWidth, "0") + "x" + F(_ui["Plot"].ActualHeight, "0") +
                               " unfolded cpu=" + (_ui["CoreBox"].Visibility == Visibility.Visible) + " disk=" + (_ui["DiskDetail"].Visibility == Visibility.Visible) +
                               " memCard=" + _ui["MemCard"].Visibility + " grip=" + _grip.HorizontalAlignment + "/" + _grip.VerticalAlignment + plotInfo;
                _settings.CardWidth = w0; _settings.PlotHeight = h0; _settings.HiddenCards = hc0;
                ApplySize(); if (_last != null) ApplyCardVisibility(_last); UpdateLayout();
                // simulated grip drag: 40 steps of 6 px outward then back; the anchored corner must not move
                {
                    UpdateLayout(); SnapToEdges(); UpdateLayout();
                    double right0 = Left + ActualWidth, bottom0 = Top + ActualHeight, left0 = Left, top0 = Top;
                    _fakeCursor = new Point(0, 0);
                    BeginResize();
                    double sx = _grip.HorizontalAlignment == HorizontalAlignment.Left ? -1 : 1, sy = _grip.VerticalAlignment == VerticalAlignment.Top ? -1 : 1;
                    var sw = System.Diagnostics.Stopwatch.StartNew(); double worst = 0, maxDrift = 0, tFrame = 0, tLayout = 0, tPlot = 0; int steps = 0, atEdge = 0, offScreen = 0;
                    Rect waT = WorkArea();
                    for (int i = 1; i <= 80; i++)
                    {
                        int k = i <= 40 ? i : 80 - i;
                        _fakeCursor = new Point(sx * 6 * k, sy * 3 * k);
                        var t0 = sw.Elapsed.TotalMilliseconds;
                        ResizeFrame(null, EventArgs.Empty);
                        var t1 = sw.Elapsed.TotalMilliseconds; UpdateLayout(); var t2 = sw.Elapsed.TotalMilliseconds;
                        tFrame += t1 - t0; tLayout += t2 - t1;
                        if (_last != null) { var t3 = sw.Elapsed.TotalMilliseconds; UpdatePlot(_last); tPlot += sw.Elapsed.TotalMilliseconds - t3; }
                        worst = Math.Max(worst, t2 - t0); steps++;
                        // per direction: the anchored side must stay put, unless the side it grows toward has reached the
                        // screen edge (then the widget is kept on screen instead, which is intended)
                        double driftX = _anchorRight ? Math.Abs(Left + ActualWidth - right0) : Math.Abs(Left - left0);
                        double driftY = _anchorBottom ? Math.Abs(Top + ActualHeight - bottom0) : Math.Abs(Top - top0);
                        bool edgeX = _anchorRight ? Left <= waT.Left + Gap + 0.5 : Left + ActualWidth >= waT.Right - Gap - 0.5;
                        bool edgeY = _anchorBottom ? Top <= waT.Top + Gap + 0.5 : Top + ActualHeight >= waT.Bottom - Gap - 0.5;
                        if (edgeX) driftX = 0;
                        if (edgeY) driftY = 0;
                        if (edgeX || edgeY) atEdge++;
                        double drift = Math.Max(driftX, driftY);
                        if (Left < waT.Left - 0.5 || Top < waT.Top - 0.5 || Left + ActualWidth > waT.Right + 0.5 || Top + ActualHeight > waT.Bottom + 0.5) offScreen++;
                        if (k == 40) File.AppendAllText(System.IO.Path.Combine(_testDir, "geometry.txt"), "drag max: card " + F(_settings.CardWidth, "0") + " plot " + F(_settings.PlotHeight, "0") +
                                                        " window " + F(ActualWidth, "0") + "x" + F(ActualHeight, "0") + "\r\n");
                        maxDrift = Math.Max(maxDrift, drift);
                    }
                    _settings.CardWidth = w0; _settings.PlotHeight = h0;
                    _fakeCursor = null;
                    EndResize();
                    File.AppendAllText(System.IO.Path.Combine(_testDir, "geometry.txt"), "drag: " + steps + " steps, avg " + F(sw.Elapsed.TotalMilliseconds / steps, "0.0") +
                                       " ms, worst " + F(worst, "0.0") + " ms per step (resize+measure " + F(tFrame / steps, "0.0") + ", layout " + F(tLayout / steps, "0.0") + ", one chart redraw " + F(tPlot / steps, "0.0") + "; inside: apply " + F(_tApply / steps, "0.0") + " measure-to " + F(_tMeasure / steps, "0.0") + " move-to " + F(_tMove / steps, "0.0") + "); anchored corner moved at most " + F(maxDrift, "0.0") + " px (" + atEdge + " steps held at a screen edge, " + offScreen + " off screen); end card " + F(_settings.CardWidth, "0") + "\r\n");
                }
                File.AppendAllText(System.IO.Path.Combine(_testDir, "geometry.txt"), large + "\r\nback to minimum: window " + F(ActualWidth, "0") + "x" + F(ActualHeight, "0") +
                                   " unfolded cpu=" + (_ui["CoreBox"].Visibility == Visibility.Visible) + " memCard=" + _ui["MemCard"].Visibility + "\r\n");
                _settings.ChartHidden = hiddenBefore; _legendSig = null;
                if (_last != null) { UpdateLegend(_last); UpdatePlot(_last); }
                UpdateLayout();

                // horizontal layout (not saved): cards side by side, wrapping into a second row if wider than the screen
                bool wasHorizontal = _settings.Horizontal;
                _settings.Horizontal = true; ApplyLayout(); UpdateLayout();
                Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.Background);
                SnapToEdges(); UpdateLayout();
                File.AppendAllText(System.IO.Path.Combine(_testDir, "geometry.txt"), "horizontal: " + geo() + "\r\n");
                SaveCard("card_horizontal.png");
                _settings.Horizontal = wasHorizontal; ApplyLayout(); UpdateLayout();

                // third picture: the thresholds pop-up
                var dlg = new ThresholdsDialog(_settings, _light, _fallback) { Owner = this, ShowActivated = false };
                dlg.Show(); dlg.UpdateLayout();
                var content = (FrameworkElement)dlg.Content;
                var rtb = new RenderTargetBitmap((int)content.ActualWidth, (int)content.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                var dv = new DrawingVisual();
                using (DrawingContext dc = dv.RenderOpen())
                {
                    dc.DrawRectangle(dlg.Background, null, new Rect(0, 0, content.ActualWidth, content.ActualHeight));
                    dc.DrawRectangle(new VisualBrush(content), null, new Rect(0, 0, content.ActualWidth, content.ActualHeight));
                }
                rtb.Render(dv);
                var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
                using (var fs = File.Create(System.IO.Path.Combine(_testDir, "thresholds.png"))) enc.Save(fs);
                dlg.Close();
            }
            catch (Exception ex) { File.WriteAllText(System.IO.Path.Combine(_testDir, "state.txt"), "test output failed: " + ex); }
        }

        void SaveCard(string file)
        {
            var card = (FrameworkElement)_ui["Card"];
            var rtb = new RenderTargetBitmap((int)card.ActualWidth, (int)card.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(card);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var fs = File.Create(System.IO.Path.Combine(_testDir, file))) enc.Save(fs);
        }
    }
}
