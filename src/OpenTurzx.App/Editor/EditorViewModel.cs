// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows.Input;
using OpenTurzx.App.Editor.Infrastructure;
using OpenTurzx.Core.Localization;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;

namespace OpenTurzx.App.Editor;

// S15 sec 2 + 2.1, task P4. Menu id -> ICommand over OpenTurzx.Editor. No UI code: dialogs and pickers are
// requested through events (the view answers by calling the matching public method). Each action = one undo step.
public sealed class EditorViewModel : ObservableObject
{
    private static readonly int[] ZoomSteps = { 25, 50, 75, 100, 150, 200, 300, 400, 800 };

    private readonly ClipboardService _clipboard;
    private readonly SaveService _save;
    private readonly ViewTransform _view;
    private string _themePath;
    private bool _keepOldName;
    private string _nameBeforeSaveAs = null!;
    private bool _sampleData = true;
    private AlignRef _alignRef = AlignRef.Selection;

    public EditorViewModel(EditorDocument document, ClipboardService clipboard, SaveService save,
        ViewTransform view, string themePath)
    {
        Document = document;
        CopyPlacement.RegisterNameResolver(Document, e => DisplayName(Document, e, Lookup));
        _clipboard = clipboard;
        _save = save;
        _view = view;
        _themePath = themePath;
        MenuCommands = BuildCommands();
    }

    public Func<OpenTurzx.Core.Render.RenderGeometryContext?>? GeometryContext { get; set; }

    public EditorDocument Document { get; }

    // Keyed by S15 sec 1 menu item ("Edit.Copy", "Add.Text", ...).
    public IReadOnlyDictionary<string, ICommand?> MenuCommands { get; }

    public bool IsDirty => !Document.History.IsAtSavedPoint;

    public string ThemePath => _themePath;

    // T58: a theme has a background when opened from a path, chosen (9-char ARGB), or item 0 is media with a source.
    public bool HasBackground =>
        _themePath.Length > 0
        || Document.Model.Background.Length == 9
        || (Document.Model.Elements.Count > 0 && Document.Model.Elements[0] switch
        {
            OpenImageElement i => !string.IsNullOrEmpty(i.Source),
            OpenVideoElement v => !string.IsNullOrEmpty(v.Source),
            _ => false,
        });

    public bool NeedsBackground => !HasBackground;

    public bool SampleData
    {
        get => _sampleData;
        private set => Set(ref _sampleData, value);
    }

    public AlignRef AlignReference
    {
        get => _alignRef;
        set => Set(ref _alignRef, value);
    }

    // View-side requests (dialogs, pickers, window actions), keyed by menu id.
    public event Action<string>? ActionRequested;
    public event Action? FitRequested;
    public event Action<string>? SaveFailed;
    public event Action<string>? Restored;
    public event Action<string, (string Name, object Value)[]>? MessageRaised;

    private void Say(string key, params (string Name, object Value)[] args) => MessageRaised?.Invoke(key, args);

    // Localised text lookup set by the view; used for the kind fallback of DisplayName.
    public Func<string, string>? Lookup { get; set; }

    // Trimmed title, else bound data name, else localised kind name; never the raw id. Shared by layer list and messages.
    public static string DisplayName(EditorDocument document, string id, Func<string, string>? text) =>
        document.Find(id) is { } e ? DisplayName(document, e, text) : id;

    public static string DisplayName(EditorDocument document, OpenElement e, Func<string, string>? text)
    {
        if (!string.IsNullOrWhiteSpace(e.Title)) return e.Title.Trim();
        if (DataNames.TryOf(e.Binding?.Key) is { } dataName) return dataName;
        if (!string.IsNullOrWhiteSpace(e.Binding?.Key)) return e.Binding!.Key;
        var kindKey = e.Kind.ToLowerInvariant() switch
        {
            "label" => "edt.tb.add.label",
            "datetime" => "edt.tb.add.datetime",
            "weather" => "edt.tb.add.weather",
            "bar" => "edt.tb.add.bar",
            "ring" => "edt.tb.add.ring",
            "needle" => "edt.tb.add.needle",
            "chart" => "edt.tb.add.chart",
            "hand" => "edt.tb.add.hand",
            "image" => "edt.tb.add.image",
            "video" => "edt.tb.add.video",
            _ => null,
        };
        if (kindKey is null || text?.Invoke(kindKey) is not { } kind) return e.Kind;
        return kind.StartsWith("[!", StringComparison.Ordinal) ? e.Kind : kind;
    }

    private string? Primary => Document.Selection.Ids.Count > 0 ? Document.Selection.Ids[^1] : null;
    private IReadOnlyList<string> Ids => Document.Selection.Ids.ToList();

    public void Rename(string elementId, string newTitle)
    {
        if (string.IsNullOrWhiteSpace(newTitle))
        {
            return;
        }
        if (Run(new SetPropertyCommand(elementId, "Title", newTitle)))
        {
            Say("edt.msg.renamed", ("name", newTitle));
        }
    }

    // T50b1 group font. Editable = existing; values are common values or empty/null when mixed.
    private List<OpenFont?> EditableFonts() => Ids.Where(id => Document.Find(id) is not null)
        .Select(id => Document.Find(id) switch
        {
            OpenLabelElement l => l.Font,
            OpenDateTimeElement d => d.Font,
            OpenWeatherElement w => w.Font,
            _ => null,
        }).ToList();

    public bool MultiHasFont => EditableFonts() is { Count: > 0 } f && f.All(x => x is not null);

    private T? Common<T>(Func<OpenFont, T> get) =>
        MultiHasFont && EditableFonts().Select(f => get(f!)).Distinct().ToList() is { Count: 1 } v ? v[0] : default;

    public string MultiFontFamily => Common(f => f.Family) ?? "";

    public string MultiFontSize => MultiHasFont && Common(f => f.Size) is var s && s != 0 ? s.ToString(System.Globalization.CultureInfo.InvariantCulture) : "";

    public bool? MultiFontBold => MultiHasFont && EditableFonts().Select(f => f!.Bold).Distinct().ToList() is { Count: 1 } b ? b[0] : null;

    public string? MultiFontColor => Common(f => f.Color);

    private int _fontSession;

    // The counter in the merge key stops the time-window merge from joining edits across sessions.
    public void NewFontSession()
    {
        _fontSession++;
        Document.History.EndEditSession();
    }

    // Returns false when nothing changed (bad value, image in selection, all equal).
    public bool ApplyFont(string path, object value, string sessionKey)
    {
        object v = value;
        if (path == "font.size")
        {
            if (!long.TryParse(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture), System.Globalization.NumberStyles.AllowLeadingSign | System.Globalization.NumberStyles.AllowLeadingWhite | System.Globalization.NumberStyles.AllowTrailingWhite,
                    System.Globalization.CultureInfo.InvariantCulture, out long size))
            {
                Say("edt.msg.fontsize.bad");
                return false;
            }
            v = (int)Math.Clamp(size, 10L, 200L);
        }
        if (!MultiHasFont)
        {
            return false;
        }
        object? Current(OpenFont f) => path switch
        {
            "font.family" => f.Family,
            "font.size" => f.Size,
            "font.bold" => f.Bold,
            _ => f.Color,
        };
        var cmds = Ids.Where(id => Document.Find(id) is not null)
            .Zip(EditableFonts(), (id, f) => (id, f))
            .Where(x => !Equals(Current(x.f!), v))
            .Select(x => (IEditorCommand)new SetPropertyCommand(x.id, path, v)).ToList();
        if (cmds.Count == 0)
        {
            return false;
        }
        Document.History.BeginEditSession(sessionKey);
        bool ran = Run(new CompositeCommand(cmds, path + ":" + sessionKey + ":" + _fontSession));
        if (ran)
        {
            Say("edt.msg.fontset", ("family", MultiFontFamily), ("size", MultiFontSize));
        }
        return ran;
    }

    private void AddCentred(OpenElement el, IEditorCommand? cmd = null)
    {
        var ctx = GeometryContext?.Invoke();
        var (ox, oy) = ElementGeometry.Origin(el, ctx);
        var (w, h) = ElementGeometry.BoxSize(el, ctx);
        el.X = (int)Math.Round((Document.Model.Canvas.Width - w) / 2 - (ox - el.X));
        el.Y = (int)Math.Round((Document.Model.Canvas.Height - h) / 2 - (oy - el.Y));
        AddOne(el, cmd);
    }

    /// <summary>Adds a picked image as asset + centred element in one undo step.</summary>
    public void AddImage(string assetName, byte[] bytes, int width, int height)
    {
        var el = (OpenImageElement)Make("image", 0, 0, null);
        el.Source = assetName;
        el.Width = width;
        el.Height = height;
        AddCentred(el, WithAsset(assetName, bytes, new AddElementCommand(el)));
    }

    /// <summary>Adds an imported video as asset + centred element in one undo step.</summary>
    public void AddVideo(string assetName, byte[] bytes)
    {
        var el = (OpenVideoElement)Make("video", 0, 0, null);
        el.Source = assetName;
        el.Fit = "cover";
        AddCentred(el, WithAsset(assetName, bytes, new AddElementCommand(el)));
    }

    public string? ValidateSave()
    {
        string name = Document.Model.Name;
        // T749: Save As renames the document first; the OLD name must still validate (bad-name tests).
        if (_keepOldName)
        {
            name = _nameBeforeSaveAs;
        }
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0)
        {
            return "edt.msg.save.badname";
        }
        if (Document.Model.Elements.Count == 0)
        {
            return "edt.msg.save.empty";
        }
        bool mediaFirst = Document.Model.Elements[0] is OpenImageElement or OpenVideoElement;
        if (!mediaFirst && Document.Model.Background.Length != 9)
        {
            return "edt.msg.save.firstitem";
        }
        return null;
    }

    public bool Save()
    {
        string? bad = ValidateSave();
        if (bad is not null)
        {
            Say(bad);
            return false;
        }
        SaveResult r = _save.Save(Document, _themePath, _themePath);
        if (!r.Success)
        {
            SaveFailed?.Invoke(r.Error ?? "");
            return false;
        }
        Document.History.MarkSaved();
        Changed();
        if (!string.IsNullOrEmpty(r.Error)) Say("edt.msg.restorecopyfail", ("error", r.Error));
        return true;
    }

    public bool SaveAs(string path)
    {
        // T749: OLD MainViewModel.cs:306 sets the theme name to the saved file name. Validate the
        // old name first so a bad name is refused (edt.msg.save.badname) before anything is renamed
        // or written; restore the name when Save() fails, same as the _themePath rollback.
        string old = _themePath;
        string oldName = Document.Model.Name;
        _keepOldName = true;
        _nameBeforeSaveAs = oldName;
        try
        {
            _themePath = path;
            Document.Model.Name = Path.GetFileNameWithoutExtension(path);
            if (Save())
            {
                Raise(nameof(ThemePath));
                Raise(nameof(HasBackground));
                Raise(nameof(NeedsBackground));
                return true;
            }
            _themePath = old;
            Document.Model.Name = oldName;
            return false;
        }
        finally
        {
            _keepOldName = false;
        }
    }

    public bool Restore()
    {
        if (_themePath.Length == 0)
        {
            return false;
        }
        SaveResult r = _save.Restore(_themePath);
        if (!r.Success)
        {
            if (r.Error is not null)
            {
                SaveFailed?.Invoke(r.Error);
            }
            return false;
        }
        _save.Autosave.Discard(_themePath);
        Restored?.Invoke(_themePath);
        return true;
    }

    public void SetBackgroundColour(string argbHex) => Run(BackgroundTool.SetColour(Document, argbHex));

    public void SetBackgroundTransparent() => Run(BackgroundTool.SetTransparent(Document));

    public void SetBackgroundImage(string assetName, byte[] bytes)
    {
        IEditorCommand? cmd = WithAsset(assetName, bytes, BackgroundTool.SetImage(Document, assetName));
        if (Run(cmd))
        {
            Say("edt.msg.bgset");
        }
    }

    public void SetBackgroundVideo(string assetName, byte[] bytes) =>
        SetBackgroundVideo(assetName, bytes, null, null);

    // T447: optional frame-0 still asset; both assets + the element are one undo step.
    public void SetBackgroundVideo(string assetName, byte[] bytes, string? stillName, byte[]? stillBytes)
    {
        var cmd = WithAsset(assetName, bytes, BackgroundTool.SetVideo(Document, assetName, stillName));
        if (stillName is not null && stillBytes is not null) cmd = WithAsset(stillName, stillBytes, cmd);
        Run(cmd);
    }

    public void FitTo(int viewportWidth, int viewportHeight) =>
        _view.FitToViewport(Document.Model.Canvas.Width, Document.Model.Canvas.Height, viewportWidth, viewportHeight);

    private IEditorCommand? WithAsset(string name, byte[] bytes, IEditorCommand? bg)
    {
        if (bg is null)
        {
            return null;
        }
        var list = new List<IEditorCommand>();
        if (!Document.Model.Assets.ContainsKey(name))
        {
            list.Add(new AddAssetCommand(name, bytes));
        }
        list.Add(bg);
        return new CompositeCommand(list, null);
    }

    // True when the command actually ran (Document.Execute skips it when CanExecute is false).
    private bool Run(IEditorCommand? cmd)
    {
        bool ran = cmd is not null && cmd.CanExecute(Document);
        if (ran)
        {
            Document.Execute(cmd!);
        }
        Changed();
        return ran;
    }

    private void Changed()
    {
        Raise(nameof(IsDirty));
        Raise(nameof(HasBackground));
        Raise(nameof(NeedsBackground));
        CommandManager.InvalidateRequerySuggested();
    }

    private void AddOne(OpenElement el, IEditorCommand? cmd = null)
    {
        if (Run(cmd ?? new AddElementCommand(el)))
        {
            Document.Selection.SelectOnly(el.Id);
            Say("edt.msg.added", ("name", DisplayName(Document, el.Id, Lookup)));
        }
    }

    private OpenElement Make(string kind, int x, int y, string? binding)
    {
        OpenElement el = ElementFactory.Create(Document, kind)!;
        el.X = x;
        el.Y = y;
        if (binding is not null)
        {
            el.Binding = new OpenBinding { Key = binding, Sub = "" };
            // T570: chart needs History=10 (loader default) to render; ChartRenderer.cs:50 requires >=2 samples.
            if (kind == "chart") el.Binding.History = 10;
            el.Title = DataNames.Of(binding);
        }
        return el;
    }

    private static byte[] HandBytes(string part)
    {
        using Stream stream = typeof(AppBootstrap).Assembly.GetManifestResourceStream("OpenTurzx.App.ClockHands." + part + ".png")!;
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    // part.png, or part-2.png, ...: the first name that is unused or already holds exactly these bytes.
    private string FreeAssetName(string part, byte[] bytes)
    {
        string name = part + ".png";
        for (int i = 2; Document.Model.Assets.TryGetValue(name, out byte[]? old) && !old.AsSpan().SequenceEqual(bytes); i++)
        {
            name = $"{part}-{i}.png";
        }
        return name;
    }

    private void AddClock()
    {
        var hands = new List<IEditorCommand>();
        var used = new List<string>();
        foreach (string part in new[] { "hour", "minute", "second" })
        {
            byte[] bytes = HandBytes(part);
            string name = FreeAssetName(part, bytes);
            if (!Document.Model.Assets.ContainsKey(name))
            {
                hands.Add(new AddAssetCommand(name, bytes));
            }
            string id = Document.NewUniqueId("hand-" + part);
            var el = (OpenHandElement)OpenThemeLoader.CreateDefault("hand", id)!;
            el.Part = part;
            el.Source = name;
            el.PivotX = Document.Model.Canvas.Width / 2;
            el.PivotY = Document.Model.Canvas.Height / 2;
            el.Title = part + " hand";
            hands.Add(new AddElementCommand(el));
            used.Add(id);
        }
        if (Run(new CompositeCommand(hands, null)))
        {
            Document.Selection.SetIds(used);
            Say("edt.msg.added", ("name", string.Join(", ", used.Select(id => DisplayName(Document, id, Lookup)))));
        }
    }

    private bool ForEachSelected(Func<string, IEditorCommand> make)
    {
        var ids = Ids;
        if (ids.Count == 0)
        {
            return false;
        }
        return Run(new CompositeCommand(ids.Select(make).ToList(), null));
    }

    private IReadOnlyDictionary<string, ICommand?> BuildCommands()
    {
        var d = new Dictionary<string, ICommand?>(StringComparer.Ordinal);
        bool Sel() => Document.Selection.Ids.Count >= 1;
        bool Sel2() => Document.Selection.Ids.Count >= 2;
        bool Sel3() => Document.Selection.Ids.Count >= 3;

        void Add(string key, Action run, Func<bool>? can = null) =>
            d[key] = new RelayCommand(_ => run(), can is null ? null : _ => can());
        void Request(string key, Func<bool>? can = null) => Add(key, () => ActionRequested?.Invoke(key), can);

        // File
        Request("File.New");
        Request("File.Open");
        Request("File.Save", () => HasBackground);
        Request("File.SaveAs", () => HasBackground);
        Request("File.Apply", () => HasBackground);
        Request("File.Export", () => HasBackground);

        // History
        Add("History.Undo", () => { Document.History.Undo(); Changed(); }, () => Document.History.CanUndo);
        Add("History.Redo", () => { Document.History.Redo(); Changed(); }, () => Document.History.CanRedo);

        // View
        Add("View.ZoomOut", () => { StepZoom(-1); Changed(); });
        Add("View.ZoomIn", () => { StepZoom(1); Changed(); });
        Add("View.Fit", () => { FitRequested?.Invoke(); Changed(); });
        Add("View.Actual100", () => { _view.ActualSize(); Changed(); });

        // Align
        void AlignCmd(string key, AlignMode mode) => Add(key, () =>
        {
            IEditorCommand? cmd = AlignReference == AlignRef.Selection
                ? AlignTool.Align(Document, Ids, mode)
                : AlignTool.Align(Document, Ids, mode, AlignReference, Primary);
            bool ran = Run(cmd);
            Say(ran ? "edt.msg.arranged" : "edt.msg.arrangenone");
        }, Sel);
        AlignCmd("Align.Left", AlignMode.Left);
        AlignCmd("Align.Centre", AlignMode.HorizontalCentre);
        AlignCmd("Align.Right", AlignMode.Right);
        AlignCmd("Align.Top", AlignMode.Top);
        AlignCmd("Align.Middle", AlignMode.VerticalCentre);
        AlignCmd("Align.Bottom", AlignMode.Bottom);
        Add("Align.DistributeH", () => Run(DistributeTool.Distribute(Document, Ids, DistributeAxis.Horizontal)), Sel3);
        Add("Align.DistributeV", () => Run(DistributeTool.Distribute(Document, Ids, DistributeAxis.Vertical)), Sel3);
        void SizeCmd(string key, SizeMode mode) => Add(key, () =>
            {
                Run(SameSizeTool.SameSize(Document, Ids, Primary!, mode).Command);
            },
            () => Sel2() && Primary is { });
        SizeCmd("Align.SameWidth", SizeMode.Width);
        SizeCmd("Align.SameHeight", SizeMode.Height);
        SizeCmd("Align.SameSize", SizeMode.Both);

        // Add (S15 2.1 defaults)
        Add("Add.Text", () =>
        {
            OpenElement el = Make("label", 120, 100, null);
            ((OpenLabelElement)el).Text = Lookup?.Invoke("edt.label.default") ?? "Input Text";
            ((OpenLabelElement)el).Font.Align = "center";
            AddCentred(el);
        });
        Add("Add.Data", () =>
        {
            OpenElement el = Make("label", 120, 100, "CPUCLOCK_G");
            ((OpenLabelElement)el).Font.Align = "center";
            AddCentred(el);
        });
        Add("Add.StatusBar", () =>
        {
            var el = (OpenBarElement)Make("bar", 140, 230, "CPUCLOCK_G");
            el.Direction = "ltr";
            el.Binding!.Max = 100;
            el.TrackColor = "#000000";
            el.Segments = new OpenBarSegments { Length = 10, Gap = 2 };
            AddCentred(el);
        });
        Add("Add.DynamicBar", () =>
        {
            var el = (OpenBarElement)Make("bar", 50, 50, "CPUCLOCK_G");
            el.Binding!.Max = 100;
            el.Direction = "ltr";
            el.KnobSize = 20;
            el.CornerRadius = 4;
            el.Thickness = 8;
            el.Length = 200;
            el.BorderWidth = 1;
            el.FillColor = "#808080";
            el.TrackColor = "#808080";
            AddCentred(el);
        });
        Add("Add.ArcBar", () =>
        {
            var el = (OpenRingElement)Make("ring", 150, 140, "CPUCLOCK_G");
            el.Binding!.Max = 100;
            el.Diameter = 200;
            el.Thickness = 20;
            el.StartAngle = 0;
            el.Sweep = 360;
            el.TrackVisible = true;
            el.Segments = new OpenRingSegments { Arc = 15, Gap = 4 };
            AddCentred(el);
        });
        Add("Add.Needle", () =>
        {
            var el = (OpenNeedleElement)Make("needle", 150, 140, "CPULOAD");
            el.Binding!.Max = 100;
            el.Diameter = 180;
            el.NeedleStyle = "classicAuto";
            el.StartAngle = 225;
            el.Sweep = 270;
            el.NeedleColor = "#FF5722";
            el.AccentColor = "#E6EDF3";
            el.LengthPct = 82;
            el.Width = 12;
            el.HubSize = 16;
            el.Shadow = true;
            el.Thresholds = new OpenThresholds { WarnAt = 70, WarnColor = "#F5AF32", CritAt = 85, CritColor = "#E85656" };
            el.DialVisible = true;
            el.DialBgStyle = "flat";
            el.DialColor = "#1B2028";
            el.DialAlpha = 220;
            el.DialBorderWidth = 2;
            el.DialBorderColor = "#3A4659";
            el.DialTickStyle = "lines";
            el.DialTickColor = "#D8E2EF";
            el.DialTickSize = 12;
            el.DialUseThresholds = true;
            AddCentred(el);
        });
        Add("Add.Chart", () => AddCentred(Make("chart", 0, 0, "CPUCLOCK_G")));
        Add("Add.Clock", AddClock);
        Add("Add.Weather", () =>
        {
            var el = (OpenWeatherElement)Make("weather", 120, 100, null);
            el.DisplayMode = "both";
            el.Field = "temperature";
            el.Unit = "°C";
            el.IconSet = "colorFilled";
            el.IconSize = 36;
            el.IconPosition = "left";
            el.IconTextAlign = "center";
            el.IconGap = 8;
            el.Font.Size = 24;
            AddCentred(el);
        });
        Add("Add.WeatherForecastRow", () =>
        {
            var el = (OpenWeatherElement)Make("weather", 120, 100, null);
            el.DisplayMode = "forecast3Row";
            el.Width = 360;
            el.Height = 120;
            el.IconSet = "colorFilled";
            el.IconSize = 32;
            el.IconGap = 8;
            el.ShowPop = true;
            el.Font.Size = 16;
            AddCentred(el);
        });
        Add("Add.WeatherForecastCol", () =>
        {
            var el = (OpenWeatherElement)Make("weather", 120, 100, null);
            el.DisplayMode = "forecast3Col";
            el.Width = 250;
            el.Height = 168;
            el.IconSet = "colorFilled";
            el.IconSize = 28;
            el.IconGap = 6;
            el.ShowPop = true;
            el.Font.Size = 16;
            AddCentred(el);
        });
        Add("Add.MoonPhase", () =>
        {
            var el = (OpenWeatherElement)Make("weather", 120, 100, null);
            el.DisplayMode = "moonBoth";
            el.Field = "moonPhase";
            el.Format = "{moon} · {moonIllum}";
            el.IconSet = "realistic";
            el.IconSize = 52;
            el.IconPosition = "left";
            el.IconTextAlign = "center";
            el.IconGap = 10;
            el.Font.Size = 18;
            AddCentred(el);
        });
        Request("Add.Image");
        Add("Add.Animation", () => ActionRequested?.Invoke(
            Document.Elements.Any(e => e.Kind == "video") ? "Add.Animation.Exists" : "Add.Animation"));

        // Orientation
        Add("Orientation.Horizontal", () => SetOrientation(true), NotSquare);
        Add("Orientation.Vertical", () => SetOrientation(false), NotSquare);

        // Background (colour / image / video need a picker: the view answers via SetBackground*)
        Request("Background.Colour");
        Add("Background.Transparent", SetBackgroundTransparent);
        Request("Background.Image");
        Add("Background.Adjust", () => ActionRequested?.Invoke("Background.Adjust"), () => Document.Model.Elements.Count > 0 && (Document.Model.Elements[0] is OpenImageElement
            || Document.Model.Elements[0] is OpenVideoElement { Source: { Length: > 0 } source } && Document.Model.Assets.ContainsKey(source)));
        Request("Background.Video");

        // Edit
        Add("Edit.Copy", () =>
        {
            _clipboard.Copy(Document, Ids);
            int copied = Ids.Count(id => Document.Find(id) is not null);
            if (copied > 0)
            {
                Say("edt.msg.copied", ("count", copied));
            }
        }, Sel);
        Add("Edit.Cut", () =>
        {
            var ids = Ids.Where(id => Document.Find(id) is not null).ToList();
            _clipboard.Copy(Document, ids);
            if (Run(new CompositeCommand(ids.Select(id => (IEditorCommand)new DeleteElementCommand(id)).ToList(), null)))
            {
                Document.Selection.Clear();
                Say("edt.msg.cut", ("count", ids.Count));
            }
        }, Sel);
        Add("Edit.Paste", () =>
        {
            var ids = _clipboard.Paste(Document);
            if (ids.Count > 0)
            {
                Document.Selection.SetIds(ids);
                Say("edt.msg.pasted", ("count", ids.Count));
            }
            Changed();
        }, () => !string.IsNullOrWhiteSpace(_clipboard.Store.GetText()));
        Add("Edit.Duplicate", () =>
        {
            var dups = Ids.Select(id => new DuplicateElementCommand(id, " copy")).ToList();
            if (dups.Count == 0)
            {
                return;
            }
            if (Run(new CompositeCommand(dups.Cast<IEditorCommand>().ToList(), null)))
            {
                Document.Selection.SetIds(dups.Select(d => d.CopyId!).ToList());
                Changed();
                Say("edt.msg.duplicated", ("count", dups.Count));
            }
        }, Sel);
        Add("Edit.Rename", () => ActionRequested?.Invoke("Edit.Rename"), Sel);
        Add("Edit.Delete", () =>
        {
            var ids = Ids;
            var index = ids.Count == 1 ? Document.IndexOf(ids[0]) : -1;
            if (ForEachSelected(id => new DeleteElementCommand(id)))
            {
                // Select the previous element (or the first); none after a multi-delete. No status text.
                if (index >= 0 && Document.Elements.Count > 0) Document.Selection.SelectOnly(Document.Elements[Math.Max(index - 1, 0)].Id);
                else Document.Selection.Clear();
            }
        }, Sel);
        // T880: z-order of a multi-selection must not depend on the click order. Sort the selected ids by
        // Document.IndexOf (index 0 = back, last = front): descending for BringForward / SendToBack,
        // ascending for SendBackward / BringToFront. Skip a selected block that already touches the edge:
        // BringForward skips an unbroken run at the end of the list, SendBackward one at the start.
        void ReorderCmd(string key, Func<string, IEditorCommand> make, bool descending, bool skipAtEdge) => Add(key, () =>
        {
            var selected = Ids
                .Select(id => (Index: Document.IndexOf(id), Id: id))
                .Where(t => t.Index >= 0)
                .ToList();
            selected.Sort((a, b) => descending ? b.Index.CompareTo(a.Index) : a.Index.CompareTo(b.Index));
            int count = Document.Elements.Count;
            if (descending && skipAtEdge)
            {
                // Drop the selected ids that form an unbroken run reaching the end of the list (front):
                // the maximal run of consecutive indexes whose first member (highest) is count - 1.
                if (selected.Count > 0 && selected[0].Index == count - 1)
                {
                    int run = 1;
                    while (selected.Count > run && selected[run].Index == selected[run - 1].Index - 1)
                    {
                        run++;
                    }
                    selected.RemoveRange(0, run);
                }
            }
            else if (!descending && skipAtEdge)
            {
                // Drop the selected ids that form an unbroken run reaching the start of the list (back):
                // the maximal run of consecutive indexes whose first member (lowest) is 0.
                if (selected.Count > 0 && selected[0].Index == 0)
                {
                    int run = 1;
                    while (selected.Count > run && selected[run].Index == selected[run - 1].Index + 1)
                    {
                        run++;
                    }
                    selected.RemoveRange(0, run);
                }
            }
            var ids = selected.Select(t => t.Id).ToList();
            if (ids.Count > 0 && Run(new CompositeCommand(ids.Select(make).ToList(), null)))
            {
                Say("edt.msg.reordered");
            }
        }, Sel);
        ReorderCmd("Edit.BringToFront", id => new ReorderToFrontCommand(id), descending: false, skipAtEdge: false);
        ReorderCmd("Edit.BringForward", id => new BringForwardCommand(id), descending: true, skipAtEdge: true);
        ReorderCmd("Edit.SendBackward", id => new SendBackwardCommand(id), descending: false, skipAtEdge: true);
        ReorderCmd("Edit.SendToBack", id => new ReorderToBackCommand(id), descending: true, skipAtEdge: false);
        Add("Edit.SortByType", () =>
        {
            if (Run(new SortByTypeCommand()))
            {
                Say("edt.msg.sorted");
            }
        }, () => new SortByTypeCommand().CanExecute(Document));

        // Data / preview
        Add("Data.SampleToggle", () => SampleData = !SampleData);
        Request("Data.Preview");
        return d;
    }

    private bool NotSquare() => Document.Model.Canvas.Width != Document.Model.Canvas.Height;

    private void SetOrientation(bool horizontal)
    {
        var cmd = new OrientationCommand(horizontal);
        if (cmd.CanExecute(Document) && Run(cmd))
        {
            Say(horizontal ? "edt.msg.orienth" : "edt.msg.orientv", ("w", Document.Model.Canvas.Width), ("h", Document.Model.Canvas.Height));
        }
    }

    private void StepZoom(int dir)
    {
        int cur = (int)Math.Round(_view.Zoom * 100);
        int next = dir > 0
            ? ZoomSteps.FirstOrDefault(s => s > cur, ZoomSteps[^1])
            : ZoomSteps.LastOrDefault(s => s < cur, ZoomSteps[0]);
        _view.SetZoomPercent(next);
    }
}
