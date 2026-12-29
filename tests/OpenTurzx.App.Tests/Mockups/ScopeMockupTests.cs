// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App.Shell;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;
using OpenTurzx.App.Tests.Views;
using Xunit;

namespace OpenTurzx.App.Tests.Mockups;

// U-SCOPE-M: static mockups of the SCOPE layout (S08 4.5, S09 3.2/3.3) for CEO approval. Test-only; nothing here ships.
// Reuses the real Tok.* / Metric.* resources and Style.Card / Style.Switch / Style.Chip via ThemeManager.Apply.
// On demand: dotnet test tests\OpenTurzx.App.Tests --filter Category=Screenshots (writes work\mockups\scope-*.png).
[Collection("Views")]
[Trait("Category", "Screenshots")]
public class ScopeMockupTests
{
    private const string Ns = "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"";
    private const string Icon = "FontFamily=\"Segoe Fluent Icons, Segoe MDL2 Assets\"";

    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Render_Scope_Mockups(string mode)
    {
        var tm = mode == "dark" ? ThemeMode.Dark : ThemeMode.Light;
        var outDir = Path.Combine(RepoRoot(), "work", "mockups");
        Directory.CreateDirectory(outDir);

        Shoot(tm, Path.Combine(outDir, $"scope-settings-{mode}.png"), SettingsPage(), "Settings", 0, out var t1);
        Shoot(tm, Path.Combine(outDir, $"scope-device-{mode}.png"), DevicePage(false), "Device", 0, out var t2);
        Shoot(tm, Path.Combine(outDir, $"scope-device-landscape-{mode}.png"), DevicePage(true), "Device", 1, out var t3);

        Assert.DoesNotContain("Playback", t1);
        Assert.Contains("Library", t1);
        foreach (var t in new[] { t2, t3 })
        {
            Assert.Contains("Use app default", t);
            Assert.Contains("Random theme at app start", t);
            Assert.Contains("Offline clock", t);
        }
    }

    private static void Shoot(ThemeMode mode, string path, string page, string nav, int selDevice, out string allText)
    {
        using var ui = UiSession.OnApplicationThread();
        var text = "";
        var w = ui.ShowOffscreen(() =>
        {
            var win = new Window
            {
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowActivated = false,
                Width = 1000, Height = 640, UseLayoutRounding = true, SnapsToDevicePixels = true,
            };
            ThemeManager.Apply(mode, win.Resources);
            win.SetResourceReference(Window.BackgroundProperty, "Brush.Window.Bg");
            win.Content = XamlReader.Parse(Shell(nav, selDevice, page));
            return win;
        });
        ui.Invoke(() =>
        {
            w.UpdateLayout();
            w.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            w.UpdateLayout();
            var root = (FrameworkElement)w.Content;
            var rtb = new RenderTargetBitmap(1000, 640, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(root);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using var fs = File.Create(path);
            enc.Save(fs);
            var sb = new StringBuilder();
            Collect(root, sb);
            text = sb.ToString();
            return true;
        });
        Assert.True(new FileInfo(path).Length > 0, path);
        allText = text;
    }

    private static void Collect(DependencyObject d, StringBuilder sb)
    {
        switch (d)
        {
            case TextBlock tb: sb.AppendLine(tb.Text); break;
            case ContentControl { Content: string s }: sb.AppendLine(s); break;
        }

        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            Collect(VisualTreeHelper.GetChild(d, i), sb);
        }
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OpenTurzx.sln")))
            {
                return dir.FullName;
            }
        }

        throw new FileNotFoundException("repo root not found");
    }

    // ---- shell: rail (nav + device list) + content ----
    private static string Shell(string nav, int sel, string page)
    {
        string Nav(string glyph, string label) =>
            $"<Border Background=\"{(label == nav ? "#26FFFFFF" : "Transparent")}\" Height=\"40\"><Grid><Border Width=\"3\" HorizontalAlignment=\"Left\" Background=\"{{DynamicResource Tok.Rail.Marker}}\" Visibility=\"{(label == nav ? "Visible" : "Collapsed")}\"/>" +
            $"<StackPanel Orientation=\"Horizontal\" Margin=\"16,0\"><TextBlock Text=\"{glyph}\" {Icon} FontSize=\"16\" Width=\"26\" VerticalAlignment=\"Center\" Foreground=\"{{DynamicResource Tok.Rail.Text}}\"/>" +
            $"<TextBlock Text=\"{label}\" FontSize=\"14\" VerticalAlignment=\"Center\" Foreground=\"{{DynamicResource Tok.Rail.Text}}\"/></StackPanel></Grid></Border>";
        string Dev(int i, string name, string res) =>
            $"<Border Margin=\"8,0,8,4\" CornerRadius=\"8\" Padding=\"10,6\" Background=\"{(i == sel && nav == "Device" ? "#38FFFFFF" : "#14FFFFFF")}\"><StackPanel>" +
            $"<StackPanel Orientation=\"Horizontal\"><Ellipse Width=\"8\" Height=\"8\" Fill=\"{{DynamicResource Tok.Ok}}\" Margin=\"0,0,8,0\"/>" +
            $"<TextBlock Text=\"{name}\" FontSize=\"14\" FontWeight=\"SemiBold\" Foreground=\"{{DynamicResource Tok.Rail.Text}}\"/></StackPanel>" +
            $"<TextBlock Text=\"{res}\" FontSize=\"12\" Margin=\"16,0,0,0\" Opacity=\"0.8\" Foreground=\"{{DynamicResource Tok.Rail.Text}}\"/></StackPanel></Border>";
        return $@"<Grid {Ns} Width=""1000"" Height=""640"" Background=""{{DynamicResource Brush.Window.Bg}}"" TextElement.FontFamily=""{{DynamicResource Type.Family}}"">
 <Grid.ColumnDefinitions><ColumnDefinition Width=""220""/><ColumnDefinition Width=""*""/></Grid.ColumnDefinitions>
 <Border Grid.Column=""0""><Border.Background><LinearGradientBrush StartPoint=""0,0"" EndPoint=""0,1""><GradientStop Color=""{{DynamicResource Tok.Rail.Top.Color}}"" Offset=""0""/><GradientStop Color=""{{DynamicResource Tok.Rail.Bottom.Color}}"" Offset=""1""/></LinearGradientBrush></Border.Background>
  <DockPanel>
   <StackPanel DockPanel.Dock=""Bottom"" Margin=""16,0,16,14""><TextBlock Text=""Version 0.1.0"" FontSize=""12"" Foreground=""{{DynamicResource Tok.Rail.Text}}""/><TextBlock Text=""Unofficial community project"" FontSize=""12"" Foreground=""{{DynamicResource Tok.Rail.Text}}""/></StackPanel>
   <StackPanel>
    <TextBlock Text=""Open TURZX"" FontSize=""28"" FontWeight=""SemiBold"" Margin=""16,16,16,22"" Foreground=""{{DynamicResource Tok.Rail.Text}}""/>
    {Nav("\uE946", "Info")}{Nav("\uE7F4", "Device")}{Nav("\uE790", "Theme")}{Nav("\uE713", "Settings")}{Nav("\uE897", "About")}
    <Border Height=""1"" Background=""#40FFFFFF"" Margin=""16,14""/>
    <TextBlock Text=""Devices"" FontSize=""12"" Margin=""16,0,16,6"" Opacity=""0.8"" Foreground=""{{DynamicResource Tok.Rail.Text}}""/>
    {Dev(0, "Case panel", "480 x 1920 - connected")}{Dev(1, "Desk panel", "1920 x 480 - connected")}
   </StackPanel>
  </DockPanel>
 </Border>
 <Grid Grid.Column=""1"" ClipToBounds=""True"">{page}</Grid>
</Grid>";
    }

    // ---- building blocks ----
    private static string Header(string title, string? sub = null) =>
        $"<StackPanel Margin=\"16,16,16,0\" VerticalAlignment=\"Top\"><TextBlock Text=\"{title}\" FontSize=\"{{DynamicResource Metric.Type.PageTitle}}\" Foreground=\"{{DynamicResource Tok.Text.Primary}}\"/>" +
        (sub is null ? "" : $"<TextBlock Text=\"{sub}\" FontSize=\"{{DynamicResource Metric.Type.Caption}}\" Foreground=\"{{DynamicResource Tok.Text.Secondary}}\" Margin=\"0,2,0,0\"/>") + "</StackPanel>";

    private static string Card(string title, string glyph, string body, string margin = "0,0,0,12") =>
        $"<Border Style=\"{{DynamicResource Style.Card}}\" Margin=\"{margin}\"><StackPanel>" +
        $"<StackPanel Orientation=\"Horizontal\" Margin=\"0,0,0,8\"><TextBlock Text=\"{glyph}\" {Icon} FontSize=\"16\" Width=\"26\" Foreground=\"{{DynamicResource Tok.Accent}}\"/>" +
        $"<TextBlock Text=\"{title}\" Style=\"{{DynamicResource Style.SectionHeader}}\" Margin=\"0\"/></StackPanel>{body}</StackPanel></Border>";

    private static string Sw(string text, bool on, string? hint = null) =>
        $"<StackPanel Margin=\"0,4\"><CheckBox Style=\"{{DynamicResource Style.Switch}}\" IsChecked=\"{(on ? "True" : "False")}\" Content=\"{text}\"/>" +
        (hint is null ? "" : $"<TextBlock Text=\"{hint}\" FontSize=\"{{DynamicResource Metric.Type.Caption}}\" Foreground=\"{{DynamicResource Tok.Text.Secondary}}\" TextWrapping=\"Wrap\" Margin=\"0,2,48,0\"/>") + "</StackPanel>";

    private static string Field(string label, string control) =>
        $"<StackPanel Margin=\"0,2,0,6\"><TextBlock Text=\"{label}\" FontSize=\"{{DynamicResource Metric.Type.Caption}}\" Foreground=\"{{DynamicResource Tok.Text.Secondary}}\" Margin=\"0,0,0,4\"/>{control}</StackPanel>";

    private static string Combo(params string[] items) =>
        "<ComboBox SelectedIndex=\"0\" MinHeight=\"32\">" + string.Concat(items.Select(i => $"<ComboBoxItem Content=\"{i}\"/>")) + "</ComboBox>";

    private static string Row(string label, string control, int w = 220) =>
        $"<Grid Margin=\"0,5\"><Grid.ColumnDefinitions><ColumnDefinition Width=\"*\"/><ColumnDefinition Width=\"{w}\"/></Grid.ColumnDefinitions>" +
        $"<TextBlock Text=\"{label}\" VerticalAlignment=\"Center\" FontSize=\"{{DynamicResource Metric.Type.Body}}\" Foreground=\"{{DynamicResource Tok.Text.Primary}}\"/><Grid Grid.Column=\"1\">{control}</Grid></Grid>";

    // ---- (1) Settings: G items only, no Playback, Library ----
    private static string SettingsPage()
    {
        string Idx(string g, string t, bool on)
        {
            var b = on ? "Tok.Accent" : "Tok.Text.Secondary";
            return $"<Border CornerRadius=\"6\" Padding=\"10,8\" Margin=\"0,0,0,4\"><StackPanel Orientation=\"Horizontal\"><TextBlock Text=\"{g}\" {Icon} Width=\"26\" Foreground=\"{{DynamicResource {b}}}\"/><TextBlock Text=\"{t}\" FontSize=\"14\" FontWeight=\"{(on ? "SemiBold" : "Normal")}\" Foreground=\"{{DynamicResource {b}}}\"/></StackPanel></Border>";
        }

        var index = Idx("\uE713", "General", false) + Idx("\uE7F4", "Display", false) + Idx("\uE8F1", "Library", true) + Idx("\uE9D9", "Sensors", false) +
                    Idx("\uE9D2", "FPS counter", false) + Idx("\uE753", "Weather", false) + Idx("\uE895", "Update", false) + Idx("\uE9F9", "Logging", false);
        var general = Card("General", "\uE713",
            Row("Language", Combo("Automatic")) + Row("Theme", Combo("System")) + Sw("Start with Windows", false) +
            Sw("Start minimized", false) + Sw("Closing the window exits the app", false) + Sw("Show a message at startup", false));
        var swatches = string.Concat(new[] { "#E5484D", "#F2B84B", "#4FD08A", "#5B9DFF", "#8A62B8" }.Select(c =>
            $"<Border Width=\"28\" Height=\"28\" CornerRadius=\"14\" Background=\"{c}\" Margin=\"0,0,8,0\" BorderBrush=\"{{DynamicResource Tok.Stroke.Card}}\" BorderThickness=\"1\"/>"));
        var display = Card("Display", "\uE7F4",
            Sw("Default temperature unit: Fahrenheit (devices can override)", false, "Each device can follow this default or use its own unit on the Device page.") +
            Row("Add a custom colour (#RRGGBB)", "<TextBox Padding=\"6,4\" MinHeight=\"32\"/>") +
            $"<StackPanel Orientation=\"Horizontal\" Margin=\"0,6,0,2\">{swatches}<TextBlock Text=\"5 of 16\" FontSize=\"12\" VerticalAlignment=\"Center\" Foreground=\"{{DynamicResource Tok.Text.Secondary}}\"/></StackPanel>");
        var library = Card("Library", "\uE8F1",
            Row("Theme library folder", "<TextBox Padding=\"6,4\" MinHeight=\"32\" Text=\"C:\\Users\\you\\Documents\\OpenTurzx\\Themes\"/>", 300) +
            "<StackPanel Orientation=\"Horizontal\" Margin=\"0,6,0,0\"><Button Padding=\"12,6\" Content=\"Browse...\" Margin=\"0,0,8,0\"/><Button Padding=\"12,6\" Content=\"Open folder\"/></StackPanel>" +
            "<TextBlock Text=\"One library shared by all devices. Each device picks its own theme on the Device page.\" FontSize=\"12\" Foreground=\"{DynamicResource Tok.Text.Secondary}\" TextWrapping=\"Wrap\" Margin=\"0,8,0,0\"/>");
        var sensors = Card("Sensors", "\uE9D9", Sw("Safe mode (no driver)", true) + Row("Network card", Combo("Automatic")) + Row("CPU temperature sensor", Combo("Automatic")));
        var weather = Card("Weather", "", Sw("Show weather on devices", true));
        return Header("Settings") +
               "<Grid Margin=\"0,78,0,0\" ClipToBounds=\"True\"><Grid.ColumnDefinitions><ColumnDefinition Width=\"180\"/><ColumnDefinition Width=\"*\"/></Grid.ColumnDefinitions>" +
               $"<StackPanel Margin=\"12,0,4,0\" VerticalAlignment=\"Top\">{index}</StackPanel>" +
               // Page scrolled so Display + Library are in view; General is the first card above the fold.
               $"<Canvas Grid.Column=\"1\"><StackPanel Canvas.Left=\"12\" Canvas.Top=\"-150\" Width=\"696\">{general}{display}{library}{sensors}{weather}</StackPanel></Canvas></Grid>";
    }

    // ---- (2)/(3) Device page ----
    private static string DevicePage(bool landscape)
    {
        var name = landscape ? "Desk panel" : "Case panel";
        var res = landscape ? "1920 x 480" : "480 x 1920";
        string Bezel(int w, int h, bool wide) =>
            $"<Border Width=\"{w + 8}\" Height=\"{h + 8}\" CornerRadius=\"6\" Background=\"{{DynamicResource Tok.Preview.Bezel}}\" BorderBrush=\"{{DynamicResource Tok.Accent}}\" BorderThickness=\"1\" Padding=\"3\" HorizontalAlignment=\"Center\">" +
            "<Border CornerRadius=\"3\"><Border.Background><LinearGradientBrush StartPoint=\"0,0\" EndPoint=\"1,1\"><GradientStop Color=\"#0F6E78\" Offset=\"0\"/><GradientStop Color=\"#5B2A86\" Offset=\"1\"/></LinearGradientBrush></Border.Background>" +
            $"<StackPanel VerticalAlignment=\"Center\" HorizontalAlignment=\"Center\" Orientation=\"{(wide ? "Horizontal" : "Vertical")}\">" +
            $"<TextBlock Text=\"21:45\" FontSize=\"{(wide ? 56 : 30)}\" FontWeight=\"Bold\" Foreground=\"White\" HorizontalAlignment=\"Center\"/>" +
            $"<TextBlock Text=\"CPU 42%  GPU 35%\" FontSize=\"{(wide ? 22 : 12)}\" Foreground=\"#E0FBFC\" Margin=\"{(wide ? "40,0,0,0" : "0,6,0,0")}\" VerticalAlignment=\"Center\"/></StackPanel></Border></Border>";
        string Chips(int top) =>
            $"<StackPanel Orientation=\"Horizontal\" HorizontalAlignment=\"Center\" Margin=\"0,{top},0,0\">" +
            "<Border Style=\"{DynamicResource Style.Chip}\" Margin=\"0,0,6,0\"><TextBlock Text=\"Connected\" FontSize=\"12\" Foreground=\"{DynamicResource Tok.Ok}\"/></Border>" +
            $"<Border Style=\"{{DynamicResource Style.Chip}}\"><TextBlock Text=\"{res}\" FontSize=\"12\" Foreground=\"{{DynamicResource Tok.Text.Secondary}}\"/></Border></StackPanel>";

        var identity = Card("Identity", "\uE77B", Field("Name", $"<TextBox Padding=\"6,4\" MinHeight=\"32\" Text=\"{name}\"/>"));
        var output = Card("Output", "\uE7F4",
            Field("Brightness", "<Grid><Grid.ColumnDefinitions><ColumnDefinition Width=\"*\"/><ColumnDefinition Width=\"44\"/></Grid.ColumnDefinitions><Slider Minimum=\"0\" Maximum=\"100\" Value=\"70\" VerticalAlignment=\"Center\"/><TextBlock Grid.Column=\"1\" Text=\"70\" HorizontalAlignment=\"Right\" VerticalAlignment=\"Center\" Foreground=\"{DynamicResource Tok.Text.Primary}\"/></Grid>") +
            "<Grid><Grid.ColumnDefinitions><ColumnDefinition Width=\"*\"/><ColumnDefinition Width=\"12\"/><ColumnDefinition Width=\"*\"/></Grid.ColumnDefinitions>" +
            $"{Field("Rotation", Combo(landscape ? "90 degrees" : "0 degrees"))}<StackPanel Grid.Column=\"2\">{Field("Flip", Combo("None"))}</StackPanel></Grid>");
        var power = Card("Power", "\uE7E8",
            Sw("Sleep when idle", true) + Field("Sleep delay (minutes)", "<TextBox Padding=\"6,4\" MinHeight=\"32\" Text=\"10\"/>") +
            Field("Schedule", "<Border Style=\"{DynamicResource Style.Chip}\" HorizontalAlignment=\"Left\"><TextBlock Text=\"22:00 - 07:00  dim to 20%\" FontSize=\"12\" Foreground=\"{DynamicResource Tok.Text.Primary}\"/></Border>") +
            Field("Start mode", Combo("Show last theme")) + Field("Offline mode", Combo("Clock")));
        var data = Card("Display data", "\uE9D9",
            Field("Temperature unit", Combo("Use app default (Celsius)", "Fahrenheit", "Celsius")) +
            Sw("Hide data on the display", false) + Sw("Offline clock", true) + Sw("Prevent screen burn-in", true));
        var theme = Card("Theme", "\uE790",
            Field("Active theme", Combo(landscape ? "Neon Grid" : "Aurora")) + Sw("Random theme at app start", landscape, "Picks one library theme that fits this panel, once per app start."), landscape ? "0" : "0,0,0,12");

        var note = $"Settings below apply to {name} only";
        if (!landscape)
        {
            var preview = Card("Preview", "\uE7B3", Bezel(120, 480, false) + Chips(12));
            return Header("Device", note) +
                   "<Grid Margin=\"16,78,16,0\" VerticalAlignment=\"Top\"><Grid.ColumnDefinitions><ColumnDefinition Width=\"230\"/><ColumnDefinition Width=\"*\"/><ColumnDefinition Width=\"*\"/></Grid.ColumnDefinitions>" +
                   $"<StackPanel Margin=\"0,0,12,0\">{preview}</StackPanel><StackPanel Grid.Column=\"1\" Margin=\"0,0,12,0\">{identity}{output}{theme}</StackPanel><StackPanel Grid.Column=\"2\">{power}{data}</StackPanel></Grid>";
        }

        // Landscape: wide preview on top, three card columns below.
        var wide = Card("Preview", "\uE7B3", Bezel(760, 190, true) + Chips(10));
        return Header("Device", note) +
               "<StackPanel Margin=\"16,78,16,0\" VerticalAlignment=\"Top\">" + wide +
               "<Grid><Grid.ColumnDefinitions><ColumnDefinition Width=\"*\"/><ColumnDefinition Width=\"*\"/><ColumnDefinition Width=\"*\"/></Grid.ColumnDefinitions>" +
               $"<StackPanel Margin=\"0,0,12,0\">{identity}{output}</StackPanel><StackPanel Grid.Column=\"1\" Margin=\"0,0,12,0\">{power}</StackPanel><StackPanel Grid.Column=\"2\">{data}{theme}</StackPanel></Grid></StackPanel>";
    }
}
