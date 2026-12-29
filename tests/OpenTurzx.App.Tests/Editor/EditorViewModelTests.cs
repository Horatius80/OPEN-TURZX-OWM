// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Windows.Input;
using OpenTurzx.App.Editor;
using OpenTurzx.Core.Localization;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// S15 sec 1 (Studio UX menus), sec 2 (mapping onto OpenTurzx.Editor), task P4.
// Real OpenTurzx.Editor types (EditorDocument, UndoStack, Selection, ClipboardService, ElementFactory).
// Fakes only for IO (file system) and the clipboard store / clock. No UI, no input.
public class EditorViewModelTests
{
    // Every menu item named in S15 sec 1 that is a VM command. Dropdown items use the spec names.
    public static TheoryData<string> AllMenuActions => new()
    {
        "File.New", "File.Open", "File.Save", "File.SaveAs", "File.Apply", "File.Export",
        "History.Undo", "History.Redo",
        "View.ZoomOut", "View.ZoomIn", "View.Fit", "View.Actual100",
        "Align.Left", "Align.Centre", "Align.Right", "Align.Top", "Align.Middle", "Align.Bottom",
        "Align.DistributeH", "Align.DistributeV", "Align.SameWidth", "Align.SameHeight", "Align.SameSize",
        "Add.Text", "Add.Data", "Add.StatusBar", "Add.DynamicBar", "Add.ArcBar", "Add.Chart", "Add.Clock",
        "Add.Image", "Add.Animation",
        "Orientation.Horizontal", "Orientation.Vertical",
        "Background.Colour", "Background.Transparent", "Background.Image", "Background.Video",
        "Edit.Copy", "Edit.Cut", "Edit.Paste", "Edit.Duplicate", "Edit.Rename", "Edit.Delete",
        "Edit.BringToFront", "Edit.BringForward", "Edit.SendBackward", "Edit.SendToBack",
        "Data.SampleToggle", "Data.Preview",
    };

    // Need a selection: CanExecute must be false with an empty selection.
    public static TheoryData<string> SelectionDependentActions => new()
    {
        "Edit.Copy", "Edit.Cut", "Edit.Duplicate", "Edit.Delete", "Edit.Rename",
        "Edit.BringToFront", "Edit.BringForward", "Edit.SendBackward", "Edit.SendToBack",
        "Align.Left", "Align.Centre", "Align.Right", "Align.Top", "Align.Middle", "Align.Bottom",
        "Align.DistributeH", "Align.DistributeV", "Align.SameWidth", "Align.SameHeight", "Align.SameSize",
    };

    // Enabled with exactly one selected element (single-element align targets the canvas, S11 E14).
    public static TheoryData<string> SingleSelectionActions => new()
    {
        "Edit.Copy", "Edit.Cut", "Edit.Duplicate", "Edit.Delete", "Edit.Rename",
        "Edit.BringToFront", "Edit.BringForward", "Edit.SendBackward", "Edit.SendToBack",
        "Align.Left", "Align.Centre", "Align.Right", "Align.Top", "Align.Middle", "Align.Bottom",
    };

    // Add menu item -> element kind (S15 2.1, one element each). Clock adds 3 hands (own Fact). Defaults UNVERIFIED: not asserted.
    public static TheoryData<string, string> AddKinds => new()
    {
        { "Add.Text", "label" },
        { "Add.Data", "label" },
        { "Add.StatusBar", "bar" },
        { "Add.DynamicBar", "bar" },
        { "Add.ArcBar", "ring" },
        { "Add.Chart", "chart" },
        { "Add.Animation", "video" },
    };

    // Bring to front / forward / backward / send to back: start index -> expected index (3 elements).
    public static TheoryData<string, int, int> ZOrderCases => new()
    {
        { "Edit.BringToFront", 0, 2 },
        { "Edit.BringForward", 0, 1 },
        { "Edit.SendBackward", 2, 1 },
        { "Edit.SendToBack", 2, 0 },
    };

    [Theory]
    [MemberData(nameof(AllMenuActions))]
    public void Every_menu_action_maps_to_a_non_null_command(string key)
    {
        var (vm, _, _, _) = Create(3);
        Assert.True(vm.MenuCommands.TryGetValue(key, out var cmd), "menu action not mapped: " + key);
        Assert.NotNull(cmd);
    }

    [Theory]
    [MemberData(nameof(SelectionDependentActions))]
    public void Selection_actions_are_disabled_on_empty_selection(string key)
    {
        var (vm, doc, _, _) = Create(3);
        doc.Selection.Clear();
        var cmd = Cmd(vm, key);
        Assert.False(cmd.CanExecute(null), key + " must be disabled with an empty selection");
    }

    [Theory]
    [MemberData(nameof(SingleSelectionActions))]
    public void Selection_actions_are_enabled_with_one_selected(string key)
    {
        var (vm, doc, _, _) = Create(3);
        doc.Selection.SelectOnly(doc.Elements[1].Id);
        var cmd = Cmd(vm, key);
        Assert.True(cmd.CanExecute(null), key + " must be enabled with one element selected");
    }

    [Theory]
    [MemberData(nameof(AddKinds))]
    public void Add_menu_creates_one_element_of_the_kind(string key, string kind)
    {
        var (vm, doc, _, _) = Create(3);
        Cmd(vm, key).Execute(null);
        if (key == "Add.Animation") vm.AddVideo("clip.mp4", new byte[] { 1, 2, 3 }); // T574: the view answers the request
        Assert.Equal(4, doc.Elements.Count);
        Assert.Equal(kind, doc.Elements[^1].Kind);
    }

    [Fact]
    public void Add_clock_inserts_three_hand_elements_as_one_undo_step()
    {
        var (vm, doc, _, _) = Create(3);
        Cmd(vm, "Add.Clock").Execute(null);
        Assert.Equal(6, doc.Elements.Count);
        Assert.Equal(3, doc.Elements.Count(e => e.Kind == "hand"));
        Assert.Equal(1, doc.History.UndoDepth);
        Cmd(vm, "History.Undo").Execute(null);
        Assert.Equal(3, doc.Elements.Count);
    }

    [Fact]
    public void Add_data_binds_CPUCLOCK_G_at_creation()
    {
        var (vm, doc, _, _) = Create(3);
        Cmd(vm, "Add.Data").Execute(null);
        Assert.Equal("CPUCLOCK_G", doc.Elements[^1].Binding?.Key);
    }

    [Fact]
    public void Add_text_is_centred_by_measured_box()
    {
        var (vm, doc, _, _) = Create(3);
        var img = new OpenTurzx.Core.Render.Bgra32Image(100, 40, new uint[100 * 40]) { OriginY = 8 };
        var ctx = new OpenTurzx.Core.Render.RenderGeometryContext(new FakeRasterizer(img), null, DateTime.MinValue);
        vm.GeometryContext = () => ctx;
        Cmd(vm, "Add.Text").Execute(null);
        var b = ElementGeometry.Bounds(doc.Elements[^1], ctx);
        Assert.True(Math.Abs((b.Top + b.Bottom) / 2 - doc.Model.Canvas.Height / 2.0) <= 1);
        Assert.True(Math.Abs((b.Left + b.Right) / 2 - doc.Model.Canvas.Width / 2.0) <= 1);
    }

    [Fact]
    public void Add_text_without_geometry_context_keeps_one_pixel_box_centring()
    {
        var (vm, doc, _, _) = Create(3);
        Cmd(vm, "Add.Text").Execute(null);
        var el = doc.Elements[^1];
        Assert.Equal((int)Math.Round((doc.Model.Canvas.Width - 1) / 2.0), el.X);
        Assert.Equal((int)Math.Round((doc.Model.Canvas.Height - 1) / 2.0), el.Y);
    }

    private sealed class FakeRasterizer : OpenTurzx.Core.Render.ITextRasterizer
    {
        private readonly OpenTurzx.Core.Render.Bgra32Image _img;

        public FakeRasterizer(OpenTurzx.Core.Render.Bgra32Image img) => _img = img;

        public OpenTurzx.Core.Render.Bgra32Image? Draw(string text, string family, double sizePx, uint argb) => _img;

        public OpenTurzx.Core.Render.Bgra32Image? Draw(string text, string family, double sizePx, uint argb, bool bold) => _img;
    }

    [Fact]
    public void Add_data_default_alignment_is_centre_like_original()
    {
        var (vm, doc, _, _) = Create(3);
        Cmd(vm, "Add.Data").Execute(null);
        Cmd(vm, "Add.Data").Execute(null);
        Assert.Equal("center", ((OpenLabelElement)doc.Elements[^1]).Font.Align);
        Assert.Equal("center", ((OpenLabelElement)doc.Elements[^2]).Font.Align);
    }

    // S15 E8: auto-named elements take the DataNames name at creation, stored in Title.
    public static TheoryData<string> BoundCreateKeys => new() { "Add.Data", "Add.StatusBar", "Add.DynamicBar", "Add.ArcBar", "Add.Chart" };

    [Theory]
    [MemberData(nameof(BoundCreateKeys))]
    public void Add_bound_element_title_is_localised_name_en_at_creation(string key)
    {
        using var scope = new DataNamesPackScope("en");
        var (vm, doc, _, _) = Create(3);
        Cmd(vm, key).Execute(null);
        OpenElement el = doc.Elements[^1];
        Assert.Equal("CPU clock (GHz)", el.Title);
        Assert.NotEqual("CPUCLOCK_G", el.Title);
    }

    [Theory]
    [MemberData(nameof(BoundCreateKeys))]
    public void Add_bound_element_title_is_localised_name_de_at_creation(string key)
    {
        using var scope = new DataNamesPackScope("de");
        var (vm, doc, _, _) = Create(3);
        Cmd(vm, key).Execute(null);
        OpenElement el = doc.Elements[^1];
        Assert.Equal("CPU-Takt (GHz)", el.Title);
    }

    [Fact]
    public void Add_data_title_is_not_re_localised_after_language_switch()
    {
        using var scope = new DataNamesPackScope("en");
        var (vm, doc, _, _) = Create(3);
        Cmd(vm, "Add.Data").Execute(null);
        string id = doc.Elements[^1].Id;
        DataNames.Pack = DataNamesPackScope.Pack("de");
        OpenElement el = doc.Elements.Single(e => e.Id == id);
        Assert.Equal("CPU clock (GHz)", el.Title);
        Assert.NotEqual("CPU-Takt (GHz)", el.Title);
    }

    // T607: OLD SampleData.cs:109 rate = value/100 for every bound sample key (T517 manifest);
    // rate = clamp((v-min)/(max-min),0,1) (S03 sec 2.3) -> Binding.Max must be 100 on every
    // sample-driven fill so the renderer span is defined. Add.StatusBar + Add.ArcBar (ring).
    public static TheoryData<string> OldRangeKeys => new() { "Add.StatusBar", "Add.ArcBar" };

    [Theory]
    [MemberData(nameof(OldRangeKeys))]
    public void Add_old_range_element_binding_max_is_100_like_original(string key)
    {
        var (vm, doc, _, _) = Create(3);
        Cmd(vm, key).Execute(null);
        OpenElement el = doc.Elements[^1];
        Assert.NotNull(el.Binding);
        Assert.Equal(100d, el.Binding!.Max);
    }

    private sealed class DataNamesPackScope : IDisposable
    {
        private readonly LocalizationService? _previous = DataNames.Pack;

        public DataNamesPackScope(string setting) => DataNames.Pack = Pack(setting);

        public void Dispose() => DataNames.Pack = _previous;

        public static LocalizationService Pack(string setting) =>
            new(new LocalizationOptions { ShippedDir = LangDir(), Setting = setting });

        private static string LangDir()
        {
            var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "lang", "en.json")))
            {
                dir = dir.Parent;
            }
            return System.IO.Path.Combine(dir!.FullName, "lang");
        }
    }

    [Fact]
    public void Delete_removes_selected_element_and_undo_restores_it()
    {
        var (vm, doc, _, _) = Create(3);
        var id = doc.Elements[0].Id;
        doc.Selection.SelectOnly(id);
        Cmd(vm, "Edit.Delete").Execute(null);
        Assert.Equal(2, doc.Elements.Count);
        Assert.Null(doc.Find(id));

        Cmd(vm, "History.Undo").Execute(null);
        Assert.Equal(3, doc.Elements.Count);
        Assert.Equal(id, doc.Elements[0].Id);
    }

    [Fact]
    public void Duplicate_adds_exactly_one_new_element()
    {
        var (vm, doc, _, _) = Create(3);
        var originals = doc.Elements.Select(e => e.Id).ToHashSet();
        doc.Selection.SelectOnly(doc.Elements[1].Id);
        Cmd(vm, "Edit.Duplicate").Execute(null);
        Assert.Equal(4, doc.Elements.Count);
        Assert.Single(doc.Elements, e => !originals.Contains(e.Id));
    }

    [Fact]
    public void Cut_is_one_undo_step_and_copy_paste_round_trip()
    {
        var (vm, doc, clip, _) = Create(3);
        var cutId = doc.Elements[1].Id;
        var cutTitle = doc.Elements[1].Title;

        doc.Selection.SelectOnly(doc.Elements[0].Id);
        Cmd(vm, "Edit.Copy").Execute(null);
        Assert.Equal(3, doc.Elements.Count);
        Assert.False(string.IsNullOrEmpty(clip.Text), "copy must fill the clipboard");

        doc.Selection.SelectOnly(cutId);
        Cmd(vm, "Edit.Cut").Execute(null);
        Assert.Equal(2, doc.Elements.Count);
        Assert.Null(doc.Find(cutId));

        Cmd(vm, "History.Undo").Execute(null);
        Assert.Equal(3, doc.Elements.Count);
        Assert.NotNull(doc.Find(cutId));

        Cmd(vm, "Edit.Paste").Execute(null);
        Assert.Equal(4, doc.Elements.Count);
        // Owner Studio rule: paste always renames to the lowest free <base>_NN.
        OpenElement? pasted = doc.Elements.SingleOrDefault(e => e.Title == cutTitle + "_01");
        Assert.NotNull(pasted);
        Assert.NotEqual(cutId, pasted!.Id);
        Assert.NotNull(doc.Find(pasted.Id));
    }

    // S15 E5: Cut of a multi-selection is copy + delete as ONE undo step.
    [Fact]
    public void S15_E5_CutOfTwoSelected_IsOneUndoStep()
    {
        var (vm, doc, _, _) = Create(3);
        doc.Selection.SetIds(new[] { doc.Elements[0].Id, doc.Elements[1].Id });

        Cmd(vm, "Edit.Cut").Execute(null);
        Assert.Single(doc.Elements);
        Assert.Equal(1, doc.History.UndoDepth);

        Cmd(vm, "History.Undo").Execute(null);
        Assert.Equal(3, doc.Elements.Count);
    }

    // S15 E6: after duplicate the copies are the selection, key (last) = last copy.
    [Fact]
    public void S15_E6_Duplicate_SelectsCopies_LastCopyIsKey()
    {
        var (vm, doc, _, _) = Create(3);
        var originals = doc.Elements.Select(e => e.Id).ToHashSet();
        doc.Selection.SetIds(new[] { doc.Elements[0].Id, doc.Elements[1].Id });

        Cmd(vm, "Edit.Duplicate").Execute(null);

        var copies = doc.Elements.Where(e => !originals.Contains(e.Id)).Select(e => e.Id).ToList();
        Assert.Equal(2, copies.Count);
        Assert.Equal(2, doc.Selection.Ids.Count);
        Assert.All(doc.Selection.Ids, id => Assert.Contains(id, copies));
        var lastCopy = Assert.Single(doc.Elements, e => !originals.Contains(e.Id) && e.Title.StartsWith("label 2"));
        Assert.Equal(lastCopy.Id, doc.Selection.Ids[^1]);
    }

    [Fact]
    public void S15_E6_Paste_SelectsPastedCopies()
    {
        var (vm, doc, _, _) = Create(3);
        var originals = doc.Elements.Select(e => e.Id).ToHashSet();
        doc.Selection.SetIds(new[] { doc.Elements[0].Id, doc.Elements[1].Id });
        Cmd(vm, "Edit.Copy").Execute(null);

        Cmd(vm, "Edit.Paste").Execute(null);

        var pasted = doc.Elements.Where(e => !originals.Contains(e.Id)).Select(e => e.Id).ToList();
        Assert.Equal(2, pasted.Count);
        Assert.Equal(2, doc.Selection.Ids.Count);
        Assert.All(doc.Selection.Ids, id => Assert.Contains(id, pasted));
    }

    [Theory]
    [MemberData(nameof(ZOrderCases))]
    public void Arrange_moves_selected_element_and_undo_is_one_step(string key, int from, int to)
    {
        var (vm, doc, _, _) = Create(3);
        var id = doc.Elements[from].Id;
        doc.Selection.SelectOnly(id);
        Cmd(vm, key).Execute(null);
        Assert.Equal(to, doc.IndexOf(id));

        Cmd(vm, "History.Undo").Execute(null);
        Assert.Equal(from, doc.IndexOf(id));
    }

    [Fact]
    public void Undo_and_redo_each_revert_exactly_one_command()
    {
        var (vm, doc, _, _) = Create(3);
        Cmd(vm, "Add.Text").Execute(null);
        Cmd(vm, "Add.Text").Execute(null);
        Assert.Equal(5, doc.Elements.Count);

        Cmd(vm, "History.Undo").Execute(null);
        Assert.Equal(4, doc.Elements.Count);

        Cmd(vm, "History.Redo").Execute(null);
        Assert.Equal(5, doc.Elements.Count);

        Cmd(vm, "History.Undo").Execute(null);
        Cmd(vm, "History.Undo").Execute(null);
        Assert.Equal(3, doc.Elements.Count);
    }

    [Fact]
    public void Rename_updates_layer_name_and_is_undoable()
    {
        var (vm, doc, _, _) = Create(3);
        var id = doc.Elements[0].Id;
        var original = doc.Elements[0].Title;

        vm.Rename(id, "renamed layer");
        Assert.Equal("renamed layer", doc.Find(id)!.Title);

        Cmd(vm, "History.Undo").Execute(null);
        Assert.Equal(original, doc.Find(id)!.Title);
    }

    [Fact]
    public void Dirty_flag_is_set_by_edit_and_cleared_by_save()
    {
        var (vm, doc, _, fs) = Create(3);
        doc.Model.Background = "#FF000000";
        Assert.False(vm.IsDirty);

        Cmd(vm, "Add.Text").Execute(null);
        Assert.True(vm.IsDirty);

        // T45a manifest: File.Save is a window-level request (old Studio behaviour); the VM-level save is Save().
        Assert.True(vm.Save());
        Assert.False(vm.IsDirty);
        Assert.True(fs.Files.ContainsKey(ThemePath), "save must write the theme file");
    }

    // S15 RED (E11): rename by prompt on the selected layer. Empty name rejected (no command); valid name = one undo step.
    [Fact]
    public void S15_E11_RenameEmptyName_IsRejected_NoCommand()
    {
        var (vm, doc, _, _) = Create(3);
        string id = doc.Elements[0].Id;
        string before = doc.Find(id)!.Title;
        int depth = doc.History.UndoDepth;

        vm.Rename(id, "");

        Assert.Equal(before, doc.Find(id)!.Title);
        Assert.Equal(depth, doc.History.UndoDepth);
    }

    [Fact]
    public void S15_E11_RenameValidName_IsOneUndoStep()
    {
        var (vm, doc, _, _) = Create(3);
        string id = doc.Elements[0].Id;
        string before = doc.Find(id)!.Title;
        int depth = doc.History.UndoDepth;

        vm.Rename(id, "Renamed layer");

        Assert.Equal("Renamed layer", doc.Find(id)!.Title);
        Assert.Equal(depth + 1, doc.History.UndoDepth);
        Cmd(vm, "History.Undo").Execute(null);
        Assert.Equal(before, doc.Find(id)!.Title);
    }

    // S15 RED (E9, sec 6 mapping): Add.Chart and Add.Image are centred on the canvas (480x1920, Create helper).
    [Fact]
    public void S15_E9_AddChart_IsCentredOnCanvas()
    {
        var (vm, doc, _, _) = Create(0);
        Cmd(vm, "Add.Chart").Execute(null);
        var el = Assert.IsType<OpenChartElement>(doc.Find(doc.Selection.Ids[^1])!);

        Assert.Equal((480 - el.Width) / 2, el.X);
        Assert.Equal((1920 - el.Height) / 2, el.Y);
    }

    // T573: Add.Image asks the view for a file; the view answers with AddImage.
    [Fact]
    public void Add_image_requests_the_view_and_AddImage_creates_one_image_element()
    {
        var (vm, doc, _, _) = Create(3);
        var requested = new List<string>();
        vm.ActionRequested += requested.Add;

        Cmd(vm, "Add.Image").Execute(null);
        Assert.Equal(new[] { "Add.Image" }, requested);
        Assert.Equal(3, doc.Elements.Count);

        vm.AddImage("pic.png", new byte[] { 1, 2, 3 }, 100, 50);
        Assert.Equal(4, doc.Elements.Count);
        Assert.Equal("image", doc.Elements[^1].Kind);
    }

    [Fact]
    public void S15_E9_AddImage_IsCentredOnCanvas()
    {
        var (vm, doc, _, _) = Create(0);
        vm.AddImage("pic.png", new byte[] { 1, 2, 3 }, 100, 50);
        var el = Assert.IsType<OpenImageElement>(doc.Find(doc.Selection.Ids[^1])!);

        Assert.Equal((480 - el.Width) / 2, el.X);
        Assert.Equal((1920 - el.Height) / 2, el.Y);
    }

    // S15 RED (E12): same-size between two rings of different diameter is skipped with a count, not resized.
    [Fact]
    public void S15_E12_SameSize_RingPairOfDifferentSize_IsSkipped()
    {
        var (_, doc, _, _) = Create(0);
        var a = (OpenRingElement)ElementFactory.Create(doc, "ring")!;
        a.X = 0; a.Y = 0; a.Diameter = 200;
        var b = (OpenRingElement)ElementFactory.Create(doc, "ring")!;
        b.X = 300; b.Y = 0; b.Diameter = 160;
        doc.Model.Elements = new List<OpenElement> { a, b };

        var result = SameSizeTool.SameSize(doc, new[] { a.Id, b.Id }, a.Id, SizeMode.Both);

        Assert.Equal(1, result.Skipped);
        Assert.Null(result.Command);
        Assert.Equal(160, b.Diameter);
    }

    private const string ThemePath = "work/theme.turtheme";

    // S15 P9 / sec 1 "Orientation (disabled without theme)" + sec 2 row 65 + line 101:
    // square canvas -> both orientation commands disabled; 1920x480 -> Vertical enabled,
    // Horizontal enabled-but-no-op (already horizontal) and records no undo entry.
    [Fact]
    public void Orientation_menu_is_disabled_on_square_canvas_and_horizontal_is_noop_on_wide()
    {
        var (vm, doc, _, _) = Create(3);

        doc.Model.Canvas.Width = 480;
        doc.Model.Canvas.Height = 480;
        Assert.False(Cmd(vm, "Orientation.Horizontal").CanExecute(null), "Orientation.Horizontal must be disabled on a square canvas");
        Assert.False(Cmd(vm, "Orientation.Vertical").CanExecute(null), "Orientation.Vertical must be disabled on a square canvas");

        doc.Model.Canvas.Width = 1920;
        doc.Model.Canvas.Height = 480;
        ICommand vertical = Cmd(vm, "Orientation.Vertical");
        ICommand horizontal = Cmd(vm, "Orientation.Horizontal");
        Assert.True(vertical.CanExecute(null), "Orientation.Vertical must be enabled on a 1920x480 canvas");
        Assert.True(horizontal.CanExecute(null), "Orientation.Horizontal stays enabled (no-op) on a 1920x480 canvas");

        int undoBefore = doc.History.UndoDepth;
        horizontal.Execute(null);
        Assert.Equal(undoBefore, doc.History.UndoDepth);
        Assert.Equal(1920, doc.Model.Canvas.Width);
        Assert.Equal(480, doc.Model.Canvas.Height);
    }

    [Fact]
    public void SortByType_key_is_disabled_for_fewer_than_two_elements_and_when_sorted()
    {
        var (vm0, _, _, _) = Create(0);
        Assert.True(vm0.MenuCommands.ContainsKey("Edit.SortByType"), "Edit.SortByType not mapped");
        Assert.False(Cmd(vm0, "Edit.SortByType").CanExecute(null));
        var (vm1, _, _, _) = Create(1);
        Assert.False(Cmd(vm1, "Edit.SortByType").CanExecute(null));
        var (vm3, doc3, _, _) = Create(3);
        Assert.False(Cmd(vm3, "Edit.SortByType").CanExecute(null));
        Assert.Equal(0, doc3.History.UndoDepth);
    }

    [Fact]
    public void SortByType_key_orders_bar_and_chart_before_labels_as_one_undo_step()
    {
        var (vm, doc, _, _) = Create(2);
        Cmd(vm, "Add.Chart").Execute(null);
        Cmd(vm, "Add.StatusBar").Execute(null);
        var before = doc.Elements.Select(e => e.Id).ToArray();
        Assert.Equal(4, before.Length);
        var depth = doc.History.UndoDepth;
        Assert.True(Cmd(vm, "Edit.SortByType").CanExecute(null));

        Cmd(vm, "Edit.SortByType").Execute(null);

        // bar (band 1) < chart (band 2) < labels (band 3), labels keep old relative order
        Assert.Equal(new[] { before[3], before[2], before[0], before[1] }, doc.Elements.Select(e => e.Id).ToArray());
        Assert.Equal(depth + 1, doc.History.UndoDepth);
        Assert.False(Cmd(vm, "Edit.SortByType").CanExecute(null));
        Cmd(vm, "History.Undo").Execute(null);
        Assert.Equal(before, doc.Elements.Select(e => e.Id).ToArray());
    }

    private static ICommand Cmd(EditorViewModel vm, string key)
    {
        Assert.True(vm.MenuCommands.TryGetValue(key, out var cmd), "menu action not mapped: " + key);
        Assert.NotNull(cmd);
        return cmd!;
    }

    private static (EditorViewModel Vm, EditorDocument Doc, MemoryClipboard Clip, MemoryFileSystem Fs) Create(int count)
    {
        var doc = new EditorDocument(
            new OpenThemeDocument { Name = "Test", Canvas = new OpenCanvas { Width = 480, Height = 1920 } },
            new FixedClock());
        var list = new List<OpenElement>();
        for (var i = 0; i < count; i++)
        {
            var el = ElementFactory.Create(doc, "label")!;
            el.Title = "label " + (i + 1);
            el.X = 40;
            el.Y = 80 + i * 100;
            ((OpenLabelElement)el).Text = "T" + i;
            list.Add(el);
            doc.Model.Elements = list;
        }
        doc.Selection.Clear();

        var clip = new MemoryClipboard();
        var fs = new MemoryFileSystem();
        var save = new SaveService(fs, new AutosaveService(fs, new FixedClock(), "work/recovery"));
        var vm = new EditorViewModel(doc, new ClipboardService(clip), save, new ViewTransform(), ThemePath);
        return (vm, doc, clip, fs);
    }

    private sealed class FixedClock : IEditorClock
    {
        public DateTimeOffset UtcNow { get; } = new(2026, 11, 16, 10, 0, 0, TimeSpan.Zero);
    }

    private sealed class MemoryClipboard : IClipboardStore
    {
        public string? Text { get; private set; }
        public void SetText(string text) => Text = text;
        public string? GetText() => Text;
    }

    // ---- T51c1: MessageRaised(key, args) status messages (runtime lookup: RED without compile error) ----

    private static readonly System.Reflection.BindingFlags Inst =
        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance;

    private static List<(string Key, (string Name, object Value)[] Args)> Listen(EditorViewModel vm)
    {
        var ev = typeof(EditorViewModel).GetEvent("MessageRaised", Inst);
        Assert.True(ev is not null, "EditorViewModel.MessageRaised (event Action<string, (string Name, object Value)[]>) does not exist yet");
        Assert.Equal(typeof(Action<string, (string Name, object Value)[]>), ev!.EventHandlerType);
        var log = new List<(string, (string Name, object Value)[])>();
        ev.AddEventHandler(vm, new Action<string, (string Name, object Value)[]>((k, a) => log.Add((k, a))));
        return log;
    }

    private static void Select(EditorDocument doc, params int[] idx)
    {
        doc.Selection.Clear();
        doc.Selection.SetIds(idx.Select(i => doc.Elements[i].Id).ToList());
    }

    public static TheoryData<string, int[], string, int> CountRows => new()
    {
        { "Edit.Copy", new[] { 0 }, "copied", 1 },
        { "Edit.Copy", new[] { 0, 1 }, "copied", 2 },
        { "Edit.Cut", new[] { 0 }, "cut", 1 },
        { "Edit.Cut", new[] { 0, 1 }, "cut", 2 },
        { "Edit.Duplicate", new[] { 0 }, "duplicated", 1 },
        { "Edit.Duplicate", new[] { 0, 1 }, "duplicated", 2 },
    };

    [Theory]
    [MemberData(nameof(CountRows))]
    public void Edit_count_actions_raise_one_message_with_count(string action, int[] sel, string key, int n)
    {
        var (vm, doc, _, _) = Create(3);
        var log = Listen(vm);
        Select(doc, sel);
        Cmd(vm, action).Execute(null);
        var m = Assert.Single(log);
        Assert.Equal("edt.msg." + key, m.Key);
        Assert.Equal(new (string, object)[] { ("count", n) }, m.Args);
    }

    [Fact]
    public void Paste_raises_pasted_with_count()
    {
        var (vm, doc, _, _) = Create(3);
        Select(doc, 0, 1);
        Cmd(vm, "Edit.Copy").Execute(null);
        var log = Listen(vm);
        Cmd(vm, "Edit.Paste").Execute(null);
        var m = Assert.Single(log);
        Assert.Equal("edt.msg.pasted", m.Key);
        Assert.Equal(new (string, object)[] { ("count", 2) }, m.Args);
    }

    [Fact]
    public void Delete_single_raises_nothing_and_selects_previous()
    {
        var (vm, doc, _, _) = Create(3);
        var log = Listen(vm);
        Select(doc, 1);
        Cmd(vm, "Edit.Delete").Execute(null);
        Assert.Empty(log);
        Assert.Equal(2, doc.Elements.Count);
        Assert.Equal(new[] { doc.Elements[0].Id }, doc.Selection.Ids);
    }

    [Fact]
    public void Delete_multi_raises_nothing_and_clears_selection()
    {
        var (vm, doc, _, _) = Create(3);
        var log = Listen(vm);
        Select(doc, 0, 1, 2);
        Cmd(vm, "Edit.Delete").Execute(null);
        Assert.Empty(log);
        Assert.Empty(doc.Elements);
        Assert.Empty(doc.Selection.Ids);
    }

    [Fact]
    public void Rename_raises_renamed_with_new_name()
    {
        var (vm, doc, _, _) = Create(3);
        var log = Listen(vm);
        vm.Rename(doc.Elements[0].Id, "Hello");
        var m = Assert.Single(log);
        Assert.Equal("edt.msg.renamed", m.Key);
        Assert.Equal(new (string, object)[] { ("name", "Hello") }, m.Args);
    }

    [Fact]
    public void Rename_with_blank_name_raises_nothing()
    {
        var (vm, doc, _, _) = Create(3);
        var log = Listen(vm);
        vm.Rename(doc.Elements[0].Id, "  ");
        Assert.Empty(log);
        Assert.Equal("label 1", doc.Elements[0].Title);
    }

    [Fact]
    public void Reorder_raises_reordered()
    {
        var (vm, doc, _, _) = Create(3);
        var log = Listen(vm);
        Select(doc, 0);
        Cmd(vm, "Edit.BringToFront").Execute(null);
        var m = Assert.Single(log);
        Assert.Equal("edt.msg.reordered", m.Key);
        Assert.Equal(2, doc.Elements.ToList().FindIndex(e => e.Title == "label 1"));
    }

    [Fact]
    public void Sort_by_type_raises_sorted_when_it_changes_order()
    {
        var (vm, doc, _, _) = Create(2);
        Cmd(vm, "Add.StatusBar").Execute(null);
        Cmd(vm, "Add.Text").Execute(null);
        var log = Listen(vm);
        var cmd = Cmd(vm, "Edit.SortByType");
        Assert.True(cmd.CanExecute(null), "setup must give SortByType something to sort");
        cmd.Execute(null);
        var m = Assert.Single(log);
        Assert.Equal("edt.msg.sorted", m.Key);
    }

    [Fact]
    public void Align_raises_arranged_when_something_moves()
    {
        var (vm, doc, _, _) = Create(3);
        doc.Elements[1].X = 200;
        Select(doc, 0, 1);
        var log = Listen(vm);
        Cmd(vm, "Align.Left").Execute(null);
        var m = Assert.Single(log);
        Assert.Equal("edt.msg.arranged", m.Key);
        Assert.Equal(40, doc.Elements[1].X);
    }

    [Fact]
    public void Align_raises_arrangenone_when_nothing_changes()
    {
        var (vm, doc, _, _) = Create(3);
        Select(doc, 0, 1);
        var log = Listen(vm);
        Cmd(vm, "Align.Left").Execute(null);
        var m = Assert.Single(log);
        Assert.Equal("edt.msg.arrangenone", m.Key);
    }

    [Theory]
    [InlineData("Orientation.Horizontal", "edt.msg.orienth")]
    [InlineData("Orientation.Vertical", "edt.msg.orientv")]
    public void Orientation_raises_message_with_new_size(string action, string key)
    {
        var (vm, doc, _, _) = Create(2);
        if (action == "Orientation.Vertical")
        {
            Cmd(vm, "Orientation.Horizontal").Execute(null);
        }
        var log = Listen(vm);
        Cmd(vm, action).Execute(null);
        var m = Assert.Single(log);
        Assert.Equal(key, m.Key);
        Assert.Equal(new (string, object)[] { ("w", doc.Model.Canvas.Width), ("h", doc.Model.Canvas.Height) }, m.Args);
    }

    [Fact]
    public void Add_raises_added_with_new_element_name()
    {
        var (vm, doc, _, _) = Create(2);
        var log = Listen(vm);
        Cmd(vm, "Add.Text").Execute(null);
        var m = Assert.Single(log);
        Assert.Equal("edt.msg.added", m.Key);
        Assert.Equal(new (string, object)[] { ("name", EditorViewModel.DisplayName(doc, doc.Elements[^1].Id, null)) }, m.Args);
    }

    [Fact]
    public void Background_image_raises_bgset()
    {
        var (vm, _, _, _) = Create(2);
        var log = Listen(vm);
        vm.SetBackgroundImage("bg.png", new byte[] { 1, 2, 3 });
        var m = Assert.Single(log);
        Assert.Equal("edt.msg.bgset", m.Key);
    }

    [Fact]
    public void Disabled_command_raises_no_message()
    {
        var (vm, doc, _, _) = Create(3);
        var log = Listen(vm);
        doc.Selection.Clear();
        var cmd = Cmd(vm, "Edit.Delete");
        Assert.False(cmd.CanExecute(null));
        Assert.Empty(log);
        Assert.Equal(3, doc.Elements.Count);
    }

    [Fact]
    public void Undo_and_redo_raise_nothing()
    {
        var (vm, doc, _, _) = Create(3);
        Select(doc, 0);
        Cmd(vm, "Edit.Delete").Execute(null);
        var log = Listen(vm);
        Cmd(vm, "History.Undo").Execute(null);
        Cmd(vm, "History.Redo").Execute(null);
        Assert.Empty(log);
        Assert.Equal(2, doc.Elements.Count);
    }

    [Fact]
    public void Failed_add_animation_raises_no_success_message()
    {
        var (vm, doc, _, _) = Create(1);
        Cmd(vm, "Add.Animation").Execute(null);
        vm.AddVideo("clip.mp4", new byte[] { 1, 2, 3 }); // T574: the view answers the request
        var log = Listen(vm);
        int before = doc.Elements.Count;
        Cmd(vm, "Add.Animation").Execute(null);
        Assert.Equal(before, doc.Elements.Count);
        Assert.DoesNotContain(log, m => m.Key == "edt.msg.added");
        Assert.True(typeof(EditorViewModel).GetEvent("MessageRaised", Inst) is not null, "MessageRaised event missing");
    }

    [Fact]
    public void No_subscriber_does_not_crash()
    {
        var (vm, doc, _, _) = Create(3);
        Assert.True(typeof(EditorViewModel).GetEvent("MessageRaised", Inst) is not null, "MessageRaised event missing");
        Select(doc, 0);
        Cmd(vm, "Edit.Copy").Execute(null);
        Cmd(vm, "Edit.Delete").Execute(null);
        Assert.Equal(2, doc.Elements.Count);
    }

    // ---- T51c1 iter2: no-op / stale-state paths must raise NO message ----

    [Theory]
    [InlineData("Edit.BringToFront", 2)]
    [InlineData("Edit.BringForward", 2)]
    [InlineData("Edit.SendToBack", 0)]
    [InlineData("Edit.SendBackward", 0)]
    public void Reorder_at_the_end_raises_no_message_and_keeps_order(string action, int idx)
    {
        var (vm, doc, _, _) = Create(3);
        var before = doc.Elements.Select(e => e.Id).ToList();
        Select(doc, idx);
        var log = Listen(vm);
        Cmd(vm, action).Execute(null);
        Assert.DoesNotContain(log, m => m.Key == "edt.msg.reordered");
        Assert.Equal(before, doc.Elements.Select(e => e.Id).ToList());
    }

    [Fact]
    public void Rename_with_unknown_id_raises_no_message_and_does_not_throw()
    {
        var (vm, doc, _, _) = Create(3);
        var log = Listen(vm);
        var ex = Record.Exception(() => vm.Rename("no-such-id", "Hello"));
        Assert.Null(ex);
        Assert.DoesNotContain(log, m => m.Key == "edt.msg.renamed");
        Assert.DoesNotContain(doc.Elements, e => e.Title == "Hello");
    }

    [Fact]
    public void Duplicate_with_unknown_selection_raises_no_message()
    {
        var (vm, doc, _, _) = Create(3);
        doc.Selection.Clear();
        doc.Selection.SetIds(new List<string> { "ghost-id" });
        var log = Listen(vm);
        var ex = Record.Exception(() => Cmd(vm, "Edit.Duplicate").Execute(null));
        Assert.Null(ex);
        Assert.DoesNotContain(log, m => m.Key == "edt.msg.duplicated");
        Assert.Equal(3, doc.Elements.Count);
    }

    [Fact]
    public void Delete_with_stale_selected_id_does_not_throw_and_names_no_null_title()
    {
        var (vm, doc, _, _) = Create(3);
        doc.Selection.Clear();
        doc.Selection.SetIds(new List<string> { "ghost-id" });
        var log = Listen(vm);
        var ex = Record.Exception(() => Cmd(vm, "Edit.Delete").Execute(null));
        Assert.Null(ex);
        Assert.DoesNotContain(log, m => m.Key == "edt.msg.deleted");
        Assert.Equal(3, doc.Elements.Count);
    }

    [Fact]
    public void Cut_with_stale_selection_raises_no_message_and_keeps_elements()
    {
        var (vm, doc, _, _) = Create(3);
        doc.Selection.Clear();
        doc.Selection.SetIds(new List<string> { "ghost-id" });
        var log = Listen(vm);
        var ex = Record.Exception(() => Cmd(vm, "Edit.Cut").Execute(null));
        Assert.Null(ex);
        Assert.Empty(log);
        Assert.Equal(3, doc.Elements.Count);
    }

    [Fact]
    public void Copy_with_stale_selection_raises_no_copied()
    {
        var (vm, doc, _, _) = Create(3);
        doc.Selection.Clear();
        doc.Selection.SetIds(new List<string> { "ghost-id" });
        var log = Listen(vm);
        var ex = Record.Exception(() => Cmd(vm, "Edit.Copy").Execute(null));
        Assert.Null(ex);
        Assert.DoesNotContain(log, m => m.Key == "edt.msg.copied");
    }

    // ---- T51c2: sizeskipped / arrangedskip / AddClock added (runtime lookup: RED without compile error) ----


    [Fact]
    public void SameSize_without_locked_items_raises_no_sizeskipped()
    {
        var (vm, doc, _, _) = Create(3);
        Select(doc, 0, 1, 2);
        var log = Listen(vm);
        Cmd(vm, "Align.SameSize").Execute(null);
        Assert.DoesNotContain(log, m => m.Key == "edt.msg.sizeskipped");
        Assert.True(typeof(EditorViewModel).GetEvent("MessageRaised", Inst) is not null, "MessageRaised event missing");
    }


    [Fact]
    public void Align_without_locked_items_raises_arranged_not_arrangedskip()
    {
        var (vm, doc, _, _) = Create(3);
        doc.Elements[1].X = 200;
        Select(doc, 0, 1, 2);
        var log = Listen(vm);
        Cmd(vm, "Align.Left").Execute(null);
        var m = Assert.Single(log);
        Assert.Equal("edt.msg.arranged", m.Key);
    }

    [Fact]
    public void Add_clock_raises_added_once()
    {
        var (vm, doc, _, _) = Create(1);
        var log = Listen(vm);
        Cmd(vm, "Add.Clock").Execute(null);
        Assert.Equal(4, doc.Elements.Count);
        var m = Assert.Single(log);
        Assert.Equal("edt.msg.added", m.Key);
        Assert.Equal("name", Assert.Single(m.Args).Name);
        Assert.False(string.IsNullOrEmpty(Convert.ToString(m.Args[0].Value)));
    }

    // ---- T50b1: group font + colour API for the multi-select panel (runtime lookup: RED without compile error) ----

    private static bool HasFont(EditorViewModel vm) => vm.MultiHasFont;
    private static string Fam(EditorViewModel vm) => vm.MultiFontFamily;
    private static string Siz(EditorViewModel vm) => vm.MultiFontSize;
    private static bool? Bld(EditorViewModel vm) => vm.MultiFontBold;
    private static string? Col(EditorViewModel vm) => vm.MultiFontColor;

    private static bool ApplyFont(EditorViewModel vm, string path, object value, string session) => vm.ApplyFont(path, value, session);

    private static void NewFontSession(EditorViewModel vm) => vm.NewFontSession();

    private static OpenFont F(EditorDocument doc, int i) => ((OpenLabelElement)doc.Elements[i]).Font;

    private static void SetFont(EditorDocument doc, int i, string family, int size, bool bold, string colour)
    {
        var f = F(doc, i);
        f.Family = family;
        f.Size = size;
        f.Bold = bold;
        f.Color = colour;
    }

    [Fact]
    public void T50b1_MultiHasFont_true_when_every_selected_item_has_a_font()
    {
        var (vm, doc, _, _) = Create(3);
        Select(doc, 0, 1, 2);
        Assert.True(HasFont(vm));
    }

    [Fact]
    public void T50b1_MultiHasFont_false_with_one_image_in_selection()
    {
        var (vm, doc, _, _) = Create(2);
        var img = ElementFactory.Create(doc, "image")!;
        doc.Model.Elements = doc.Elements.Append(img).ToList();
        Select(doc, 0, 1, 2);
        Assert.False(HasFont(vm), "an image has no font: group font section must be hidden");
    }


    [Fact]
    public void T50b1_Common_values_shown_when_all_equal()
    {
        var (vm, doc, _, _) = Create(3);
        for (int i = 0; i < 3; i++) SetFont(doc, i, "Consolas", 18, true, "#FF112233");
        Select(doc, 0, 1, 2);
        Assert.Equal("Consolas", Fam(vm));
        Assert.Equal("18", Siz(vm));
        Assert.True(Bld(vm));
        Assert.Equal("#FF112233", Col(vm));
    }

    [Fact]
    public void T50b1_Mixed_values_are_empty_or_null()
    {
        var (vm, doc, _, _) = Create(3);
        SetFont(doc, 0, "Consolas", 18, true, "#FF112233");
        SetFont(doc, 1, "Arial", 20, false, "#FF445566");
        SetFont(doc, 2, "Consolas", 18, true, "#FF112233");
        Select(doc, 0, 1, 2);
        Assert.Equal("", Fam(vm));
        Assert.Equal("", Siz(vm));
        Assert.Null(Bld(vm));
        Assert.True(string.IsNullOrEmpty(Col(vm)), "mixed colour must be null/empty (transparent swatch)");
    }


    [Fact]
    public void T50b1_ApplyFont_size_applies_to_every_editable_item_in_one_undo_step()
    {
        var (vm, doc, _, _) = Create(3);
        SetFont(doc, 0, "Consolas", 12, false, "#FF112233");
        SetFont(doc, 1, "Consolas", 24, false, "#FF112233");
        SetFont(doc, 2, "Consolas", 36, false, "#FF112233");
        Select(doc, 0, 1, 2);
        int before = doc.History.UndoDepth;
        ApplyFont(vm, "font.size", "20", "size");
        Assert.All(new[] { 0, 1, 2 }, i => Assert.Equal(20, F(doc, i).Size));
        Assert.Equal(before + 1, doc.History.UndoDepth);
        doc.History.Undo();
        Assert.Equal(new[] { 12, 24, 36 }, new[] { 0, 1, 2 }.Select(i => F(doc, i).Size).ToArray());
        doc.History.Redo();
        Assert.All(new[] { 0, 1, 2 }, i => Assert.Equal(20, F(doc, i).Size));
    }

    [Fact]
    public void T50b1_ApplyFont_family_and_colour_apply_to_all()
    {
        var (vm, doc, _, _) = Create(2);
        Select(doc, 0, 1);
        ApplyFont(vm, "font.family", "Consolas", "family");
        ApplyFont(vm, "font.color", "#FFAA0000", "colour");
        Assert.All(new[] { 0, 1 }, i => Assert.Equal("Consolas", F(doc, i).Family));
        Assert.All(new[] { 0, 1 }, i => Assert.Equal("#FFAA0000", F(doc, i).Color));
        Assert.Equal("Consolas", Fam(vm));
        Assert.Equal("#FFAA0000", Col(vm));
    }


    [Fact]
    public void T50b1_ApplyFont_same_value_makes_no_undo_step_and_no_message()
    {
        var (vm, doc, _, _) = Create(3);
        for (int i = 0; i < 3; i++) SetFont(doc, i, "Consolas", 18, false, "#FF112233");
        Select(doc, 0, 1, 2);
        var log = Listen(vm);
        int before = doc.History.UndoDepth;
        ApplyFont(vm, "font.size", "18", "size");
        Assert.Equal(before, doc.History.UndoDepth);
        Assert.Empty(log);
    }

    [Fact]
    public void T50b1_ApplyFont_skips_equal_items_but_changes_others()
    {
        var (vm, doc, _, _) = Create(3);
        SetFont(doc, 0, "Consolas", 18, false, "#FF112233");
        SetFont(doc, 1, "Consolas", 10, false, "#FF112233");
        SetFont(doc, 2, "Consolas", 18, false, "#FF112233");
        Select(doc, 0, 1, 2);
        ApplyFont(vm, "font.size", "18", "size");
        Assert.All(new[] { 0, 1, 2 }, i => Assert.Equal(18, F(doc, i).Size));
        doc.History.Undo();
        Assert.Equal(new[] { 18, 10, 18 }, new[] { 0, 1, 2 }.Select(i => F(doc, i).Size).ToArray());
    }

    [Fact]
    public void T50b1_ApplyFont_with_image_in_selection_changes_nothing()
    {
        var (vm, doc, _, _) = Create(2);
        var img = ElementFactory.Create(doc, "image")!;
        doc.Model.Elements = doc.Elements.Append(img).ToList();
        SetFont(doc, 0, "Consolas", 12, false, "#FF112233");
        SetFont(doc, 1, "Consolas", 12, false, "#FF112233");
        Select(doc, 0, 1, 2);
        int before = doc.History.UndoDepth;
        ApplyFont(vm, "font.size", "40", "size");
        Assert.Equal(before, doc.History.UndoDepth);
        Assert.Equal(12, F(doc, 0).Size);
    }

    [Fact]
    public void T50b1_Same_session_edits_merge_into_one_undo_step()
    {
        var (vm, doc, _, _) = Create(3);
        SetFont(doc, 0, "Consolas", 12, false, "#FF112233");
        SetFont(doc, 1, "Consolas", 24, false, "#FF112233");
        SetFont(doc, 2, "Consolas", 36, false, "#FF112233");
        Select(doc, 0, 1, 2);
        int before = doc.History.UndoDepth;
        ApplyFont(vm, "font.size", "1", "size");
        ApplyFont(vm, "font.size", "14", "size");
        ApplyFont(vm, "font.size", "144", "size");
        Assert.Equal(before + 1, doc.History.UndoDepth);
        Assert.All(new[] { 0, 1, 2 }, i => Assert.Equal(144, F(doc, i).Size));
        doc.History.Undo();
        Assert.Equal(new[] { 12, 24, 36 }, new[] { 0, 1, 2 }.Select(i => F(doc, i).Size).ToArray());
    }

    [Fact]
    public void T50b1_NewFontSession_ends_the_session_so_next_edit_is_a_new_step()
    {
        var (vm, doc, _, _) = Create(2);
        SetFont(doc, 0, "Consolas", 12, false, "#FF112233");
        SetFont(doc, 1, "Consolas", 12, false, "#FF112233");
        Select(doc, 0, 1);
        int before = doc.History.UndoDepth;
        ApplyFont(vm, "font.size", "20", "size");
        NewFontSession(vm);
        ApplyFont(vm, "font.size", "30", "size");
        Assert.Equal(before + 2, doc.History.UndoDepth);
        doc.History.Undo();
        Assert.Equal(20, F(doc, 0).Size);
    }

    [Fact]
    public void T50b1_Different_session_keys_do_not_merge()
    {
        var (vm, doc, _, _) = Create(2);
        Select(doc, 0, 1);
        int before = doc.History.UndoDepth;
        ApplyFont(vm, "font.family", "Consolas", "family");
        ApplyFont(vm, "font.size", "33", "size");
        Assert.Equal(before + 2, doc.History.UndoDepth);
    }

    [Fact]
    public void T50b1_Bold_is_its_own_step_and_applies_to_all()
    {
        var (vm, doc, _, _) = Create(2);
        SetFont(doc, 0, "Consolas", 12, false, "#FF112233");
        SetFont(doc, 1, "Consolas", 12, true, "#FF112233");
        Select(doc, 0, 1);
        Assert.Null(Bld(vm));
        int before = doc.History.UndoDepth;
        ApplyFont(vm, "font.size", "20", "size");
        ApplyFont(vm, "font.bold", true, "bold");
        Assert.Equal(before + 2, doc.History.UndoDepth);
        Assert.All(new[] { 0, 1 }, i => Assert.True(F(doc, i).Bold));
        Assert.True(Bld(vm));
        doc.History.Undo();
        Assert.False(F(doc, 0).Bold);
        Assert.True(F(doc, 1).Bold);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("12.5")]
    [InlineData("")]
    public void T316_Non_numeric_size_raises_message_without_change_or_undo_step(string bad)
    {
        var (vm, doc, _, _) = Create(2);
        SetFont(doc, 0, "Consolas", 12, false, "#FF112233");
        SetFont(doc, 1, "Consolas", 12, false, "#FF112233");
        Select(doc, 0, 1);
        var log = Listen(vm);
        int before = doc.History.UndoDepth;
        Assert.False(ApplyFont(vm, "font.size", bad, "size"));
        Assert.Equal(12, F(doc, 0).Size);
        Assert.Equal(12, F(doc, 1).Size);
        Assert.Equal(before, doc.History.UndoDepth);
        Assert.Equal("edt.msg.fontsize.bad", Assert.Single(log).Key);
    }

    [Theory]
    [InlineData("5", 10)]
    [InlineData("0", 10)]
    [InlineData("-3", 10)]
    [InlineData("250", 200)]
    [InlineData("99999999999", 200)]
    [InlineData("10", 10)]
    [InlineData("200", 200)]
    public void T316_Size_is_clamped_to_10_200(string input, int expected)
    {
        var (vm, doc, _, _) = Create(2);
        SetFont(doc, 0, "Consolas", 12, false, "#FF112233");
        SetFont(doc, 1, "Consolas", 12, false, "#FF112233");
        Select(doc, 0, 1);
        ApplyFont(vm, "font.size", input, "size");
        Assert.Equal(expected, F(doc, 0).Size);
        Assert.Equal(expected, F(doc, 1).Size);
    }

    [Fact]
    public void T50b1_Fontset_message_raised_once_per_apply()
    {
        var (vm, doc, _, _) = Create(3);
        SetFont(doc, 0, "Consolas", 12, false, "#FF112233");
        SetFont(doc, 1, "Consolas", 12, false, "#FF112233");
        SetFont(doc, 2, "Consolas", 12, false, "#FF112233");
        Select(doc, 0, 1, 2);
        var log = Listen(vm);
        ApplyFont(vm, "font.size", "20", "size");
        var m = Assert.Single(log);
        Assert.Equal("edt.msg.fontset", m.Key);
        Assert.Equal(new (string, object)[] { ("family", "Consolas"), ("size", "20") },
            m.Args.Select(a => (a.Name, (object)Convert.ToString(a.Value)!)).ToArray());
    }

    [Fact]
    public void T50b1_Same_path_different_session_keys_make_two_undo_steps()
    {
        var (vm, doc, _, _) = Create(2);
        Select(doc, 0, 1);
        int before = doc.History.UndoDepth;
        Assert.True(ApplyFont(vm, "font.size", "20", "a"));
        Assert.True(ApplyFont(vm, "font.size", "30", "b"));
        Assert.Equal(before + 2, doc.History.UndoDepth);
    }

    [Fact]
    public void T50b1_Same_key_different_values_make_one_undo_step()
    {
        var (vm, doc, _, _) = Create(2);
        Select(doc, 0, 1);
        int before = doc.History.UndoDepth;
        Assert.True(ApplyFont(vm, "font.size", "20", "a"));
        Assert.True(ApplyFont(vm, "font.size", "30", "a"));
        Assert.Equal(before + 1, doc.History.UndoDepth);
    }


    [Fact]
    public void T50b1_DateTime_and_weather_join_mixed_font_selection()
    {
        var (vm, doc, _, _) = Create(1);
        var dt = (OpenDateTimeElement)ElementFactory.Create(doc, "datetime")!;
        var wx = (OpenWeatherElement)ElementFactory.Create(doc, "weather")!;
        doc.Model.Elements = doc.Elements.Append(dt).Append(wx).ToList();
        Select(doc, 0, 1, 2);
        Assert.True(HasFont(vm));
        Assert.True(ApplyFont(vm, "font.size", "41", "size"));
        Assert.Equal(41, F(doc, 0).Size);
        Assert.Equal(41, dt.Font.Size);
        Assert.Equal(41, wx.Font.Size);
    }

    [Fact]
    public void T50b1_Bold_equal_value_makes_no_undo_step()
    {
        var (vm, doc, _, _) = Create(2);
        SetFont(doc, 0, "Consolas", 12, true, "#FF112233");
        SetFont(doc, 1, "Consolas", 12, true, "#FF112233");
        Select(doc, 0, 1);
        int before = doc.History.UndoDepth;
        Assert.False(ApplyFont(vm, "font.bold", true, "bold"));
        Assert.Equal(before, doc.History.UndoDepth);
    }

    private sealed class MemoryFileSystem : IEditorFileSystem
    {
        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);
        public bool Exists(string path) => Files.ContainsKey(path);
        public byte[] ReadAllBytes(string path) => Files[path];
        public void WriteAllBytes(string path, byte[] bytes) => Files[path] = bytes;
        public void Replace(string sourcePath, string destinationPath)
        {
            Files[destinationPath] = Files[sourcePath];
            Files.Remove(sourcePath);
        }
        public void Delete(string path) => Files.Remove(path);
        public IReadOnlyList<string> ListFiles(string folder, string searchPattern) => Array.Empty<string>();
        public void CreateDirectory(string path) { }
    }
    // ---- T51c iter4: display names in deleted/added, real Cut count ----

    [Fact]
    public void T51c4_Delete_single_element_with_empty_title_raises_nothing()
    {
        var (vm, doc, _, _) = Create(3);
        doc.Elements[1].Title = "";
        Select(doc, 1);
        var log = Listen(vm);
        Cmd(vm, "Edit.Delete").Execute(null);
        Assert.Empty(log);
        Assert.Equal(2, doc.Elements.Count);
        Assert.Equal(new[] { doc.Elements[0].Id }, doc.Selection.Ids);
    }

    [Fact]
    public void T51c4_Delete_multi_with_empty_titles_raises_nothing()
    {
        var (vm, doc, _, _) = Create(3);
        foreach (var e in doc.Elements) e.Title = "";
        Select(doc, 0, 1, 2);
        var log = Listen(vm);
        Cmd(vm, "Edit.Delete").Execute(null);
        Assert.Empty(log);
        Assert.Empty(doc.Elements);
        Assert.Empty(doc.Selection.Ids);
    }

    [Fact]
    public void T51c4_Cut_with_one_valid_and_one_stale_id_reports_real_count_1()
    {
        var (vm, doc, _, _) = Create(3);
        doc.Selection.Clear();
        doc.Selection.SetIds(new List<string> { doc.Elements[0].Id, "stale-id-does-not-exist" });
        var log = Listen(vm);
        Cmd(vm, "Edit.Cut").Execute(null);
        var m = Assert.Single(log);
        Assert.Equal("edt.msg.cut", m.Key);
        Assert.Equal(new (string, object)[] { ("count", 1) }, m.Args);
    }

    [Fact]
    public void T51c4_Add_text_with_empty_title_raises_non_empty_added_name()
    {
        var (vm, doc, _, _) = Create(1);
        var log = Listen(vm);
        Cmd(vm, "Add.Text").Execute(null);
        var m = Assert.Single(log);
        Assert.Equal("edt.msg.added", m.Key);
        Assert.Equal("name", Assert.Single(m.Args).Name);
        Assert.False(string.IsNullOrWhiteSpace(Convert.ToString(m.Args[0].Value)));
    }

    [Fact]
    public void T51c4_Add_clock_arg_is_joined_display_names_of_added_elements_never_empty()
    {
        var (vm, doc, _, _) = Create(1);
        var log = Listen(vm);
        Cmd(vm, "Add.Clock").Execute(null);
        var m = Assert.Single(log);
        var arg = Convert.ToString(m.Args[0].Value) ?? "";
        Assert.Equal(4, doc.Elements.Count);
        var parts = arg.Split(", ");
        Assert.Equal(3, parts.Length);
        Assert.All(parts, p => Assert.False(string.IsNullOrWhiteSpace(p)));
    }

    // ---- T58 RED: background gate (HasBackground / NeedsBackground, runtime lookup) ----

    private static EditorViewModel CreateT58(string themePath, Action<EditorDocument>? prep = null)
    {
        var doc = new EditorDocument(
            new OpenThemeDocument { Name = "Test", Canvas = new OpenCanvas { Width = 480, Height = 1920 } },
            new FixedClock());
        prep?.Invoke(doc);
        var fs = new MemoryFileSystem();
        var save = new SaveService(fs, new AutosaveService(fs, new FixedClock(), "work/recovery"));
        return new EditorViewModel(doc, new ClipboardService(new MemoryClipboard()), save, new ViewTransform(), themePath);
    }

    private static bool? Flag(EditorViewModel vm, string name) =>
        vm.GetType().GetProperty(name, Inst)?.GetValue(vm) as bool?;

    private static readonly string[] GatedKeys = { "File.Save", "File.SaveAs", "File.Apply", "File.Export" };

    private static void AssertGate(EditorViewModel vm, bool has)
    {
        Assert.Equal(has, Flag(vm, "HasBackground"));
        Assert.Equal(!has, Flag(vm, "NeedsBackground"));
        foreach (var k in GatedKeys) Assert.Equal(has, Cmd(vm, k).CanExecute(null));
    }

    [Fact]
    public void T58_BlankTheme_NeedsBackground_AndGatedCommandsDisabled() => AssertGate(CreateT58(""), false);

    [Fact]
    public void T58_NewPlusTransparent_HasBackground()
    {
        var vm = CreateT58("");
        Cmd(vm, "Background.Transparent").Execute(null);
        AssertGate(vm, true);
    }

    [Fact]
    public void T58_UndoOfOnlyBackground_NeedsAgain_RedoHasAgain()
    {
        var vm = CreateT58("");
        Cmd(vm, "Background.Transparent").Execute(null);
        Cmd(vm, "History.Undo").Execute(null);
        AssertGate(vm, false);
        Cmd(vm, "History.Redo").Execute(null);
        AssertGate(vm, true);
    }

    [Fact]
    public void T58_OpenedTheme_WithDefaultBackgroundAndNoMedia_HasBackground() => AssertGate(CreateT58(ThemePath), true);

    [Fact]
    public void T58_NewDialogColour_NineCharBackground_HasBackground() =>
        AssertGate(CreateT58("", d => d.Model.Background = "#FF112233"), true);

    [Fact]
    public void T58_VideoOnlyBackground_HasBackground() =>
        AssertGate(CreateT58("", d => d.Model.Elements = new List<OpenElement> { new OpenVideoElement { Source = "bg.mp4" } }), true);

    [Fact]
    public void T58_MediaElementWithEmptySource_DoesNotCount()
    {
        AssertGate(CreateT58("", d => d.Model.Elements = new List<OpenElement> { new OpenImageElement { Source = "" } }), false);
        AssertGate(CreateT58("", d => d.Model.Elements = new List<OpenElement> { new OpenVideoElement { Source = "" } }), false);
    }

    // ---- T880: reordering a multi-selection must not depend on the click order ----

    private static (EditorViewModel vm, EditorDocument doc) Create4()
    {
        var (vm, doc, _, _) = Create(4);
        doc.Elements[0].Title = "A";
        doc.Elements[1].Title = "B";
        doc.Elements[2].Title = "C";
        doc.Elements[3].Title = "D";
        return (vm, doc);
    }

    private static void SelectTitles(EditorDocument doc, params string[] titles) =>
        doc.Selection.SetIds(titles.Select(t => doc.Elements.First(e => e.Title == t).Id).ToList());

    private static List<string> Order(EditorDocument doc) => doc.Elements.Select(e => e.Title).ToList();

    [Fact]
    public void T880_BringForward_selected_block_moves_regardless_of_click_order()
    {
        // Select C then B (click order C, B): BringForward gives A D B C.
        var (vm, doc) = Create4();
        SelectTitles(doc, "C", "B");
        Cmd(vm, "Edit.BringForward").Execute(null);
        Assert.Equal(new[] { "A", "D", "B", "C" }, Order(doc));
    }

    [Fact]
    public void T880_BringForward_unbroken_run_at_the_end_changes_nothing()
    {
        // Select D then C: C D form an unbroken selected run at the end -> BringForward changes nothing.
        var (vm, doc) = Create4();
        var before = Order(doc);
        SelectTitles(doc, "D", "C");
        var log = Listen(vm);
        Cmd(vm, "Edit.BringForward").Execute(null);
        Assert.Equal(before, Order(doc));
        Assert.DoesNotContain(log, m => m.Key == "edt.msg.reordered");
    }

    [Fact]
    public void T880_SendBackward_unbroken_run_at_the_start_changes_nothing()
    {
        // Select B then A: A B form an unbroken selected run at the start -> SendBackward changes nothing.
        var (vm, doc) = Create4();
        var before = Order(doc);
        SelectTitles(doc, "B", "A");
        var log = Listen(vm);
        Cmd(vm, "Edit.SendBackward").Execute(null);
        Assert.Equal(before, Order(doc));
        Assert.DoesNotContain(log, m => m.Key == "edt.msg.reordered");
    }

    [Fact]
    public void T880_BringToFront_selected_block_moves_regardless_of_click_order()
    {
        // Select C then A: BringToFront gives B D A C.
        var (vm, doc) = Create4();
        SelectTitles(doc, "C", "A");
        Cmd(vm, "Edit.BringToFront").Execute(null);
        Assert.Equal(new[] { "B", "D", "A", "C" }, Order(doc));
    }

    [Fact]
    public void T880_SendToBack_selected_block_moves_regardless_of_click_order()
    {
        // SendToBack with D then B gives B D A C.
        var (vm, doc) = Create4();
        SelectTitles(doc, "D", "B");
        Cmd(vm, "Edit.SendToBack").Execute(null);
        Assert.Equal(new[] { "B", "D", "A", "C" }, Order(doc));
    }

    [Fact]
    public void T880_One_undo_restores_the_original_order_after_a_multi_reorder()
    {
        // Click order C, B for BringForward (A D B C): one undo must give back A B C D.
        var (vm, doc) = Create4();
        var before = Order(doc);
        SelectTitles(doc, "C", "B");
        Cmd(vm, "Edit.BringForward").Execute(null);
        Assert.Equal(new[] { "A", "D", "B", "C" }, Order(doc));
        Cmd(vm, "History.Undo").Execute(null);
        Assert.Equal(before, Order(doc));
    }
}
