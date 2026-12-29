// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenTurzx.Editor;

namespace OpenTurzx.Editor.Tests;

// In-memory IEditorFileSystem seam (sec 3.1 atomic save, 3.2 import source, 3.4 recovery folder).
internal class FakeEditorFileSystem : IEditorFileSystem
{
    public Dictionary<string, byte[]> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> AttemptedWrites { get; } = new();
    public List<string> WrittenPaths { get; } = new();
    public string? FailWritesContaining { get; set; }
    // Set to make Replace fail (a failed export then leaves the temp file behind unless the service cleans it).
    public Exception? ReplaceFailure { get; set; }
    public HashSet<string> ReadOnlyDeletes { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool Exists(string path) => Files.ContainsKey(path);

    public byte[] ReadAllBytes(string path) => Files[path];

    public void WriteAllBytes(string path, byte[] bytes)
    {
        AttemptedWrites.Add(path);
        if (FailWritesContaining is not null && path.Contains(FailWritesContaining, StringComparison.OrdinalIgnoreCase))
            throw new IOException("injected write failure");
        Files[path] = bytes;
        WrittenPaths.Add(path);
    }

    public virtual void Replace(string sourcePath, string destinationPath)
    {
        if (ReplaceFailure is not null)
            throw ReplaceFailure;
        Files[destinationPath] = Files[sourcePath];
        Files.Remove(sourcePath);
        WrittenPaths.Add(destinationPath);
    }

    public void Delete(string path)
    {
        if (ReadOnlyDeletes.Contains(path))
            throw new UnauthorizedAccessException("injected read-only delete");
        Files.Remove(path);
    }

    public IReadOnlyList<string> ListFiles(string folder, string searchPattern) =>
        Files.Keys
            .Where(k => string.Equals(Path.GetDirectoryName(k), folder, StringComparison.OrdinalIgnoreCase))
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

    public void CreateDirectory(string path)
    {
    }
}
