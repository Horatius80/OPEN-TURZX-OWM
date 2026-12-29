// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;

namespace OpenTurzx.App.Dialogs;

// S09 shared dialogs (Dlg.Confirm, Dlg.Error). Code-built, never activates itself.
public enum EditorUnsavedChoice { Stay, Discard, Save, Apply }

public class DialogWindow : Window
{
    private TextBlock? _bodyText;
    private const string ErrorId = "Dlg.Error";
    public const string NoticeId = "Dlg.Notice";
    public const string LibraryCopyId = "Dlg.LibraryCopy";
    public const string EditorUnsavedId = "Dlg.EditorUnsaved";

    public EditorUnsavedChoice UnsavedChoice { get; private set; } = EditorUnsavedChoice.Stay;

    /// <summary>"empty" when the user chose "Use empty folder" in Dlg.LibraryCopy (Result is Ok then).</summary>
    public string? Choice { get; private set; }

    // S19 1.6/7: Copy themes (default) / Use empty folder / Cancel.
    public static LibraryCopyChoice AskLibraryCopy(LocalizationService loc)
    {
        var dlg = Create(new ConfirmRequest(LibraryCopyId, "set.library.copyask.title", "set.library.copyask.msg", DialogButton.Ok), loc);
        AttachActiveOwner(dlg);
        dlg.ShowDialog();
        return dlg.Result != DialogButton.Ok ? LibraryCopyChoice.Cancel : dlg.Choice == "empty" ? LibraryCopyChoice.Empty : LibraryCopyChoice.Copy;
    }

    // Button chosen by the user; set when a dialog button is invoked.
    public DialogButton? Result { get; protected set; }

    private Button? _cancelButton;

    protected override void OnKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Escape && !e.Handled && _cancelButton is { } cb)
        {
            e.Handled = true;
            cb.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, cb));
            return;
        }

        base.OnKeyDown(e);
    }

    private static void AttachActiveOwner(Window dlg)
    {
        var app = Application.Current;
        var owner = app?.Windows.OfType<Window>().FirstOrDefault(w => w != dlg && w.IsActive && w.IsVisible)
            ?? app?.Windows.OfType<Window>().FirstOrDefault(w => w != dlg && w.IsVisible)
            ?? (app?.MainWindow is { IsVisible: true } main && main != dlg ? main : null);
        if (owner is not null)
        {
            dlg.Owner = owner;
            dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
    }

    public static DialogWindow Create(ConfirmRequest req, LocalizationService loc)
        => Create(req, loc, OpenTurzx.App.Shell.ThemeMode.Light);

    public static DialogWindow Create(ConfirmRequest req, LocalizationService loc, OpenTurzx.App.Shell.ThemeMode fallbackTheme)
    {
        var w = new DialogWindow();
        w.Build(req, loc, fallbackTheme);
        return w;
    }

    // Error variant with literal (already localized/formatted) title and message, e.g. for the crash handler.
    public static DialogWindow CreateError(string title, string message, LocalizationService loc, OpenTurzx.App.Shell.ThemeMode fallbackTheme)
        => CreateLiteral(new ConfirmRequest(ErrorId, title, message, DialogButton.Ok), loc, fallbackTheme);

    // Notice variant with literal title and message (installer prompts).
    public static DialogWindow CreateNotice(string title, string message, LocalizationService loc, OpenTurzx.App.Shell.ThemeMode fallbackTheme)
        => CreateLiteral(new ConfirmRequest(NoticeId, title, message, DialogButton.Ok), loc, fallbackTheme);

    // Yes/No confirm with literal title and message; No (Cancel) is the default.
    public static DialogWindow CreateEditorUnsaved(LocalizationService loc, string themeName, OpenTurzx.App.Shell.ThemeMode fallbackTheme = OpenTurzx.App.Shell.ThemeMode.Light)
    {
        var w = new DialogWindow();
        w.Build(new ConfirmRequest(EditorUnsavedId, "edt.dlg.unsaved.title", "edt.dlg.unsaved.ask:" + themeName, DialogButton.Ok), loc, fallbackTheme, glyphOverride: "", fontOverride: "Font.SystemIcons");
        return w;
    }

    public static EditorUnsavedChoice AskEditorUnsaved(LocalizationService loc, string themeName, OpenTurzx.App.Shell.ThemeMode fallbackTheme = OpenTurzx.App.Shell.ThemeMode.Light)
    {
        var dlg = CreateEditorUnsaved(loc, themeName, fallbackTheme);
        AttachActiveOwner(dlg);
        dlg.ShowDialog();
        return dlg.UnsavedChoice;
    }

    public static DialogWindow CreateEditorRecovery(LocalizationService loc, string themeName, DateTimeOffset savedAt, OpenTurzx.App.Shell.ThemeMode fallbackTheme = OpenTurzx.App.Shell.ThemeMode.Light)
    {
        var title = loc.Get("edt.dlg.restore.title");
        var time = savedAt.ToLocalTime().ToString("g", System.Globalization.CultureInfo.CurrentCulture);
        var msg = loc.Get("edt.dlg.restore.msg").Replace("{name}", themeName, StringComparison.Ordinal).Replace("{time}", time, StringComparison.Ordinal);
        return CreateLiteral(new ConfirmRequest("Dlg.EditorRecovery", title, msg, DialogButton.Ok, "edt.dlg.restore.ok", "edt.dlg.restore.discard"), loc, fallbackTheme, glyphOverride: "", fontOverride: "IconFont");
    }

    public static bool AskEditorRecovery(LocalizationService loc, string themeName, DateTimeOffset savedAt, OpenTurzx.App.Shell.ThemeMode fallbackTheme = OpenTurzx.App.Shell.ThemeMode.Light)
    {
        var dlg = CreateEditorRecovery(loc, themeName, savedAt, fallbackTheme);
        AttachActiveOwner(dlg);
        dlg.ShowDialog();
        return dlg.Result == DialogButton.Ok;
    }

    public static DialogWindow CreateNeedMain(LocalizationService loc, OpenTurzx.App.Shell.ThemeMode fallbackTheme = OpenTurzx.App.Shell.ThemeMode.Light)
    {
        var title = loc.Get("edt.dlg.needmain.title");
        var msg = loc.Get("edt.dlg.needmain.msg");
        return CreateLiteral(new ConfirmRequest("Dlg.EditorNeedMain", title, msg, DialogButton.Ok, "edt.dlg.needmain.start", "dlg.btn.cancel"), loc, fallbackTheme, glyphOverride: "", fontOverride: "Font.SystemIcons");
    }

    public static bool AskNeedMain(LocalizationService loc, OpenTurzx.App.Shell.ThemeMode fallbackTheme = OpenTurzx.App.Shell.ThemeMode.Light)
    {
        var dlg = CreateNeedMain(loc, fallbackTheme);
        AttachActiveOwner(dlg);
        dlg.ShowDialog();
        return dlg.Result == DialogButton.Ok;
    }

    public static DialogWindow CreateDesktopWarn(LocalizationService loc, OpenTurzx.App.Shell.ThemeMode fallbackTheme = OpenTurzx.App.Shell.ThemeMode.Light)
        => CreateLiteral(new ConfirmRequest("Dlg.DesktopWarn", loc.Get("dev.desktopMode.warnTitle"), loc.Get("dev.desktopMode.warnBody"), DialogButton.Cancel, "dev.desktopMode.warnOk", "dev.desktopMode.warnCancel"), loc, fallbackTheme, glyphOverride: "", fontOverride: "IconFont");

    public static DialogWindow CreateDesktopDriverInstall(LocalizationService loc, OpenTurzx.App.Shell.ThemeMode fallbackTheme = OpenTurzx.App.Shell.ThemeMode.Light)
    {
        var w = new DialogWindow();
        w.Build(new ConfirmRequest("Dlg.DesktopDriver", loc.Get("dev.desktopMode.driverTitle"), loc.Get("dev.desktopMode.driverBody"), DialogButton.Ok, "dev.desktopMode.driverInstall", "dev.desktopMode.driverClose"), loc, fallbackTheme, literal: true, glyphOverride: "", fontOverride: "IconFont");
        ExposeMergedResources(w);
        return w;
    }

    public static DialogWindow CreateDesktop20sConfirm(LocalizationService loc, OpenTurzx.App.Shell.ThemeMode fallbackTheme = OpenTurzx.App.Shell.ThemeMode.Light, int seconds = 20, TimeSpan? tickInterval = null)
    {
        int remaining = Math.Max(1, seconds);
        string FormatBody(int sec) => loc.Get("dev.desktopMode.confirmBody").Replace("{seconds}", sec.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        var w = CreateLiteral(new ConfirmRequest("Dlg.DesktopConfirm", loc.Get("dev.desktopMode.confirmTitle"), FormatBody(remaining), DialogButton.Cancel, "dev.desktopMode.confirmOk", "dev.desktopMode.confirmRevert"), loc, fallbackTheme);
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = tickInterval ?? TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) =>
        {
            remaining--;
            if (remaining <= 0)
            {
                timer.Stop();
                w.Result = DialogButton.Cancel;
                w.Close();
            }
            else if (w._bodyText is not null)
            {
                w._bodyText.Text = FormatBody(remaining);
            }
        };
        w.Loaded += (_, _) => timer.Start();
        w.Closed += (_, _) => timer.Stop();
        return w;
    }

    public static DialogWindow CreateDesktopFailedReturn(LocalizationService loc, OpenTurzx.App.Shell.ThemeMode fallbackTheme = OpenTurzx.App.Shell.ThemeMode.Light)
        => CreateLiteral(new ConfirmRequest("Dlg.DesktopFailed", loc.Get("dev.desktopMode.failedTitle"), loc.Get("dev.desktopMode.failedBody"), DialogButton.Cancel, "dev.desktopMode.failedRetry", "dev.desktopMode.failedClose"), loc, fallbackTheme);

    private static void ExposeMergedResources(DialogWindow w)
    {
        foreach (var d in w.Resources.MergedDictionaries.ToList())
            foreach (System.Collections.DictionaryEntry e in d)
                w.Resources[e.Key] = e.Value;
    }

    public static DialogWindow CreatePawnIoFirstRun(LocalizationService loc, OpenTurzx.App.Shell.ThemeMode fallbackTheme = OpenTurzx.App.Shell.ThemeMode.Light)
    {
        var w = CreateLiteral(new ConfirmRequest("Dlg.PawnIoFirstRun", loc.Get("pawnio.firstRun.title"), loc.Get("pawnio.firstRun.msg"), DialogButton.Cancel, "pawnio.firstRun.download", "pawnio.firstRun.close"), loc, fallbackTheme, glyphOverride: "", fontOverride: "IconFont");
        StyleWideButton(w, "Dlg.PawnIoFirstRun.Ok");
        StyleWideButton(w, "Dlg.PawnIoFirstRun.Cancel");
        return w;
    }

    private static void StyleWideButton(DependencyObject root, string automationId)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is Button b && AutomationProperties.GetAutomationId(b) == automationId)
            {
                b.MinWidth = 172;
                b.Padding = new Thickness(24, 2, 24, 4);
                b.HorizontalContentAlignment = HorizontalAlignment.Center;
                b.VerticalContentAlignment = VerticalAlignment.Center;
                return;
            }
            if (child is DependencyObject dep) StyleWideButton(dep, automationId);
        }
    }

    public static DialogWindow CreateConfirm(string title, string message, LocalizationService loc, OpenTurzx.App.Shell.ThemeMode fallbackTheme)
        => CreateLiteral(new ConfirmRequest("Dlg.Confirm", title, message, DialogButton.Cancel, "dlg.btn.yes", "dlg.btn.no"), loc, fallbackTheme);

    private static DialogWindow CreateLiteral(ConfirmRequest req, LocalizationService loc, OpenTurzx.App.Shell.ThemeMode fallbackTheme, string? glyphOverride = null, string? fontOverride = null)
    {
        var w = new DialogWindow();
        w.Build(req, loc, fallbackTheme, literal: true, glyphOverride: glyphOverride, fontOverride: fontOverride);
        // No app resources yet (crash/installer before app start): expose the merged theme entries on the window itself.
        foreach (var d in w.Resources.MergedDictionaries.ToList())
        {
            foreach (System.Collections.DictionaryEntry e in d)
            {
                w.Resources[e.Key] = e.Value;
            }
        }

        return w;
    }

    private void Build(ConfirmRequest req, LocalizationService loc, OpenTurzx.App.Shell.ThemeMode fallbackTheme, bool literal = false, string? glyphOverride = null, string? fontOverride = null)
    {
        // "key:N" with a plural family (key.other) = counted text, {count} = N (e.g. dev.sub.delete.msg:1);
        // otherwise "key:text" fills {name} with text, also when the name is a number.
        var sep = req.Message.IndexOf(':');
        var message = literal ? req.Message
            : sep <= 0 ? loc.Get(req.Message)
            : long.TryParse(req.Message[(sep + 1)..], out var n) && loc.Keys("en").Contains(req.Message[..sep] + ".other")
                ? loc.Get(req.Message[..sep], n).Replace("{count}", n.ToString(System.Globalization.CultureInfo.CurrentCulture))
                : loc.Get(req.Message[..sep]).Replace("{name}", req.Message[(sep + 1)..]);
        if (TryFindResource("Style.Card") is null)
        {
            OpenTurzx.App.Shell.ThemeManager.Apply(fallbackTheme, Resources);
        }

        AutomationProperties.SetAutomationId(this, req.DialogId);
        Title = literal ? req.Title : loc.Get(req.Title);
        AutomationProperties.SetName(this, Title);
        SetResourceReference(BackgroundProperty, "Brush.Window.Bg");
        SetResourceReference(ForegroundProperty, "Brush.Window.Fg");
        ShowActivated = false;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        // Look: user decision 2026-12-25 (shared DialogFrame, approved picture sheet3).
        SetResourceReference(FontFamilyProperty, "BodyFont");
        SizeToContent = SizeToContent.WidthAndHeight;
        var text = _bodyText = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 18, LineHeight = 25, Margin = new Thickness(0, 0, 0, 28) };
        text.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Window.Fg");
        var isNotice = req.DialogId == NoticeId;
        // T1017 (user decision 2026-12-26, approved overview-1/2.png): delete confirm rail icon = E74D (Delete) in Font.SystemIcons.
        var deleteConfirm = !literal && req.Title == "dev.sub.delete.title";
        var glyph = req.DialogId == ErrorId ? "\uF3F1" : isNotice ? "\uF4A4" : deleteConfirm ? "\uE74D" : "\uF86A";
        AutomationProperties.SetName(text, message);
        Panel buttons = req.DialogId == EditorUnsavedId ? new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Rows = 2, HorizontalAlignment = HorizontalAlignment.Right } : new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };

        var cancelDefault = req.DefaultButton == DialogButton.Cancel;
        if (req.DialogId == EditorUnsavedId)
        {
            void AddChoice(string suffix, string key, EditorUnsavedChoice choice, bool isDefault, bool isCancel)
            {
                var b = AddButton(buttons, EditorUnsavedId + suffix, loc.Get(key), null, isDefault, isCancel);
                b.Margin = new Thickness(12, 8, 0, 0);
                b.Click += (_, _) => { UnsavedChoice = choice; Result = choice == EditorUnsavedChoice.Stay ? DialogButton.Cancel : DialogButton.Ok; Close(); };
            }
            AddChoice(".Apply", "edt.dlg.savechoice.apply", EditorUnsavedChoice.Apply, true, false);
            AddChoice(".Save", "edt.dlg.savechoice.ok", EditorUnsavedChoice.Save, false, false);
            AddChoice(".Discard", "edt.dlg.unsaved.closediscard", EditorUnsavedChoice.Discard, false, false);
            AddChoice(".Stay", "edt.dlg.unsaved.stay", EditorUnsavedChoice.Stay, false, true);
        }
        else if (req.DialogId == LibraryCopyId)
        {
            AddButton(buttons, LibraryCopyId + ".Copy", loc.Get("set.library.copyask.copy"), DialogButton.Ok, true, false);
            var empty = AddButton(buttons, LibraryCopyId + ".Empty", loc.Get("set.library.copyask.empty"), null, false, false);
            empty.Click += (_, _) => { Choice = "empty"; Result = DialogButton.Ok; Close(); };
            AddButton(buttons, LibraryCopyId + ".Cancel", loc.Get("dlg.btn.cancel"), DialogButton.Cancel, false, true);
        }
        else if (isNotice)
        {
            AddButton(buttons, NoticeId + ".Ok", loc.Get(req.OkLabelKey ?? "dlg.btn.ok"), DialogButton.Ok, true, true);
        }
        else if (req.DialogId == ErrorId)
        {
            var copy = AddButton(buttons, ErrorId + ".Copy", loc.Get("dlg.error.copy.btn"), null, false, false);
            copy.MinWidth = 210;
            copy.Click += (_, _) => TryCopy(message);
            AddButton(buttons, ErrorId + ".Ok", loc.Get("dlg.btn.ok"), DialogButton.Ok, true, true);
        }
        else
        {
            var okLabel = loc.Get(req.OkLabelKey ?? "dlg.btn.ok");
            if (okLabel.StartsWith("[!", StringComparison.Ordinal))
            {
                okLabel = loc.Get("dlg.btn.ok");
            }

            AddButton(buttons, req.DialogId + ".Ok", okLabel, DialogButton.Ok, !cancelDefault, !cancelDefault);
            AddButton(buttons, req.DialogId + ".Cancel", loc.Get(req.CancelLabelKey ?? "dlg.btn.cancel"), DialogButton.Cancel, cancelDefault, true);
        }

        var scroll = new ScrollViewer
        {
            Content = text,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = 334,
        };
        var body = new StackPanel { Margin = new Thickness(24, 22, 24, 24) };
        body.Children.Add(scroll);
        body.Children.Add(buttons);
        Content = body;

        var cancel = _cancelButton;
        var close = DialogFrame.Apply(this, glyphOverride ?? glyph, () =>
        {
            if (cancel is not null)
            {
                cancel.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, cancel));
            }
            else
            {
                Close();
            }
        }, fontOverride ?? (deleteConfirm ? "Font.SystemIcons" : "IconFont"));
        AutomationProperties.SetName(close, loc.Get("common.close.btn"));
        // Final window values, set after Apply so the frame does not add to them.
        MinWidth = 440;
        MaxWidth = 600;
        MaxHeight = 480;
    }

    private Button AddButton(Panel host, string id, string label, DialogButton? result, bool isDefault, bool isCancel)
    {
        var b = new Button { Content = label, Margin = new Thickness(12, 0, 0, 0), MinWidth = 120, Height = 40, Padding = new Thickness(18, 2, 18, 4), IsDefault = isDefault, IsCancel = isCancel };
        AutomationProperties.SetAutomationId(b, id);
        AutomationProperties.SetName(b, label);
        if (result is { } r)
        {
            b.Click += (_, _) =>
            {
                Result = r;
                Close();
            };
        }

        b.SetResourceReference(FrameworkElement.StyleProperty, "S20.Btn");
        b.FontSize = 19;
        if (!isDefault)
        {
            b.SetResourceReference(Control.BackgroundProperty, "S18.Br.BtnOffFill");
            b.SetResourceReference(Control.ForegroundProperty, "S18.Br.FF000000");
        }

        if (isCancel)
        {
            _cancelButton = b;
        }

        host.Children.Add(b);
        return b;
    }

    private static void TryCopy(string details)
    {
        try
        {
            Clipboard.SetText(details);
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            // Clipboard busy; nothing to do.
        }
    }
}
