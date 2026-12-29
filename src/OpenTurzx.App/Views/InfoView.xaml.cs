// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using OpenTurzx.App.ViewModels;

namespace OpenTurzx.App.Views;

// S14 2.4: Info dashboard. Fixed 3x2 layout, sparkline points and disk rings are view-only code;
// all values come from InfoViewModel.
public partial class InfoView : UserControl
{
    private const double RingSize = 51;
    private const double RingThickness = 3.25;

    private InfoViewModel? _vm;

    public InfoView()
        : this(new InfoViewModel(new EmptyInfoSource(), new NeverTick()))
    {
    }

    public InfoView(InfoViewModel viewModel)
    {
        InitializeComponent();
        SizeChanged += (_, _) => ApplyLayout();
        NetGraph.SizeChanged += (_, _) => RebuildGraph();
        RamGraph.SizeChanged += (_, _) => RebuildRamGraph();
        Attach(viewModel);
    }

    // Production re-binds the view to the telemetry-fed model after the window is built.
    internal void Attach(InfoViewModel viewModel)
    {
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnVmChanged;
        }

        _vm = viewModel;
        DataContext = viewModel;
        viewModel.PropertyChanged += OnVmChanged;
        RebuildGraph();
        RebuildRamGraph();
        RebuildRings();
    }

    private Grid Page => PageGrid;

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(InfoViewModel.CpuModelLines):
            case nameof(InfoViewModel.GpuModelLines):
                Dispatcher.BeginInvoke(new Action(ApplyLayout), System.Windows.Threading.DispatcherPriority.Loaded);
                break;
            case nameof(InfoViewModel.NetUpHistory):
            case nameof(InfoViewModel.NetDownHistory):
                RebuildGraph();
                break;
            case nameof(InfoViewModel.RamHistory):
                RebuildRamGraph();
                break;
            case nameof(InfoViewModel.DiskRings):
                RebuildRings();
                break;
        }
    }

    // S14 2.4 / WIN-FIX: always 3 x 2 (no breakpoint, no scroll); the page is exactly the viewport, rows share it equally.
    // Hero scales with the row height inside 32..64; body 14 / caption 12 stay; disk rings scale to the card width.
    private void ApplyLayout()
    {
        var page = Page;
        if (page.ColumnDefinitions.Count != 3)
        {
            for (var c = 0; c < 3; c++)
            {
                page.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            }

            page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(426, GridUnitType.Star) });
            page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(190, GridUnitType.Star) });
            for (var i = 0; i < page.Children.Count; i++)
            {
                var card = (FrameworkElement)page.Children[i];
                Grid.SetRow(card, i / 3);
                Grid.SetColumn(card, i % 3);
                card.Margin = new Thickness(7, i < 3 ? 0 : 8.5, 7, i < 3 ? 8.5 : 0);
                card.MinHeight = 0;
            }
        }

        var viewport = ((FrameworkElement)Content).ActualHeight;
        if (viewport <= 0)
        {
            return;
        }

        page.Margin = new Thickness(30, Math.Min(57, viewport * 0.075), 30, Math.Min(63, viewport * 0.08));
        page.Height = Math.Max(200, viewport - page.Margin.Top - page.Margin.Bottom);
        // T072: scale from the star cell (size fixed by the page, not by content), never from the card's own ActualWidth/Height (fonts sized from it grew the card -> feedback).
        // Star-cell size computed from the page box (no extra layout pass); card margins read from the card itself.
        var first = (FrameworkElement)page.Children[0];
        var stars = page.RowDefinitions.Sum(r => r.Height.Value);
        var cellW = (((FrameworkElement)Content).ActualWidth - page.Margin.Left - page.Margin.Right) / page.ColumnDefinitions.Count;
        var cellH = page.Height * page.RowDefinitions[0].Height.Value / stars;
        ApplyS17Metrics(cellW - first.Margin.Left - first.Margin.Right, cellH - first.Margin.Top - first.Margin.Bottom);

    }

    // S17: Oxanium 800 digits/% render at 0.656 em (measured; OS/2 cap 0.69 is for letters). Sizes = cap height / font cap ratio (Audiowide 0.70, Oxanium 0.69, Roboto Condensed 0.711), anchored on baselines.
    private void ApplyS17Metrics(double cardW, double cardH)
    {
        if (Page.Children.Count < 6 || cardW <= 0 || cardH <= 0)
        {
            return;
        }

        var s = Math.Min(cardW / 264, cardH / 426);
        var headers = new List<(Border Header, TextBlock Model, TextBlock Type, TextBlock Hero, TextBlock Unit)>();
        for (var i = 0; i < 3; i++)
        {
            var header = (Border)((Grid)((Border)Page.Children[i]).Child).Children[0];
            var tbs = LogicalDescendants(header).OfType<TextBlock>().ToArray();
            var item = (header, tbs.First(t => Equals(t.Tag, "Model")), tbs.First(t => Equals(t.Tag, "TypeLabel")), tbs.First(t => Equals(t.Tag, "Hero")), tbs.First(t => Equals(t.Tag, "HeroUnit")));
            headers.Add(item);
            Reset(item.Item2, 15 * s / 0.65); // S23 v4 (user pick): name size as in the approved crop, cap 15 s
            Reset(item.Item3, 15 * s / 0.7);
            Reset(item.Item4, 60 * s / 0.689);
            Reset(item.Item5, 19 * s / 0.689);
            item.Item2.MaxWidth = double.PositiveInfinity;
            item.Item2.HorizontalAlignment = HorizontalAlignment.Left;
            item.Item4.HorizontalAlignment = HorizontalAlignment.Left;
            item.Item5.HorizontalAlignment = HorizontalAlignment.Right;
        }

        var strips = new List<(Border Strip, TextBlock Title)>();
        for (var i = 3; i < 6; i++)
        {
            var title = LogicalDescendants((Border)Page.Children[i]).OfType<TextBlock>().First(t => Equals(t.Tag, "StripTitle"));
            Reset(title, 15.4 * s / 0.7); // Audiowide cap 1434/2048
            strips.Add(((Border)title.Parent, title));
        }

        UpdateLayout();
        foreach (var (header, model, type, hero, unit) in headers)
        {
            // S23 v2: "%" sits top right (ink top == hero digit top), tag bottom right on the old "%" baseline (digit height 60 s, bottom 22 s above the header bottom).
            Anchor(type, header, header.ActualHeight - (25 * s) + (0.172 * unit.FontSize) - (0.055 * hero.FontSize)); // old "%" baseline (measured)
            FitName(model, header, s, cardW - 21 - 20); // T072 lag fix kept: inner width from the card cell, not from the laid-out header
        }

        UpdateLayout();
        foreach (var (header, model, type, hero, unit) in headers)
        {
            Anchor(hero, header, header.ActualHeight - (22 * s)); // measured: digit ink bottom == BaselineOffset
            Anchor(unit, header, header.ActualHeight - (22 * s) - (60 * s) - (3 * s) + (19 * s) + (0.172 * unit.FontSize) + UnitTopFix * s); // -3 s: measured digit ink top sits 3 px below the box estimate
            var origin = hero.TransformToAncestor(header).Transform(new Point(0, 0));
            hero.Margin = new Thickness(Math.Max(0, 22 * s - origin.X), hero.Margin.Top, 0, 0);
            var host = (FrameworkElement)unit.Parent;
            var box = host.TransformToAncestor(header).TransformBounds(new Rect(0, 0, host.ActualWidth, 1));
            unit.Margin = new Thickness(0, unit.Margin.Top, Math.Max(0, (26 * s) - (header.ActualWidth - box.Right)), 0);
        }

        foreach (var (strip, title) in strips)
        {
            // CAPS (13.9 px at S=1, T238 S35 x0.81) are vertically centred in the strip; accents are ignored and never shift the baseline.
            title.Margin = new Thickness(0, (strip.Height / 2) + (15.4 * s / 2) - title.BaselineOffset, 0, 0);
        }
    }

    private bool IsIn(DependencyObject d, int card)
    {
        for (DependencyObject? p = d; p is not null; p = LogicalTreeHelper.GetParent(p) ?? VisualTreeHelper.GetParent(p))
        {
            if (ReferenceEquals(p, Page.Children[card]))
            {
                return true;
            }
        }

        return false;
    }

    // S23 items 2-5: name spans the full header width, cap height == tag cap height, cap height == tag cap height - 2 px, line 1 baseline 32 s (ink cap top y 120 at 1140x800, as the approved crop).
    // Shrinks uniformly (floor 0.7 x full) when a line is too wide or line 2 would come within 4 px of the hero digit top; then ellipsis + tooltip.
    private const double UnitTopFix = -1;

    private void FitName(TextBlock model, Border header, double s, double innerWidth)
    {
        model.MaxWidth = Math.Max(20, innerWidth);
        var lines = model.Text.Split((char)10);
        var typeface = new Typeface(model.FontFamily, model.FontStyle, model.FontWeight, model.FontStretch);
        double Width(double size) => lines.Max(l => new FormattedText(l, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, size, System.Windows.Media.Brushes.Black, 1.0).Width);
        double Pitch(double size) => (model.FontFamily.LineSpacing * size) - 1.5 - (2 * s); // v4: baseline-to-cap-top gap = approved crop gap (11 px) - 2 px
        var digitTop = header.ActualHeight - (22 * s) - (60 * s);
        bool Fits(double size) => Width(size) <= model.MaxWidth && (lines.Length < 2 || (32 * s) + Pitch(size) + 4 <= digitTop);
        var full = model.FontSize;
        var size = full;
        while (size > 0.7 * full && !Fits(size))
        {
            size = Math.Max(0.7 * full, size - 0.25);
        }

        model.FontSize = size;
        if (lines.Length > 1)
        {
            model.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            model.LineHeight = Pitch(size);
        }

        model.UpdateLayout();
        var first = model.BaselineOffset - (lines.Length > 1 ? model.LineHeight : 0);
        var top = model.TransformToAncestor(header).Transform(new Point(0, 0)).Y;
        // S22/S23: a one-line name keeps its cap top on the tag cap top (17 s in the header) even after shrinking; 2-line names keep line-1 baseline 32 s.
        var baseline = lines.Length > 1 ? 32 * s : (17 * s) + (0.65 * size);
        model.Margin = new Thickness(0, baseline - first - top, 0, 0);
    }

    private static void Reset(TextBlock t, double size)
    {
        t.FontSize = size;
        t.LineHeight = double.NaN;
        t.Margin = new Thickness(0);
        t.VerticalAlignment = VerticalAlignment.Top;
    }

    // Top margin so the text baseline lands baselineY below the ancestor's top.
    private static void Anchor(TextBlock t, Visual ancestor, double baselineY)
    {
        var top = t.TransformToAncestor(ancestor).Transform(new Point(0, 0)).Y;
        t.Margin = new Thickness(t.Margin.Left, baselineY - t.BaselineOffset - top, t.Margin.Right, 0);
    }

    private static IEnumerable<DependencyObject> LogicalDescendants(DependencyObject d)
    {
        foreach (var c in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>())
        {
            yield return c;
            foreach (var x in LogicalDescendants(c))
            {
                yield return x;
            }
        }
    }

    private IEnumerable<TextBlock> HeroBlocks()
    {
        var found = new List<TextBlock>();
        void Walk(DependencyObject d)
        {
            foreach (var c in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>())
            {
                if (c is TextBlock { Tag: "Hero" } t)
                {
                    found.Add(t);
                }

                Walk(c);
            }
        }

        Walk(Page);
        return found;
    }

    // Two shared-scale polylines; one point per history sample (null = 0).
    private void RebuildGraph()
    {
        if (_vm is null)
        {
            return;
        }

        var graph = NetGraph;
        var lines = graph.Children.OfType<Polyline>().ToArray();
        var area = graph.Children.OfType<Polygon>().FirstOrDefault();
        if (lines.Length != 2 || area is null)
        {
            return;
        }

        // S17 sec 3: pixel coordinates in one box; peak at 82 % of the height; fill under the line, line drawn last.
        var w = graph.ActualWidth;
        var h = graph.ActualHeight;
        if (w <= 1 || h <= 1)
        {
            return;
        }

        var down = _vm.NetDownHistory;
        var up = _vm.NetUpHistory;
        var max = Math.Max(1.0, Math.Max(down.Max(v => v) ?? 0, up.Max(v => v) ?? 0));
        Fill(lines[0], up, max, w, h);
        Fill(lines[1], down, max, w, h);
        var n = down.Count;
        var pts = new PointCollection(n + 2) { new Point(0, h) };
        for (var i = 0; i < n; i++)
        {
            pts.Add(new Point(X(i, n, w), Y(down[i], max, h)));
        }

        pts.Add(new Point(X(n - 1, n, w), h));
        area.Points = pts;
    }

    private static double X(int i, int n, double w) => n <= 1 ? 0 : i * (w - 1) / (n - 1);

    private static double Y(double? v, double max, double h) => h * (1 - (0.82 * (v ?? 0) / max));

    // RAM load history (0..100 %): fill and line share ONE point list in pixel coordinates (Stretch=None), fill = line + bottom corners.
    private void RebuildRamGraph()
    {
        if (_vm is null || RamGraph.Children.OfType<Polygon>().FirstOrDefault() is not { } poly
            || RamGraph.Children.OfType<Polyline>().FirstOrDefault() is not { } line)
        {
            return;
        }

        var w = RamGraph.ActualWidth;
        var ht = RamGraph.ActualHeight;
        if (w <= 1 || ht <= 1)
        {
            return;
        }

        var h = _vm.RamHistory;
        var n = h.Count;
        var linePts = new PointCollection(n);
        for (var i = 0; i < n; i++)
        {
            linePts.Add(new Point(X(i, n, w), ht * (1 - (Math.Clamp(h[i] ?? 0, 0, 100) / 100))));
        }

        var fill = new PointCollection(linePts) { new Point(X(n - 1, n, w), ht), new Point(0, ht) };
        poly.Points = fill;
        line.Points = linePts;
    }

    private static void Fill(Polyline line, IReadOnlyList<double?> samples, double max, double w, double h)
    {
        var pts = new PointCollection(samples.Count);
        for (var i = 0; i < samples.Count; i++)
        {
            pts.Add(new Point(X(i, samples.Count, w), Y(samples[i], max, h)));
        }

        line.Points = pts;
    }

    private void RebuildRings()
    {
        if (_vm is null)
        {
            return;
        }

        var host = RingHost;
        var noDrives = (TextBlock)((Panel)RingHost.Parent).Children[1];
        host.Children.Clear();
        var rings = _vm.DiskRings;
        noDrives.Visibility = rings.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        for (var i = 0; i < rings.Count; i++)
        {
            host.Children.Add(BuildRing(i + 1, rings[i]));
        }

    }

    private FrameworkElement BuildRing(int index, InfoDiskRing ring)
    {
        var cell = new InfoGrid { Width = RingSize, Height = RingSize + 26, HorizontalAlignment = HorizontalAlignment.Center };
        cell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(25.7) }); // fixed: letter size must not move the rings
        cell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(RingSize) });
        AutomationProperties.SetAutomationId(cell, "Info.Sys.Disk" + index.ToString(CultureInfo.InvariantCulture));
        AutomationProperties.SetName(cell, ring.Drive + ": " + ring.UsedText);

        // Track and arc share one RingSize x RingSize grid (scaled as a unit) so both use the same centre, radius and thickness.
        var ringGrid = new Canvas { Width = RingSize, Height = RingSize, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(ringGrid, "Info.Sys.Disk" + index.ToString(CultureInfo.InvariantCulture) + ".Ring");
        var inner = new Ellipse { Width = RingSize, Height = RingSize };
        inner.SetResourceReference(Shape.FillProperty, "Info.DiskRing.Inner");
        ringGrid.Children.Add(inner);
        Grid.SetRow(ringGrid, 1);
        cell.Children.Add(ringGrid);
        var r = (RingSize - RingThickness) / 2;
        var track = new Ellipse { Width = RingSize, Height = RingSize, StrokeThickness = RingThickness }; // WPF insets the stroke: centre-line radius = (RingSize - thickness) / 2, same as the arc
        track.SetResourceReference(Shape.StrokeProperty, "Info.DiskRing.Track");
        ringGrid.Children.Add(track);

        if (ring.UsedFraction is double f && f > 0)
        {
            var arc = new Path { StrokeThickness = RingThickness, StrokeStartLineCap = PenLineCap.Flat, StrokeEndLineCap = PenLineCap.Flat };
            var ringKey = "Info.Ring" + (index % 3).ToString(CultureInfo.InvariantCulture);
            arc.Loaded += (_, _) => arc.Stroke = new LinearGradientBrush((Color)arc.FindResource(ringKey + ".From"), (Color)arc.FindResource(ringKey + ".To"), 90); // the ring is built before the view is in the tree, so the theme tokens resolve on Loaded
            var c = RingSize / 2;
            var angle = Math.Min(f, 0.9999) * 2 * Math.PI;
            var end = new Point(c + (r * Math.Sin(angle)), c - (r * Math.Cos(angle)));
            var figure = new PathFigure { StartPoint = new Point(c, c - r), IsClosed = false };
            figure.Segments.Add(new ArcSegment(end, new Size(r, r), 0, angle > Math.PI, SweepDirection.Clockwise, true));
            arc.Data = new PathGeometry(new[] { figure });
            ringGrid.Children.Add(arc);
        }

        var pct = new TextBlock { Text = ring.UsedText, FontSize = 17.5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        pct.SetResourceReference(TextBlock.FontFamilyProperty, "BodyFont");
        pct.SetResourceReference(TextBlock.ForegroundProperty, "Info.Ring" + (index % 3).ToString(CultureInfo.InvariantCulture) + ".Text");
        Grid.SetRow(pct, 1);
        cell.Children.Add(pct);

        var letter = new TextBlock { Text = ring.Drive + ":/", FontSize = 18, Margin = new Thickness(0, 0, 0, 8), VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center };
        letter.SetResourceReference(TextBlock.FontFamilyProperty, "BodyFont");
        letter.SetResourceReference(TextBlock.ForegroundProperty, "Info.DiskRing.Label");
        Grid.SetRow(letter, 0);
        cell.Children.Add(letter);
        return cell;
    }

    private sealed class EmptyInfoSource : IInfoTelemetrySource
    {
        public IReadOnlyList<string> FixedDrives => Array.Empty<string>();

        public bool SafeMode => false;

        public bool Fahrenheit => false;

        public object? Get(string key, string sub = "") => null;

        public IReadOnlyList<object?> GetHistory(string key, string sub, int n) => Array.Empty<object?>();
    }

    private sealed class NeverTick : IUiTick
    {
        public event EventHandler? Tick
        {
            add { }
            remove { }
        }
    }
}

// Text helpers for the hero numbers and strip titles: "42%" -> "suffix" gives "%" (empty for the em dash), "upper" upper-cases.
public sealed class InfoTextConverter : System.Windows.Data.IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var text = value as string ?? string.Empty;
        return (parameter as string) switch
        {
            "number" => text.EndsWith('%') ? text[..^1] : text,
            "suffix" => text.EndsWith('%') ? "%" : string.Empty,
            "upper" => text.ToUpper(culture),
            _ => text,
        };
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => System.Windows.Data.Binding.DoNothing;
}

// S14 2.4 / UIA: plain Border/Grid are not exposed to the UIA walk; these report a FrameworkElement peer so Info.* ids are visible.
internal sealed class InfoCard : Border
{
    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() =>
        new System.Windows.Automation.Peers.FrameworkElementAutomationPeer(this);
}

internal sealed class InfoGrid : Grid
{
    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() =>
        new System.Windows.Automation.Peers.FrameworkElementAutomationPeer(this);
}

// Localized text source for the Info markup: {Binding [key], Source={StaticResource L}}. The DataContext stays the InfoViewModel.
public sealed class InfoLoc
{
    private static OpenTurzx.Core.Localization.LocalizationService? _shared;

    // The app's shared instance; set by MainWindow so runtime language changes reach Info labels.
    public static OpenTurzx.Core.Localization.LocalizationService? Shared
    {
        get => _shared;
        set => _shared = value;
    }

    public string this[string key]
    {
        get
        {
            _shared ??= new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions
            {
                ShippedDir = System.IO.Path.Combine(AppContext.BaseDirectory, "lang"),
                Setting = "auto",
            });
            return _shared.Get(key);
        }
    }
}

// ScrollViewer template part: framework part names must not surface as UIA ids (S09 id lint); the ScrollViewer exposes scrolling.
public sealed class ThinScrollBar : System.Windows.Controls.Primitives.ScrollBar
{
    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    private sealed class Peer : System.Windows.Automation.Peers.ScrollBarAutomationPeer
    {
        public Peer(ThinScrollBar owner) : base(owner) { }
        protected override string GetAutomationIdCore() => string.Empty;
        protected override System.Collections.Generic.List<System.Windows.Automation.Peers.AutomationPeer>? GetChildrenCore() => null;
    }
}
