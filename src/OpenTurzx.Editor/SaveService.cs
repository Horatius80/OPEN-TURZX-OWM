// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.IO;
using OpenTurzx.Core.OpenTheme;

namespace OpenTurzx.Editor;

public sealed record SaveResult(bool Success, string? Error);

// Save: temp file in the same folder, then atomic Replace (sec 3.1); success deletes recovery files (sec 3.4).
// The seam's Replace creates the destination when it does not exist yet.
public sealed class SaveService(IEditorFileSystem fileSystem, AutosaveService autosave)
{
    public IEditorFileSystem FileSystem { get; } = fileSystem;
    public AutosaveService Autosave { get; } = autosave;

    public static string RestorePath(string path) =>
        Path.Combine(Path.GetDirectoryName(path) ?? "", "restore", Path.GetFileName(path));

    public SaveResult Save(EditorDocument document, string path, string recoveryKey)
    {
        string temp = path + ".tmp";
        byte[] bytes;
        try
        {
            using var ms = new MemoryStream();
            OpenThemeWriter.Save(document.Model, ms);
            bytes = ms.ToArray();
            FileSystem.WriteAllBytes(temp, bytes);
            FileSystem.Replace(temp, path);
        }
        catch (Exception ex)
        {
            TryDelete(temp);
            return new SaveResult(false, ex.Message);
        }
        Autosave.Discard(recoveryKey);

        // The theme is already saved: a failing restore copy is reported, not fatal.
        string copy = RestorePath(path);
        string copyTemp = copy + ".tmp";
        try
        {
            FileSystem.CreateDirectory(Path.GetDirectoryName(copy)!);
            FileSystem.WriteAllBytes(copyTemp, bytes);
            FileSystem.Replace(copyTemp, copy);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(copyTemp);
            return new SaveResult(true, ex.Message);
        }
        return new SaveResult(true, null);
    }

    public SaveResult Restore(string path)
    {
        string copy = RestorePath(path);
        if (!FileSystem.Exists(copy))
        {
            return new SaveResult(false, null);
        }
        string temp = path + ".tmp";
        try
        {
            FileSystem.WriteAllBytes(temp, FileSystem.ReadAllBytes(copy));
            FileSystem.Replace(temp, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(temp);
            return new SaveResult(false, ex.Message);
        }
        return new SaveResult(true, null);
    }

    private void TryDelete(string temp)
    {
        try
        {
            if (FileSystem.Exists(temp))
            {
                FileSystem.Delete(temp);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
            // A read-only or locked .tmp is a leftover only; Save/Restore must not throw from cleanup.
        }
    }
}
