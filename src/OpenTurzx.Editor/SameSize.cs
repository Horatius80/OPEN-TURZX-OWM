// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.OpenTheme;

namespace OpenTurzx.Editor;

public enum SizeMode { Width, Height, Both }

public sealed record SameSizeResult(IEditorCommand? Command, int Skipped);

// One undo step that applies/reverts a set of closures (used by SameSize and Background).
internal sealed class ActionCommand(Action<EditorDocument> doIt, Action<EditorDocument> undoIt, long bytes = 256) : IEditorCommand
{
    public string? MergeKey => null;
    public long EstimatedBytes => bytes;
    public bool CanExecute(EditorDocument document) => true;
    public void Do(EditorDocument document) => doIt(document);
    public void Undo(EditorDocument document) => undoIt(document);
}

// S15 2.1 Align > same width / same height / same size. Primary = reference, never modified.
public static class SameSizeTool
{
    public static SameSizeResult SameSize(EditorDocument document, IReadOnlyList<string> ids, string primaryId, SizeMode mode)
    {
        var distinct = ids.Distinct().ToList();
        OpenElement? primary = document.Find(primaryId);
        if (primary is null || distinct.Count < 2)
        {
            return new SameSizeResult(null, 0);
        }
        var (pw, ph) = ElementGeometry.BoxSize(primary);
        // Sizes outside 1..8192 make the saved theme unreadable.
        int w = (int)Math.Clamp(Math.Round(pw), 1, 8192), h = (int)Math.Clamp(Math.Round(ph), 1, 8192);
        bool wantW = mode != SizeMode.Height, wantH = mode != SizeMode.Width;
        int skipped = 0;
        var doers = new List<Action>();
        var undoers = new List<Action>();

        foreach (string id in distinct)
        {
            if (id == primaryId || document.Find(id) is not { } e || document.IsEffectivelyLocked(id))
            {
                continue;
            }
            switch (e)
            {
                case OpenImageElement im:
                {
                    int nw = wantW ? w : im.Width, nh = wantH ? h : im.Height, ow = im.Width, oh = im.Height;
                    if (nw != ow || nh != oh)
                    {
                        doers.Add(() => (im.Width, im.Height) = (nw, nh));
                        undoers.Add(() => (im.Width, im.Height) = (ow, oh));
                    }
                    break;
                }
                case OpenChartElement c:
                {
                    int nw = wantW ? w : c.Width, nh = wantH ? h : c.Height, ow = c.Width, oh = c.Height;
                    if (nw != ow || nh != oh)
                    {
                        doers.Add(() => (c.Width, c.Height) = (nw, nh));
                        undoers.Add(() => (c.Width, c.Height) = (ow, oh));
                    }
                    break;
                }
                case OpenRingElement r:
                {
                    if (primary is OpenRingElement pr && pr.Diameter != r.Diameter)
                    {
                        skipped++;
                        break;
                    }
                    int? nd = mode switch
                    {
                        SizeMode.Width => w,
                        SizeMode.Height => h,
                        _ => Math.Abs(pw - ph) >= 1 ? null : w,
                    };
                    if (nd is null)
                    {
                        skipped++;
                    }
                    else if (nd.Value != r.Diameter)
                    {
                        int od = r.Diameter, v = nd.Value;
                        doers.Add(() => r.Diameter = v);
                        undoers.Add(() => r.Diameter = od);
                    }
                    break;
                }
                case OpenNeedleElement n:
                {
                    int? nd = mode switch
                    {
                        SizeMode.Width => w,
                        SizeMode.Height => h,
                        _ => Math.Abs(pw - ph) >= 1 ? null : w,
                    };
                    if (nd is null)
                    {
                        skipped++;
                    }
                    else if (nd.Value != n.Diameter)
                    {
                        int od = n.Diameter, v = Math.Clamp(nd.Value, 24, 4096);
                        doers.Add(() => n.Diameter = v);
                        undoers.Add(() => n.Diameter = od);
                    }
                    break;
                }
                case OpenBarElement b:
                {
                    bool vertical = b.Direction is "ttb" or "btt";
                    int ol = b.Length, ot = b.Thickness, nl = ol, nt = ot;
                    if (wantW)
                    {
                        if (vertical) nt = w; else nl = w;
                    }
                    if (wantH)
                    {
                        if (vertical) nl = h; else nt = h;
                    }
                    if (nl != ol || nt != ot)
                    {
                        doers.Add(() => (b.Length, b.Thickness) = (nl, nt));
                        undoers.Add(() => (b.Length, b.Thickness) = (ol, ot));
                    }
                    break;
                }
                case OpenLabelElement lb:
                {
                    if (!wantH)
                    {
                        skipped++;
                        break;
                    }
                    double cur = ElementGeometry.BoxSize(lb).H;
                    int os = lb.Font.Size;
                    int ns = cur > 0 ? Math.Max(1, (int)Math.Round(os * h / cur)) : os;
                    if (ns != os)
                    {
                        doers.Add(() => lb.Font.Size = ns);
                        undoers.Add(() => lb.Font.Size = os);
                    }
                    break;
                }
                default:
                    skipped++;
                    break;
            }
        }
        if (doers.Count == 0)
        {
            return new SameSizeResult(null, skipped);
        }
        undoers.Reverse();
        var cmd = new ActionCommand(_ => doers.ForEach(a => a()), _ => undoers.ForEach(a => a()), 64 + 32L * doers.Count);
        return new SameSizeResult(cmd, skipped);
    }
}
