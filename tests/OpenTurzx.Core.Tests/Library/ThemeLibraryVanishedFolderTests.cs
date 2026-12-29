// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace OpenTurzx.Core.Tests.Library;

/// <summary>
/// T906: ThemeIds must survive a folder that vanishes during enumeration.
/// </summary>
public class ThemeLibraryVanishedFolderTests : IDisposable
{
    private readonly string _tempRoot;

    public ThemeLibraryVanishedFolderTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"turzx_vanished_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try
            {
                Directory.Delete(_tempRoot, true);
            }
            catch
            {
                // Ignore cleanup errors
            }
        }
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void ThemeIdsFrom_WithOneExistingAndOneMissingParent_ReturnsExistingIdsWithoutThrowing()
    {
        // Arrange: create two parent folders, each containing a theme subdirectory
        string existingParent = Path.Combine(_tempRoot, "parent1");
        string missingParent = Path.Combine(_tempRoot, "parent2");

        Directory.CreateDirectory(existingParent);
        Directory.CreateDirectory(missingParent);

        // Create theme folders inside each parent
        Directory.CreateDirectory(Path.Combine(existingParent, "theme1"));
        File.WriteAllText(Path.Combine(existingParent, "theme1", "theme.json"), "{}");

        Directory.CreateDirectory(Path.Combine(missingParent, "theme2"));
        File.WriteAllText(Path.Combine(missingParent, "theme2", "theme.json"), "{}");

        // Create the list of parents, then delete one
        var parents = new List<string> { existingParent, missingParent };
        Directory.Delete(missingParent, true);

        // Act: call ThemeIdsFrom - should not throw when missingParent is enumerated
        var result = OpenTurzx.Core.Library.ThemeLibrary.ThemeIdsFrom(parents);

        // Assert: returns only the existing theme id
        Assert.NotNull(result);
        Assert.Single(result);
        Assert.Equal("theme1", result[0]);
    }

    [Fact]
    public void ThemeIdsFrom_WithAllMissingParents_ReturnsEmptyListWithoutThrowing()
    {
        // Arrange: create parents that will be deleted
        string parent1 = Path.Combine(_tempRoot, "theme1");
        string parent2 = Path.Combine(_tempRoot, "theme2");

        Directory.CreateDirectory(parent1);
        Directory.CreateDirectory(parent2);

        File.WriteAllText(Path.Combine(parent1, "theme.json"), "{}");
        File.WriteAllText(Path.Combine(parent2, "theme.json"), "{}");

        var parents = new List<string> { parent1, parent2 };
        Directory.Delete(parent1, true);
        Directory.Delete(parent2, true);

        // Act
        var result = OpenTurzx.Core.Library.ThemeLibrary.ThemeIdsFrom(parents);

        // Assert
        Assert.NotNull(result);
        Assert.Empty(result);
    }

    [Fact]
    public void ThemeIdsFrom_PreservesOrderAndDistinct()
    {
        // Arrange: create multiple theme folders with some duplicates
        string parent1 = Path.Combine(_tempRoot, "parent1");
        string parent2 = Path.Combine(_tempRoot, "parent2");

        Directory.CreateDirectory(parent1);
        Directory.CreateDirectory(parent2);

        // Same theme in both parents
        File.WriteAllText(Path.Combine(parent1, "theme1.json"), "{}");
        Directory.CreateDirectory(Path.Combine(parent1, "shared"));
        File.WriteAllText(Path.Combine(parent1, "shared", "theme.json"), "{}");

        Directory.CreateDirectory(Path.Combine(parent2, "unique"));
        File.WriteAllText(Path.Combine(parent2, "unique", "theme.json"), "{}");
        Directory.CreateDirectory(Path.Combine(parent2, "shared"));
        File.WriteAllText(Path.Combine(parent2, "shared", "theme.json"), "{}");

        var parents = new List<string> { parent1, parent2 };

        // Act
        var result = OpenTurzx.Core.Library.ThemeLibrary.ThemeIdsFrom(parents);

        // Assert: ordered, distinct, only valid themes
        Assert.NotNull(result);
        Assert.Equal(2, result.Count);
        Assert.Equal("shared", result[0]); // alphabetically first
        Assert.Equal("unique", result[1]);

        // Verify no duplicates
        var distinct = result.Distinct(StringComparer.Ordinal).ToList();
        Assert.Equal(result.Count, distinct.Count);

        // Verify order
        var sorted = result.OrderBy(x => x, StringComparer.Ordinal).ToList();
        Assert.Equal(sorted, result.ToList());
    }
}