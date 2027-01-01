// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Threading.Tasks;
using OpenTurzx.App.Imaging;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.Core.OpenTheme;
using Xunit;

namespace OpenTurzx.App.Tests.Imaging;

// T1325 (R5-A6): a theme the loader refuses keeps the placeholder and leaves no faulted task.
[Collection("Views")]
public sealed class ThemeThumbnailLoadErrorTests
{
    [Fact]
    public async Task RefusedTheme_CompletesAndKeepsThePlaceholder()
    {
        string dir = Path.Combine(Path.GetTempPath(), "otx-thumb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "theme.json"), "{}");
        var previous = ThemeThumbnails.FolderOf;
        try
        {
            Assert.Throws<OpenThemeLoadException>(() => OpenThemeLoader.LoadFolder(dir));
            ThemeThumbnails.FolderOf = _ => dir;
            var item = new ThemeItem(0, "refused");
            var placeholder = item.Thumbnail;

            Task load = ThemeThumbnails.LoadAsync(item, "refused");
            await load;

            Assert.True(load.IsCompletedSuccessfully);
            Assert.Same(placeholder, item.Thumbnail);
        }
        finally
        {
            ThemeThumbnails.FolderOf = previous;
            Directory.Delete(dir, recursive: true);
        }
    }
}
