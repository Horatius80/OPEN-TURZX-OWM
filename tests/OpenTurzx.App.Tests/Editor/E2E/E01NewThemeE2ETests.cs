// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows;
using OpenTurzx.App.Editor;
using OpenTurzx.App.Editor.Dialogs;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor.E2E;

// T511 / S50 E01: New theme (name + preset size + orientation + default bg) -> state -> Save As -> reopen.
[Collection("Views")]
[Trait("Category", "E2E")]
public class E01NewThemeE2ETests
{
    private static int DistinctColourCount(string path)
    {
        using var fs = File.OpenRead(path);
        var decoder = new PngBitmapDecoder(fs, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var src = new FormatConvertedBitmap(decoder.Frames[0], PixelFormats.Bgra32, null, 0);
        int w = src.PixelWidth, h = src.PixelHeight, stride = w * 4;
        var px = new byte[stride * h];
        src.CopyPixels(px, stride, 0);
        var seen = new System.Collections.Generic.HashSet<int>();
        for (int i = 0; i < px.Length; i += 4)
            seen.Add(BitConverter.ToInt32(px, i));
        return seen.Count;
    }

    [Theory]
    [InlineData(1920, 480, true, 480, 1920)]
    [InlineData(1920, 480, false, 1920, 480)]
    public void E01_NewTheme_ThenSaveReopen_KeepsNameAndSize(int presetW, int presetH, bool vertical, int expW, int expH)
    {
        const string name = "E01 Theme";
        string tmp = EditorE2EKit.TempDir();
        using var ui = new UiSession();
        var oldW = NewThemeDialog.DeviceW;
        var oldH = NewThemeDialog.DeviceH;
        EditorWindow? first = null, reopened = null;
        EditorWindowOpener? opener = null;
        try
        {
            NewThemeDialog.DeviceW = presetW;
            NewThemeDialog.DeviceH = presetH;
            (first, opener) = EditorE2EKit.OpenEditor(ui);
            ui.Invoke(() =>
            {
                first.NewDialogFactory = () =>
                {
                    var d = new NewThemeDialog { WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000, Top = -32000, ShowActivated = false };
                    d.Loaded += (_, _) =>
                    {
                        EditorE2EKit.SetValue(ui, d, "Edt.Dlg.NewTheme.Name", name);
                        EditorE2EKit.SelectItem(ui, d, vertical ? "Edt.Dlg.NewTheme.OrientV" : "Edt.Dlg.NewTheme.OrientH");
                        EditorE2EKit.Invoke(ui, d, "Edt.Dlg.NewTheme.Ok");
                    };
                    return d;
                };
                return true;
            });
            EditorE2EKit.Invoke(ui, first, "Edt.New");

            EditorWindow? created = null;
            var deadline = DateTime.UtcNow.AddSeconds(8);
            while (DateTime.UtcNow < deadline && created is null)
            {
                created = ui.Invoke(() => opener.Windows.FirstOrDefault(x => !ReferenceEquals(x, first)));
                if (created is null) Thread.Sleep(50);
            }
            Assert.NotNull(created);
            var doc = ui.Invoke(() => created!.Document)!;
            Assert.Equal(name, doc.Model.Name);
            Assert.Equal(expW, doc.Model.Canvas.Width);
            Assert.Equal(expH, doc.Model.Canvas.Height);
            Assert.False(doc.History.CanUndo);
            Assert.Equal(0, doc.History.UndoDepth);
            Assert.True(doc.History.IsAtSavedPoint);

            var canvas = ui.Invoke(() => EditorE2EKit.FindById(created!, "Edt.Canvas")) ?? throw new InvalidOperationException("Edt.Canvas missing");
            string pngDir = EditorE2EKit.EvidenceDir("E01");
            string png = Path.Combine(pngDir, $"E01-{expW}x{expH}.png");
            EditorE2EKit.CapturePng(ui, canvas, png);
            Assert.True(new FileInfo(png).Length > 0);
            string winPng = Path.Combine(pngDir, $"E01-{expW}x{expH}-window.png");
            EditorE2EKit.CaptureWindowPng(ui, created!, winPng);
            Assert.True(new FileInfo(winPng).Length > 0);
            Assert.True(DistinctColourCount(winPng) > 1, "window PNG is uniform (1 colour)");

            // Product rule (EditorViewModel.ValidateSave): an element-less theme cannot be saved (edt.msg.save.empty); add one label first.
            ui.Invoke(() =>
            {
                var el = ElementFactory.Create(doc, "label") ?? throw new InvalidOperationException("ElementFactory returned null.");
                doc.Execute(new AddElementCommand(el));
                return true;
            });
            string file = Path.Combine(tmp, "e01.otheme");
            EditorE2EKit.SaveTo(ui, created!, file);
            Assert.True(File.Exists(file));
            var (rw, rdoc) = EditorE2EKit.ReopenAndLoad(ui, file);
            reopened = rw;
            // T749: SaveAs renames the theme to the saved file name (EditorViewModel.cs:288), so the
            // reopened theme is called after the file ("e01"), not after the name typed in New Theme.
            Assert.Equal("e01", rdoc.Model.Name);
            Assert.Equal(expW, rdoc.Model.Canvas.Width);
            Assert.Equal(expH, rdoc.Model.Canvas.Height);
            Assert.Single(rdoc.Model.Elements);
        }
        finally
        {
            EditorE2EKit.CloseAll(ui, opener, first, reopened);
            NewThemeDialog.DeviceW = oldW;
            NewThemeDialog.DeviceH = oldH;
            try { Directory.Delete(tmp, true); } catch (IOException) { /* temp cleanup only */ }
        }
    }
}
