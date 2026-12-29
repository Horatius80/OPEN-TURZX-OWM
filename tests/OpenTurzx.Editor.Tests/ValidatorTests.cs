// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using Xunit;

namespace OpenTurzx.Editor.Tests;

// A28 (E39) validation panel: S03 sec 6 warnings listed, click-to-select. RED in E2.
public sealed class ValidatorTests
{
    [Fact]
    public void A28_ValidationPanel_ListsUnknownKindWarningAndSelectsElementOnClick()
    {
        var doc = AssetFixtures.Doc(new FakeClock(),
            AssetFixtures.Theme("{\"kind\":\"hologram\",\"id\":\"h1\"}", EditorTestKit.Label("l1")));
        var validator = new Validator();

        IReadOnlyList<ValidationItem> items = validator.Validate(doc);

        Assert.Contains(items, i => i.Code == "W-KIND" && i.ElementId == "h1");
        ValidationItem warning = items.Single(i => i.Code == "W-KIND");
        Assert.Equal(ValidationSeverity.Warning, warning.Severity);
        Assert.True(validator.SelectFor(doc, warning));
        Assert.Equal(new[] { "h1" }, doc.Selection.Ids.ToArray());
    }
}
