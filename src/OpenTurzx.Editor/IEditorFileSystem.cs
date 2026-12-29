// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Collections.Generic;

namespace OpenTurzx.Editor;

// File seam for E3 (sec 3.1 atomic save, 3.2 import source, 3.4 recovery folder).
// Tests inject an in-memory fake; the app injects the disk implementation.
public interface IEditorFileSystem
{
    bool Exists(string path);
    byte[] ReadAllBytes(string path);
    void WriteAllBytes(string path, byte[] bytes);
    void Replace(string sourcePath, string destinationPath);
    void Delete(string path);
    IReadOnlyList<string> ListFiles(string folder, string searchPattern);
    void CreateDirectory(string path);
}
