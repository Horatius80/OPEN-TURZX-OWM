// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using OpenTurzx.Editor;

namespace OpenTurzx.App.Views;

// Disk implementation of the editor file seam (S11 3.1 atomic save, 3.4 recovery folder).
internal sealed class DiskEditorFileSystem : IEditorFileSystem
{
    public bool Exists(string path) => File.Exists(path);

    public byte[] ReadAllBytes(string path) => File.ReadAllBytes(path);

    public void WriteAllBytes(string path, byte[] bytes) => File.WriteAllBytes(path, bytes);

    public void Replace(string sourcePath, string destinationPath) => File.Move(sourcePath, destinationPath, true);

    public void Delete(string path)
    {
        if (File.Exists(path)) File.Delete(path);
    }

    public IReadOnlyList<string> ListFiles(string folder, string searchPattern) =>
        Directory.Exists(folder) ? Directory.GetFiles(folder, searchPattern) : Array.Empty<string>();

    public void CreateDirectory(string path) => Directory.CreateDirectory(path);
}

internal sealed class SystemEditorClock : IEditorClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}
