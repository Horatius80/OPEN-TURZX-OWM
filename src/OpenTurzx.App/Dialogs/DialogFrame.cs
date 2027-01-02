// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shell;

namespace OpenTurzx.App.Dialogs;

// T981 (user decision 2026-12-25): shared window frame = 1 px border, 58 px gradient rail with glyph,
// 56 px header (live title, close button) and a 2 px line. Replaces the system title bar.
internal static class DialogFrame
{
    private const double RailWidth = 58;
    private const double HeaderHeight = 56;
    private const double LineHeight = 2;
    private const double BorderSize = 1;

    // Parsed XAML so the Rail colours stay live when the theme is applied after the window is built.
    private const string RailGradient =
        "<Border xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Width=\"58\"><Border.Background>"
        + "<LinearGradientBrush StartPoint=\"0,0\" EndPoint=\"0,1\"><GradientStop Color=\"{DynamicResource Rail.Top}\" Offset=\"0\"/>"
        + "<GradientStop Color=\"{DynamicResource Rail.Top}\" Offset=\"0.5\"/><GradientStop Color=\"{DynamicResource Rail.Bottom}\" Offset=\"1\"/>"
        + "</LinearGradientBrush></Border.Background></Border>";

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Window, TextBlock> Icons = new();

    // Swaps the rail icon of an applied frame.
    internal static void SetIcon(Window window, string glyph, string fontKey)
    {
        if (!Icons.TryGetValue(window, out var icon)) return;
        icon.Text = glyph;
        icon.SetResourceReference(TextBlock.FontFamilyProperty, fontKey);
    }

    // Wraps window.Content in the frame; returns the close button so the caller can set its name.
    // T1007: fontKey is the rail icon font only; the close button always uses IconFont.
    internal static Button Apply(Window window, string glyph, Action? onClose = null, string fontKey = "IconFont")
    {
        var resizable = window.ResizeMode is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip;
        window.WindowStyle = WindowStyle.None;
        WindowChrome.SetWindowChrome(window, new WindowChrome
        {
            CaptionHeight = HeaderHeight,
            ResizeBorderThickness = new Thickness(resizable ? 6 : 0),
            GlassFrameThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false,
        });
        window.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/OpenTURZX;component/Themes/CheckS21.xaml", UriKind.Relative) });

        var old = window.Content;
        window.Content = null;

        var icon = new TextBlock { Text = glyph, FontSize = 26, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 16, 0, 0) };
        icon.SetResourceReference(TextBlock.FontFamilyProperty, fontKey);
        icon.SetResourceReference(TextBlock.ForegroundProperty, "S18.Br.BtnText");
        AutomationProperties.SetName(icon, string.Empty);
        Icons.AddOrUpdate(window, icon);
        var gradient = (Border)XamlReader.Parse(RailGradient);
        gradient.Child = icon;
        // Solid backing under the gradient: same pixels, but contrast checks can only read solid brushes.
        var rail = new Border { Child = gradient, Width = RailWidth };
        rail.SetResourceReference(Border.BackgroundProperty, "Rail.Surface");

        var title = new TextBlock { FontSize = 21, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24, 0, 8, 0) };
        title.SetBinding(TextBlock.TextProperty, new Binding(nameof(Window.Title)) { Source = window });
        title.SetResourceReference(TextBlock.FontFamilyProperty, "BodyFontRegular");
        title.SetResourceReference(TextBlock.ForegroundProperty, "S18.Br.FF1A5091");

        var close = new Button { Content = "\uF369", FontSize = 27, Width = HeaderHeight, Height = HeaderHeight, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Focusable = false, IsTabStop = false, Template = FlatTemplate() };
        close.SetResourceReference(Control.FontFamilyProperty, "IconFont");
        close.SetResourceReference(Control.ForegroundProperty, "Brush.Window.Fg");
        WindowChrome.SetIsHitTestVisibleInChrome(close, true);
        AutomationProperties.SetAutomationId(close, "Win.Close");
        AutomationProperties.SetName(close, Views.InfoLoc.Shared?.Get("win.close.btn") is { } name && !name.StartsWith("[!", StringComparison.Ordinal) ? name : "Close");
        close.Click += (_, _) => (onClose ?? window.Close)();

        var header = new DockPanel { Height = HeaderHeight };
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        header.Children.Add(title);
        var line = new Border { Height = LineHeight };
        line.SetResourceReference(Border.BackgroundProperty, "S21.Br.Divider");

        var main = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(line, Dock.Top);
        main.Children.Add(header);
        main.Children.Add(line);
        main.Children.Add(old as UIElement ?? new ContentPresenter { Content = old });

        var row = new DockPanel();
        DockPanel.SetDock(rail, Dock.Left);
        row.Children.Add(rail);
        row.Children.Add(main);
        var frame = new Border { Child = row, BorderThickness = new Thickness(BorderSize) };
        frame.SetResourceReference(Border.BackgroundProperty, "Brush.Window.Bg");
        frame.SetResourceReference(Border.BorderBrushProperty, "S21.Br.Divider");
        window.Content = frame;

        // The old content keeps its client size. Unset values (NaN / 0) stay unset.
        const double ExtraWidth = RailWidth + (2 * BorderSize);
        const double ExtraHeight = HeaderHeight + LineHeight + (2 * BorderSize);
        if (window.Width > 0) window.Width += ExtraWidth;
        if (window.Height > 0) window.Height += ExtraHeight;
        if (window.MinWidth > 0) window.MinWidth += ExtraWidth;
        if (window.MinHeight > 0) window.MinHeight += ExtraHeight;
        return close;
    }

    private static ControlTemplate FlatTemplate()
    {
        var bg = new FrameworkElementFactory(typeof(Border));
        bg.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        bg.AppendChild(content);
        return new ControlTemplate(typeof(Button)) { VisualTree = bg };
    }
}

internal static class ModalOwnerLock
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool EnableWindow(IntPtr hWnd, bool bEnable);

    public static void Attach(Window dialog, Window? owner)
    {
        if (owner is null || !owner.IsVisible) return;
        dialog.Owner = owner;
        var hwnd = new System.Windows.Interop.WindowInteropHelper(owner).Handle;
        if (hwnd == IntPtr.Zero) return;
        EnableWindow(hwnd, false);
        dialog.Closed += (_, _) =>
        {
            EnableWindow(hwnd, true);
            if (owner.IsVisible) owner.Activate();
        };
    }
}
