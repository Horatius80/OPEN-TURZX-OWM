// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using OpenTurzx.App.Editor;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// T353 (A-115, A-122, A-125; UD:40 Q2): invalid numeric text in a property box gives a status message and keeps the
// old value; a number outside the range is clamped to the safe range.
[Collection("Views")]
public class EditorValueRangeTests
{
    private const string Invalid = "Invalid value.";

    private sealed class FixedClock : IEditorClock { public DateTimeOffset UtcNow => new(2026, 12, 20, 0, 0, 0, TimeSpan.Zero); }

    private static LocalizationService EnLoc()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "lang", "en.json")))
                return new(new LocalizationOptions { ShippedDir = Path.Combine(d.FullName, "lang"), Setting = "en" });
        throw new FileNotFoundException("lang/en.json");
    }

    private static FrameworkElement? Find(DependencyObject root, string id)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is FrameworkElement f && AutomationProperties.GetAutomationId(f) == id) return f;
            if (Find(child, id) is { } hit) return hit;
        }
        return null;
    }

    // Fields with fixed values are choices, so an invalid value cannot be typed.
    [Theory]
    [InlineData("video", "fit", true)]
    [InlineData("video", "turn", true)]
    [InlineData("video", "portraitMode", false)]
    [InlineData("weather", "field", true)]
    public void FixedValueField_IsAChoice_NotFreeText(string kind, string field, bool list)
    {
        using var ui = new UiSession();
        var window = ui.ShowOffscreen(() =>
        {
            var doc = new EditorDocument(new OpenThemeDocument { Name = "Test", Canvas = new OpenCanvas { Width = 320, Height = 240 } }, new FixedClock());
            var el = ElementFactory.Create(doc, kind) ?? throw new InvalidOperationException(kind);
            doc.Model.Elements = new List<OpenElement> { el };
            doc.Selection.SelectOnly(el.Id);
            var win = new EditorWindow(doc, "t353") { Loc = EnLoc() };
            win.UpdateLayout();
            return (Window)win;
        });
        ui.Invoke(() =>
        {
            var box = Find(window, "Edt.Prop." + field);
            if (list)
            {
                var combo = Assert.IsType<ComboBox>(box);
                Assert.False(combo.IsEditable);
                Assert.True(combo.Items.Count > 1);
            }
            else
            {
                Assert.IsType<CheckBox>(box);
            }
            return true;
        });
    }

    // Types text into the box, presses Enter and returns what the status strip and the box show afterwards.
    private static (string Message, string Before, string After, bool Edited) Commit(string? kind, string field, string text)
    {
        using var ui = new UiSession();
        EditorDocument? doc = null;
        var window = ui.ShowOffscreen(() =>
        {
            doc = new EditorDocument(new OpenThemeDocument { Name = "Test", Canvas = new OpenCanvas { Width = 320, Height = 240 } }, new FixedClock());
            if (kind is not null) // null = theme panel (nothing selected)
            {
                var el = ElementFactory.Create(doc, kind) ?? throw new InvalidOperationException(kind);
                doc.Model.Elements = new List<OpenElement> { el };
                doc.Selection.SelectOnly(el.Id);
            }
            var win = new EditorWindow(doc, "t353") { Loc = EnLoc() };
            win.UpdateLayout();
            return (Window)win;
        });
        return ui.Invoke(() =>
        {
            var box = Assert.IsType<TextBox>(Find(window, "Edt.Prop." + field));
            string before = box.Text;
            box.Text = text;
            var source = PresentationSource.FromVisual(box) ?? throw new InvalidOperationException("not in a presentation source");
            box.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent });
            window.UpdateLayout();
            var message = Assert.IsType<TextBlock>(Find(window, "Edt.Status.Message"));
            var now = Assert.IsType<TextBox>(Find(window, "Edt.Prop." + field));
            return (message.Text, before, now.Text, doc!.History.CanUndo);
        });
    }

    [Theory]
    [InlineData("bar", "x")]
    [InlineData("bar", "y")]
    [InlineData("bar", "alpha")]
    [InlineData("bar", "width")]
    [InlineData("bar", "height")]
    [InlineData("bar", "cornerRadius")]
    [InlineData("chart", "width")]
    [InlineData("chart", "borderWidth")]
    [InlineData("chart", "binding.max")]
    public void InvalidText_ShowsMessage_AndKeepsValue(string kind, string field)
    {
        var r = Commit(kind, field, "abc");
        Assert.Equal(Invalid, r.Message);
        Assert.Equal(r.Before, r.After);
        Assert.False(r.Edited);
    }

    [Theory]
    [InlineData("bar", "borderWidth", "999", "32")]
    [InlineData("chart", "borderWidth", "999", "32")]
    [InlineData("chart", "binding.max", "-5", "1")]
    public void OutOfRangeNumber_IsClamped_WithoutInvalidMessage(string kind, string field, string text, string expected)
    {
        var r = Commit(kind, field, text);
        Assert.Equal(expected, r.After);
        Assert.NotEqual(Invalid, r.Message);
    }

    // T680: non-numeric text that fails to parse is reported like an unparsable number.
    [Theory]
    [InlineData("image", "source", "nosuchasset")]
    [InlineData("label", "font.fontAsset", "nosuchfont")]
    [InlineData(null, "name", "")]
    public void InvalidNonNumericText_ShowsMessage_AndKeepsValue(string? kind, string field, string text)
    {
        var r = Commit(kind, field, text);
        Assert.Equal(Invalid, r.Message);
        Assert.Equal(r.Before, r.After);
        Assert.False(r.Edited);
    }

    [Theory]
    [InlineData("image", "title", "Logo")]
    public void ValidNonNumericText_IsApplied_WithoutInvalidMessage(string kind, string field, string text)
    {
        var r = Commit(kind, field, text);
        Assert.Equal(text, r.After);
        Assert.NotEqual(Invalid, r.Message);
        Assert.True(r.Edited);
    }
}
