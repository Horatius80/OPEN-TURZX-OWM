// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.OpenTheme;

namespace OpenTurzx.Editor;

// S15 2.1 Background > Colour / Transparent / Image / Video. Index-0 image/video is replaced; one video max.
public static class BackgroundTool
{
    public static IEditorCommand? SetColour(EditorDocument document, string argbHex)
    {
        string hex = argbHex.TrimStart('#');
        if (hex.Length == 8)
        {
            hex = hex[2..];
        }
        return Make(document, "#FF" + hex.ToUpperInvariant(), null, false);
    }

    public static IEditorCommand? SetTransparent(EditorDocument document) => Make(document, "#00000000", null, false);

    public static IEditorCommand? SetImage(EditorDocument document, string assetName)
    {
        var im = (OpenImageElement)ElementFactory.Create(document, "image")!;
        im.Source = assetName;
        im.X = 0;
        im.Y = 0;
        im.Width = document.Model.Canvas.Width;
        im.Height = document.Model.Canvas.Height;
        im.Visible = true;
        return Make(document, null, im, false);
    }

    public static IEditorCommand? SetVideo(EditorDocument document, string assetName) => SetVideo(document, assetName, null);

    public static IEditorCommand? SetVideo(EditorDocument document, string assetName, string? stillAssetName)
    {
        var v = (OpenVideoElement)ElementFactory.Create(document, "video")!;
        v.Source = assetName;
        v.Still = stillAssetName;
        v.Fit = "cover";
        v.X = 0;
        v.Y = 0;
        v.Turn = 0;
        v.Visible = true;
        return Make(document, null, v, true);
    }

    private static IEditorCommand Make(EditorDocument document, string? background, OpenElement? inserted, bool video)
    {
        List<OpenElement> oldElements = document.Model.Elements.ToList();
        string oldBackground = document.Model.Background;
        return new ActionCommand(
            d =>
            {
                var list = d.Model.Elements.ToList();
                if (list.Count > 0 && list[0] is OpenImageElement or OpenVideoElement)
                {
                    list.RemoveAt(0);
                }
                if (video)
                {
                    list.RemoveAll(e => e is OpenVideoElement);
                }
                if (inserted is not null)
                {
                    list.Insert(0, inserted);
                }
                d.Model.Elements = list;
                if (background is not null)
                {
                    d.Model.Background = background;
                }
            },
            d =>
            {
                d.Model.Elements = oldElements.ToList();
                d.Model.Background = oldBackground;
            },
            1024 + 64L * oldElements.Count);
    }
}
