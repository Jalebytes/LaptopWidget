// Pop-up for the temperature thresholds (right-click the widget -> "Temperature thresholds...").
using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;

namespace LaptopWidget
{
    public class ThresholdsDialog : Window
    {
        public Settings Result { get; private set; }
        readonly TextBox _cpuE, _cpuC, _batE, _batC, _loadE, _loadC, _diskE, _diskC;
        readonly Settings _current;   // every other setting is kept as it is
        readonly TextBlock _error;
        readonly bool _light;

        const string Xaml = @"
<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
        xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' Padding='18,14,18,14'>
  <StackPanel>
    <TextBlock Text='Thresholds' FontSize='15' FontWeight='SemiBold' Margin='0,0,0,4'/>
    <TextBlock Text='Temperatures in &#176;C, CPU load in %. Below ELEVATED shows NORMAL (green); ELEVATED is amber; CRITICAL is red and blinks.'
               FontSize='11' Opacity='0.7' TextWrapping='Wrap' Margin='0,0,0,12'/>
    <Grid>
      <Grid.ColumnDefinitions>
        <ColumnDefinition Width='*'/><ColumnDefinition Width='78'/><ColumnDefinition Width='78'/>
      </Grid.ColumnDefinitions>
      <Grid.RowDefinitions><RowDefinition/><RowDefinition/><RowDefinition/><RowDefinition/><RowDefinition/></Grid.RowDefinitions>
      <TextBlock Grid.Column='1' Text='ELEVATED' FontSize='10' FontWeight='SemiBold' Foreground='#F39C12' Margin='2,0,0,4'/>
      <TextBlock Grid.Column='2' Text='CRITICAL' FontSize='10' FontWeight='SemiBold' Foreground='#E74C3C' Margin='2,0,0,4'/>
      <TextBlock Grid.Row='1' Text='CPU (median of cores)' VerticalAlignment='Center' FontSize='12'/>
      <TextBox x:Name='CpuE' Grid.Row='1' Grid.Column='1' Margin='2,3' Padding='4,3'/>
      <TextBox x:Name='CpuC' Grid.Row='1' Grid.Column='2' Margin='2,3' Padding='4,3'/>
      <TextBlock Grid.Row='2' Text='Battery' VerticalAlignment='Center' FontSize='12'/>
      <TextBox x:Name='BatE' Grid.Row='2' Grid.Column='1' Margin='2,3' Padding='4,3'/>
      <TextBox x:Name='BatC' Grid.Row='2' Grid.Column='2' Margin='2,3' Padding='4,3'/>
      <TextBlock Grid.Row='3' Text='CPU load (%)' VerticalAlignment='Center' FontSize='12'/>
      <TextBox x:Name='LoadE' Grid.Row='3' Grid.Column='1' Margin='2,3' Padding='4,3'/>
      <TextBox x:Name='LoadC' Grid.Row='3' Grid.Column='2' Margin='2,3' Padding='4,3'/>
      <TextBlock Grid.Row='4' Text='Disk (SSD)' VerticalAlignment='Center' FontSize='12'/>
      <TextBox x:Name='DiskE' Grid.Row='4' Grid.Column='1' Margin='2,3' Padding='4,3'/>
      <TextBox x:Name='DiskC' Grid.Row='4' Grid.Column='2' Margin='2,3' Padding='4,3'/>
    </Grid>
    <TextBlock x:Name='Error' Foreground='#E74C3C' FontSize='11' TextWrapping='Wrap' Margin='0,8,0,0' Visibility='Collapsed'/>
    <DockPanel Margin='0,14,0,0' LastChildFill='False'>
      <Button x:Name='Reset' Content='Reset to defaults' Padding='10,4' DockPanel.Dock='Left'/>
      <Button x:Name='Save' Content='Save' Padding='18,4' IsDefault='True' DockPanel.Dock='Right' Margin='6,0,0,0'/>
      <Button x:Name='Cancel' Content='Cancel' Padding='12,4' IsCancel='True' DockPanel.Dock='Right'/>
    </DockPanel>
  </StackPanel>
</Border>";

        public ThresholdsDialog(Settings current, bool light, Color background)
        {
            _light = light;
            Title = "Laptop Widget - thresholds";
            Width = 380; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner; Topmost = true; ShowInTaskbar = false;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            Background = new SolidColorBrush(background);
            Foreground = light ? new SolidColorBrush(Color.FromRgb(0x1B, 0x1B, 0x1B)) : Brushes.White;

            var root = (Border)XamlReader.Parse(Xaml);
            Content = root;
            _cpuE = (TextBox)root.FindName("CpuE"); _cpuC = (TextBox)root.FindName("CpuC");
            _batE = (TextBox)root.FindName("BatE"); _batC = (TextBox)root.FindName("BatC");
            _loadE = (TextBox)root.FindName("LoadE"); _loadC = (TextBox)root.FindName("LoadC");
            _diskE = (TextBox)root.FindName("DiskE"); _diskC = (TextBox)root.FindName("DiskC");
            _current = current;
            _error = (TextBlock)root.FindName("Error");
            Fill(current);

            ((Button)root.FindName("Reset")).Click += (s, e) => Fill(new Settings());
            ((Button)root.FindName("Save")).Click += (s, e) => TrySave();
            // dark title bar to match the theme
            SourceInitialized += (s, e) => Native.SetDwm(new WindowInteropHelper(this).Handle, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, _light ? 0 : 1);
        }

        void Fill(Settings s)
        {
            var inv = CultureInfo.InvariantCulture;
            _cpuE.Text = s.CpuElevated.ToString(inv); _cpuC.Text = s.CpuCritical.ToString(inv);
            _batE.Text = s.BatElevated.ToString(inv); _batC.Text = s.BatCritical.ToString(inv);
            _loadE.Text = s.LoadElevated.ToString(inv); _loadC.Text = s.LoadCritical.ToString(inv);
            _diskE.Text = s.DiskElevated.ToString(inv); _diskC.Text = s.DiskCritical.ToString(inv);
            _error.Visibility = Visibility.Collapsed;
        }

        static bool Num(TextBox t, out double v)
        {
            return double.TryParse(t.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v);
        }

        void TrySave()
        {
            double ce, cc, be, bc, le, lc, de, dc;
            string err = null;
            if (!Num(_cpuE, out ce) || !Num(_cpuC, out cc) || !Num(_batE, out be) || !Num(_batC, out bc) || !Num(_loadE, out le) || !Num(_loadC, out lc) || !Num(_diskE, out de) || !Num(_diskC, out dc)) err = "Please enter numbers only.";
            else
            {
                var s = _current.Copy();
                s.CpuElevated = ce; s.CpuCritical = cc; s.BatElevated = be; s.BatCritical = bc; s.LoadElevated = le; s.LoadCritical = lc; s.DiskElevated = de; s.DiskCritical = dc;
                if (ce >= cc || be >= bc || le >= lc || de >= dc) err = "ELEVATED must be lower than CRITICAL.";
                else if (!s.IsValid()) err = "CPU thresholds must be between 20 and 110 °C, battery 10-80 °C, CPU load 5-100 %, disk 20-100 °C.";
                else { Result = s; DialogResult = true; return; }
            }
            _error.Text = err; _error.Visibility = Visibility.Visible;
        }
    }
}
