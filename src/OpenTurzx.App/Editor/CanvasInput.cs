// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Windows;
using System.Windows.Input;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Editor;
using EdSnapper = OpenTurzx.Editor.Snapper;

namespace OpenTurzx.App.Editor;

// S15 P6: pointer/keyboard gestures on the Studio canvas, in theme canvas pixels (zoom removed by the view).
// The WPF mouse/key handlers only translate into these calls.
public sealed class CanvasInput
{
    public static readonly string[] HandleNames = { "NW", "N", "NE", "E", "SE", "S", "SW", "W" };

    private const double HitSlop = 3;
    private const double HandleSlop = 4; // screen px (original 8 px marker, half-size)
    private const double MinSize = 4; // C2: original rejects < 4 px

    private enum Mode { None, Drag, Resize, Band, Pan }
    private string? _collapse;

    private readonly HitTester _hit;
    private readonly DragController _drag;
    private readonly NudgeController _nudge;
    private readonly Func<RenderGeometryContext?>? _ctx;
    private Mode _mode;
    private Point _start;
    private Point _last;
    private bool _bandAdditive;
    private List<string> _bandBase = new();
    private string? _bandPending; // T53: Ctrl/Shift press on an element, applied on up unless the pointer passes the dead zone
    private bool _bandPendingCtrl;
    private bool _bandMoved;
    private (Point P, string Id)? _altPick; // T54: last Alt pick for pick-behind cycling
    private string _handle = "";
    private string _resizeId = "";
    private (double L, double T, double R, double B) _resizeBox;
    private const double DeadzoneScreenPx = 5;
    private readonly List<(bool Vertical, double Pos)> _guides = new();
    private Rect _dragFrame;
    private bool _dragPassed;
    private IEditorCommand? _live;

    public CanvasInput(EditorDocument document, Func<RenderGeometryContext?>? geometryContext = null)
    {
        Document = document;
        _ctx = geometryContext;
        _hit = new HitTester(document);
        _drag = new DragController(document, new ViewTransform());
        _nudge = new NudgeController(document);
    }

    public EditorDocument Document { get; }

    // Raised whenever selection, rubber band or document-visible state changed (view repaints overlay).
    public event Action? Changed;

    // View zoom (screen px per canvas px): snap threshold and deadzone are defined in screen px.
    public double Zoom { get; set; } = 1;

    // Active snap guide lines in canvas px (cleared when the gesture ends).
    public IReadOnlyList<(bool Vertical, double Pos)> Guides => _guides;

    public bool IsGestureActive => _mode != Mode.None;

    // C16 cursor readout (canvas px): hover "X Y"; drag one "X Y  W x H"; drag several "N items dX dY".
    public string CursorText { get; private set; } = string.Empty;

    public event Action? CursorChanged;

    public void ClearCursor() => SetCursorText(string.Empty);

    private void SetCursorText(string text)
    {
        if (CursorText == text) return;
        CursorText = text;
        CursorChanged?.Invoke();
    }

    private void UpdateCursorText(Point p)
    {
        int n = Document.Selection.Ids.Count;
        if (_mode == Mode.Drag && _dragPassed && !_dragFrame.IsEmpty && n > 0)
        {
            var (dx, dy) = MoveDelta(ModifierKeys.None);
            SetCursorText(n == 1
                ? string.Format("{0} {1}  {2} x {3}", (int)_dragFrame.Left + dx, (int)_dragFrame.Top + dy, (int)_dragFrame.Width, (int)_dragFrame.Height)
                : string.Format("{0} items {1} {2}", n, dx, dy));
        }
        else SetCursorText(string.Format("{0} {1}", (int)Math.Floor(p.X), (int)Math.Floor(p.Y)));
    }

    // Live rubber band in canvas px (null when not banding).
    public Rect? Band => _mode == Mode.Band && _bandMoved ? new Rect(_start, _last) : null;

    // Selection frame (union of selected bounds) in canvas px; null when nothing is selected.
    public Rect? SelectionFrame() => FrameOf(Document.Selection.Ids);

    // Handle centre points in canvas px keyed by HandleNames.
    public IReadOnlyDictionary<string, Point> HandlePoints()
    {
        var map = new Dictionary<string, Point>();
        if (SelectionFrame() is not { } f) return map;
        double cx = f.Left + f.Width / 2, cy = f.Top + f.Height / 2;
        map["NW"] = new Point(f.Left, f.Top);
        map["N"] = new Point(cx, f.Top);
        map["NE"] = new Point(f.Right, f.Top);
        map["E"] = new Point(f.Right, cy);
        map["SE"] = new Point(f.Right, f.Bottom);
        map["S"] = new Point(cx, f.Bottom);
        map["SW"] = new Point(f.Left, f.Bottom);
        map["W"] = new Point(f.Left, cy);
        return map;
    }

    // C14: view pan offset (screen px) and zoom, original range 0.25..4, factor 1.0015 per wheel delta unit.
    public Vector ViewOffset { get; private set; }
    public Cursor? HoverCursor { get; private set; }
    public bool IsPanning => _mode == Mode.Pan;
    private Vector _panOrigin;

    // T211: viewport and zoomed image size (screen px); ViewOffset is clamped per axis to [min(0,vp-img), max(0,vp-img)] like EditorWindow.ApplyView.
    public Size ViewportSize { get; set; }
    public Size ImageSize { get; set; }

    // T213: ScrollViewer offset; the on-screen image position is ViewOffset - ScrollOffset, so the clamp is applied to that difference (one source of truth for pan).
    private Vector _scroll;
    public Vector ScrollOffset
    {
        get => _scroll;
        set { _scroll = value; ViewOffset = ClampOffset(ViewOffset); }
    }

    // Clamp the pan result and move the pan origin by the clipped part, so the overshoot is not remembered.
    private void PanTo()
    {
        var raw = _panOrigin + (_last - _start) * (Zoom > 0 ? Zoom : 1);
        var clamped = ClampOffset(raw);
        _panOrigin += clamped - raw;
        ViewOffset = clamped;
    }

    private Vector ClampOffset(Vector o)
    {
        if (ViewportSize.IsEmpty || ImageSize.IsEmpty) return o;
        double dx = ViewportSize.Width - ImageSize.Width, dy = ViewportSize.Height - ImageSize.Height;
        return new Vector(Math.Clamp(o.X - _scroll.X, Math.Min(0, dx), Math.Max(0, dx)) + _scroll.X, Math.Clamp(o.Y - _scroll.Y, Math.Min(0, dy), Math.Max(0, dy)) + _scroll.Y);
    }

    public void Wheel(Point screenPx, int delta, ModifierKeys modifiers)
    {
        double z = Zoom > 0 ? Zoom : 1;
        double nz = Math.Clamp(z * Math.Pow(1.0015, delta), 0.25, 4);
        var canvasPt = new Point((screenPx.X - ViewOffset.X) / z, (screenPx.Y - ViewOffset.Y) / z);
        Zoom = nz;
        ViewOffset = ClampOffset(new Vector(screenPx.X - canvasPt.X * nz, screenPx.Y - canvasPt.Y * nz));
        Changed?.Invoke();
    }

    // C11: directional cursor over a handle (single selection), size-all over an item.
    public void PointerHover(Point canvasPx)
    {
        UpdateCursorText(canvasPx);
        Cursor? c = null;
        if (_mode == Mode.None)
        {
            if (Document.Selection.Ids.Count == 1 && !Document.IsEffectivelyLocked(Document.Selection.Ids[0]) && HitHandle(canvasPx) is { } h)
                c = h switch
                {
                    "NW" or "SE" => Cursors.SizeNWSE,
                    "N" or "S" => Cursors.SizeNS,
                    "NE" or "SW" => Cursors.SizeNESW,
                    _ => Cursors.SizeWE,
                };
            else if (Pick(canvasPx, false) is not null) c = Cursors.SizeAll;
        }
        HoverCursor = c;
    }

    public void PointerDown(Point canvasPx, MouseButton button, ModifierKeys modifiers)
    {
        if (button == MouseButton.Middle || button == MouseButton.Right)
        {
            CancelGesture();
            _mode = Mode.Pan;
            _start = _last = canvasPx;
            _panOrigin = ViewOffset;
            return;
        }
        if (button != MouseButton.Left) return;
        CancelGesture();
        _collapse = null;
        _start = _last = canvasPx;
        var sel = Document.Selection;
        bool ctrl = (modifiers & ModifierKeys.Control) != 0, shift = (modifiers & ModifierKeys.Shift) != 0;

        if (!ctrl && !shift && sel.Ids.Count == 1 && HitHandle(canvasPx) is { } h
            && Document.Find(sel.Ids[0]) is { } el && !Document.IsEffectivelyLocked(el.Id))
        {
            _mode = Mode.Resize;
            _handle = h;
            _resizeId = el.Id;
            var f = FrameOf(sel.Ids)!.Value;
            _resizeBox = (f.Left, f.Top, f.Right, f.Bottom);
            return;
        }

        string? id = Pick(canvasPx, (modifiers & ModifierKeys.Alt) != 0);
        if (id is null)
        {
            _mode = Mode.Band;
            _bandAdditive = ctrl || shift;
            _bandBase = sel.Ids.ToList();
            _bandPending = null;
            _bandMoved = false;
            return;
        }

        if (ctrl || shift)
        {
            _mode = Mode.Band;
            _bandAdditive = true;
            _bandBase = sel.Ids.ToList();
            _bandPending = id;
            _bandPendingCtrl = ctrl;
            _bandMoved = false;
            return;
        }
        if (!sel.Ids.Contains(id))
        {
            sel.SelectOnly(id);
        }
        else if (sel.Ids.Count > 1)
        {
            // C13: pressing a selected item of a multi-selection makes it the key item; a click collapses to it.
            if (sel.Ids[0] != id) sel.SetIds(sel.Ids.Where(i => i != id).Prepend(id));
            _collapse = id;
        }
        Changed?.Invoke();
        if (_drag.Begin(id, canvasPx.X, canvasPx.Y))
        {
            _mode = Mode.Drag;
            _dragPassed = false;
            _dragFrame = FrameOf(sel.Ids) ?? Rect.Empty;
        }
    }

    public void PointerMove(Point canvasPx, ModifierKeys modifiers)
    {
        if (_mode == Mode.None) { UpdateCursorText(canvasPx); return; }
        _last = canvasPx;
        switch (_mode)
        {
            case Mode.Drag:
                LiveDrag(modifiers);
                UpdateCursorText(canvasPx);
                break;
            case Mode.Band:
                if (!_bandMoved)
                {
                    double z = Zoom > 0 ? Zoom : 1;
                    if (Math.Abs(_last.X - _start.X) * z < DeadzoneScreenPx && Math.Abs(_last.Y - _start.Y) * z < DeadzoneScreenPx) return;
                    _bandMoved = true;
                    _bandPending = null;
                }
                ApplyBand();
                UpdateCursorText(canvasPx);
                break;
            case Mode.Pan:
                PanTo();
                break;
            case Mode.Resize:
                LiveResize(modifiers);
                UpdateCursorText(canvasPx);
                break;
        }
        Changed?.Invoke();
    }

    public void PointerUp(Point canvasPx, ModifierKeys modifiers)
    {
        var mode = _mode;
        if (mode == Mode.None) return;
        _last = canvasPx;
        _mode = Mode.None;
        switch (mode)
        {
            case Mode.Drag:
            {
                _drag.Cancel();
                UndoLive();
                var (dx, dy) = MoveDelta(modifiers);
                if (_dragPassed && (dx != 0 || dy != 0))
                {
                    if (BuildMove(dx, dy) is { } move) Document.Execute(move);
                }
                else if (!_dragPassed && _collapse is { } cid && Document.Selection.Ids.Contains(cid))
                {
                    Document.Selection.SelectOnly(cid);
                }
                break;
            }
            case Mode.Pan:
                PanTo();
                break;
            case Mode.Band:
                if (_bandMoved) ApplyBand();
                else if (_bandPending is { } pid)
                {
                    if (_bandPendingCtrl) Document.Selection.Toggle(pid);
                    else if (!Document.Selection.Ids.Contains(pid)) Document.Selection.SetIds(Document.Selection.Ids.Append(pid));
                }
                else if (!_bandAdditive) Document.Selection.Clear();
                break;
            case Mode.Resize:
                UndoLive();
                if (BuildResize(modifiers) is { } cmd) Document.Execute(cmd);
                break;
        }
        _guides.Clear();
        Changed?.Invoke();
    }

    public bool Key(Key key, ModifierKeys modifiers)
    {
        bool ctrl = (modifiers & ModifierKeys.Control) != 0, shift = (modifiers & ModifierKeys.Shift) != 0;
        switch (key)
        {
            case System.Windows.Input.Key.Escape:
                if (_mode != Mode.None)
                {
                    CancelGesture();
                    Changed?.Invoke();
                    return true;
                }
                if (Document.Selection.Ids.Count > 0)
                {
                    Document.Selection.Clear();
                    Changed?.Invoke();
                    return true;
                }
                return false;
            case System.Windows.Input.Key.Left: return Nudge(-1, 0, shift);
            case System.Windows.Input.Key.Right: return Nudge(1, 0, shift);
            case System.Windows.Input.Key.Up: return Nudge(0, -1, shift);
            case System.Windows.Input.Key.Down: return Nudge(0, 1, shift);
            case System.Windows.Input.Key.Delete:
            {
                if (_mode != Mode.None) CancelGesture();
                var ids = Document.Selection.Ids.Where(i => Document.Find(i) is not null && !Document.IsEffectivelyLocked(i)).ToList();
                if (ids.Count == 0) return false;
                var index = ids.Count == 1 ? Document.IndexOf(ids[0]) : -1;
                var cmds = ids.Select(i => (IEditorCommand)new DeleteElementCommand(i)).ToList();
                Document.Execute(cmds.Count == 1 ? cmds[0] : new CompositeCommand(cmds, null));
                // Select the previous element (or the first); none after a multi-delete. No status text.
                if (index >= 0 && Document.Elements.Count > 0) Document.Selection.SelectOnly(Document.Elements[Math.Max(index - 1, 0)].Id);
                else Document.Selection.Clear();
                Changed?.Invoke();
                return true;
            }
            case System.Windows.Input.Key.A when ctrl:
                Document.Selection.SelectAll();
                Changed?.Invoke();
                return true;
        }
        return false;
    }

    private bool Nudge(int dx, int dy, bool shift)
    {
        if (_mode != Mode.None) return false;
        bool ok = _nudge.Nudge(dx, dy, shift);
        if (ok) Changed?.Invoke();
        return ok;
    }

    private void CancelGesture()
    {
        UndoLive();
        _drag.Cancel();
        _guides.Clear();
        _mode = Mode.None;
    }

    private void UndoLive()
    {
        if (_live is null) return;
        _live.Undo(Document);
        _live = null;
    }

    private MoveElementsCommand? BuildMove(int dx, int dy)
    {
        var moves = Document.Selection.Ids.Where(i => Document.Find(i) is not null && !Document.IsEffectivelyLocked(i))
            .Select(i => (i, dx, dy)).ToArray();
        return moves.Length > 0 ? new MoveElementsCommand(moves) : null;
    }

    // Live preview of a move: always re-applied from the start position, never entered into history.
    private void LiveDrag(ModifierKeys modifiers)
    {
        UndoLive();
        var (dx, dy) = MoveDelta(modifiers);
        if (dx == 0 && dy == 0) return;
        var cmd = BuildMove(dx, dy);
        if (cmd is null || !cmd.CanExecute(Document)) return;
        cmd.Do(Document);
        _live = cmd;
    }

    private void LiveResize(ModifierKeys modifiers)
    {
        UndoLive();
        var cmd = BuildResize(modifiers);
        if (cmd is null || !cmd.CanExecute(Document)) return;
        cmd.Do(Document);
        _live = cmd;
    }

    // Integer move delta after deadzone and snapping; updates guides.
    private (int Dx, int Dy) MoveDelta(ModifierKeys modifiers)
    {
        _guides.Clear();
        double rx = _last.X - _start.X, ry = _last.Y - _start.Y;
        double zoom = Zoom > 0 ? Zoom : 1;
        if (!_dragPassed && Math.Sqrt(rx * rx + ry * ry) >= DeadzoneScreenPx / zoom) _dragPassed = true;
        if (!_dragPassed) return (0, 0);
        double ax = 0, ay = 0;
        if ((modifiers & ModifierKeys.Alt) == 0 && !_dragFrame.IsEmpty)
        {
            var (xs, ys) = new EdSnapper(Document).Targets(BoundsOf);
            double thr = EdSnapper.ThresholdScreenPx / zoom;
            double l = _dragFrame.Left + rx, t = _dragFrame.Top + ry, w = _dragFrame.Width, h = _dragFrame.Height;
            var sx = EdSnapper.SnapAxis(new[] { l, l + w / 2, l + w }, xs, thr);
            var sy = EdSnapper.SnapAxis(new[] { t, t + h / 2, t + h }, ys, thr);
            ax = sx.D; ay = sy.D;
            if (sx.Guide is { } gx) _guides.Add((true, gx));
            if (sy.Guide is { } gy) _guides.Add((false, gy));
        }
        return ((int)Math.Round(rx + ax, MidpointRounding.AwayFromZero), (int)Math.Round(ry + ay, MidpointRounding.AwayFromZero));
    }

    private void ApplyBand()
    {
        var r = new Rect(_start, _last);
        // Intersecting (not fully inside), measured with the render geometry context.
        var hits = Document.Elements.Where(e => Document.IsEffectivelyVisible(e.Id) && !Document.IsEffectivelyLocked(e.Id))
            .Where(e => { var bb = BoundsOf(e); return bb.L <= r.Right && bb.R >= r.Left && bb.T <= r.Bottom && bb.B >= r.Top; })
            .Select(e => e.Id).ToList();
        Document.Selection.SetIds(_bandAdditive ? _bandBase.Concat(hits) : hits);
    }

    private (double L, double T, double R, double B) BoundsOf(OpenElement e) => ElementGeometry.Bounds(e, _ctx?.Invoke());

    private Rect? FrameOf(IEnumerable<string> ids)
    {
        Rect? acc = null;
        foreach (var id in ids)
        {
            if (Document.Find(id) is not { } e) continue;
            var b = BoundsOf(e);
            var r = new Rect(new Point(b.L, b.T), new Point(b.R, b.B));
            acc = acc is { } a ? Rect.Union(a, r) : r;
        }
        return acc;
    }

    internal string? Pick(Point p, bool alt)
    {
        if (_ctx?.Invoke() is null && _hit.Pick(p.X, p.Y, alt) is { } exact) return exact;
        var ctx = _ctx?.Invoke();
        var hits = new List<(OpenElement E, double Area)>();
        for (int i = Document.Elements.Count - 1; i >= 0; i--)
        {
            var e = Document.Elements[i];
            if (!Document.IsEffectivelyVisible(e.Id) || Document.IsEffectivelyLocked(e.Id)) continue;
            if (e is OpenRingElement r)
            {
                var (ox, oy) = ElementGeometry.Origin(e);
                if (ArcHit.OnRing(p.X, p.Y, ox, oy, r.Diameter, r.Thickness)) hits.Add((e, (double)r.Diameter * r.Diameter));
                continue;
            }
            var b = BoundsOf(e);
            if (ElementGeometry.Contains(e, p.X, p.Y, ctx)
                || (p.X >= b.L - HitSlop && p.X <= b.R + HitSlop && p.Y >= b.T - HitSlop && p.Y <= b.B + HitSlop))
                hits.Add((e, Math.Max(0, (b.R - b.L) * (b.B - b.T))));
        }
        if (hits.Count == 0) return null;
        if (alt)
        {
            int at = _altPick is { } last && last.P == p ? hits.FindIndex(h => h.E.Id == last.Id) : -1;
            string next = hits[(at + 1) % hits.Count].E.Id;
            _altPick = (p, next);
            return next;
        }
        // C10: topmost wins, except that a ring competes with the others by smallest area.
        if (hits.Any(h => h.E is OpenRingElement)) return hits.OrderBy(h => h.Area).First().E.Id; // stable: topmost first on ties
        return hits[0].E.Id;
    }

    private string? HitHandle(Point p)
    {
        string? best = null;
        double bestD = double.MaxValue;
        // A selection whose id no longer exists has no frame; nothing to hit.
        if (SelectionFrame() is not { } fr) return null;
        double slop = Math.Min(HandleSlop / (Zoom > 0 ? Zoom : 1), Math.Max(0.5, Math.Min(fr.Width, fr.Height) / 2));
        foreach (var (name, pt) in HandlePoints())
        {
            double d = Math.Max(Math.Abs(pt.X - p.X), Math.Abs(pt.Y - p.Y));
            if (d <= slop && d < bestD) (best, bestD) = (name, d);
        }
        return best;
    }

    private IEditorCommand? BuildResize(ModifierKeys modifiers)
    {
        var el = Document.Find(_resizeId);
        if (el is null) return null;
        bool keepRatio = (modifiers & ModifierKeys.Shift) != 0 || el is OpenImageElement;
        double dx = _last.X - _start.X, dy = _last.Y - _start.Y;
        double w0 = _resizeBox.R - _resizeBox.L, h0 = _resizeBox.B - _resizeBox.T;
        bool west = _handle.Contains('W'), east = _handle.Contains('E');
        bool north = _handle.Contains('N'), south = _handle.Contains('S');
        _guides.Clear();
        if ((modifiers & ModifierKeys.Alt) == 0 && !keepRatio)
        {
            var (xs, ys) = new EdSnapper(Document).Targets(BoundsOf);
            double thr = EdSnapper.ThresholdScreenPx / (Zoom > 0 ? Zoom : 1);
            if (east || west)
            {
                double line = (east ? _resizeBox.R : _resizeBox.L) + dx;
                var s = EdSnapper.SnapAxis(new[] { line }, xs, thr);
                dx += s.D;
                if (s.Guide is { } g) _guides.Add((true, g));
            }
            if (north || south)
            {
                double line = (south ? _resizeBox.B : _resizeBox.T) + dy;
                var s = EdSnapper.SnapAxis(new[] { line }, ys, thr);
                dy += s.D;
                if (s.Guide is { } g) _guides.Add((false, g));
            }
        }
        double w = w0 + (east ? dx : west ? -dx : 0);
        double h = h0 + (south ? dy : north ? -dy : 0);
        if (keepRatio && w0 > 0 && h0 > 0)
        {
            double s = (east || west) && (north || south) ? Math.Max(w / w0, h / h0)
                : (east || west) ? w / w0 : h / h0;
            w = w0 * s;
            h = h0 * s;
        }
        int iw = Math.Max((int)MinSize, (int)Math.Round(w)), ih = Math.Max((int)MinSize, (int)Math.Round(h));
        bool isForecastBox = el is OpenWeatherElement wxBox && wxBox.DisplayMode is "forecast3Row" or "forecast3Col";
        IEditorCommand? size = el switch
        {
            OpenImageElement or OpenChartElement => TransformController.ResizeBox(Document, el.Id, iw, ih, keepRatio),
            OpenWeatherElement when isForecastBox => new CompositeCommand(new IEditorCommand[]
            {
                new SetPropertyCommand(el.Id, "Width", iw),
                new SetPropertyCommand(el.Id, "Height", ih),
            }, null),
            OpenRingElement => TransformController.ResizeRing(Document, el.Id, Math.Max(iw, ih)),
            OpenNeedleElement => TransformController.ResizeNeedle(Document, el.Id, Math.Max(iw, ih)),
            OpenBarElement => TransformController.ResizeBar(Document, el.Id, iw, ih),
            OpenLabelElement or OpenDateTimeElement or OpenWeatherElement => TextSize(el, iw, ih, east || west, north || south),
            _ => null,
        };
        if (size is null) return null;
        var cmds = new List<IEditorCommand> { size };
        int mx = west ? (int)Math.Round(w0 - iw) : 0, my = north ? (int)Math.Round(h0 - ih) : 0;
        if ((isForecastBox || el is not (OpenLabelElement or OpenDateTimeElement or OpenWeatherElement)) && (mx != 0 || my != 0))
            cmds.Add(new MoveElementsCommand(new[] { (el.Id, mx, my) }));
        return cmds.Count == 1 ? cmds[0] : new CompositeCommand(cmds, null);
    }

    // Text kinds: vertical drag part font-fits the height; horizontal part sets Width on a label only (datetime/weather W is display-only). One command.
    private IEditorCommand? TextSize(OpenElement el, int iw, int ih, bool horiz, bool vert)
    {
        var cmds = new List<IEditorCommand>();
        if (horiz && el is OpenLabelElement) cmds.Add(new SetPropertyCommand(el.Id, "Width", iw));
        if (vert && TransformController.ResizeTextToHeight(Document, el.Id, ih,
                e => { var b = ElementGeometry.Bounds(e, _ctx?.Invoke()); return b.Bottom - b.Top; }) is { } fit) cmds.Add(fit);
        return cmds.Count == 0 ? null : cmds.Count == 1 ? cmds[0] : new CompositeCommand(cmds, null);
    }
}
