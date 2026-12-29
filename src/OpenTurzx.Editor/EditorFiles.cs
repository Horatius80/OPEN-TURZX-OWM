// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.IO;
using OpenTurzx.Core.OpenTheme;

namespace OpenTurzx.Editor;

// Opens a .otheme into an EditorDocument (sec 3.1). Unknown properties are kept by the S03 loader.
public sealed class EditorFiles(IEditorFileSystem fileSystem, IEditorClock clock)
{
    public IEditorFileSystem FileSystem { get; } = fileSystem;
    public IEditorClock Clock { get; } = clock;

    // Null when the file is missing or S03 validation refuses it.
    public EditorDocument? Open(string path)
    {
        try
        {
            if (!FileSystem.Exists(path))
            {
                return null;
            }
            using var ms = new MemoryStream(FileSystem.ReadAllBytes(path));
            return new EditorDocument(OpenThemeLoader.Load(ms), Clock);
        }
        catch (Exception ex) when (ex is OpenThemeLoadException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
