// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Threading;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// S09: all UiHarness-based view tests share one collection and never run in parallel (STA dispatcher race).
[CollectionDefinition("Views", DisableParallelization = true)]
public static class ViewsCollection
{
}

// S09 R1 tier-1 harness: dedicated STA thread with its own Dispatcher, off-screen
// non-activating windows, and AutomationPeer tree walk. No input emulation,
// no screen capture, no cross-process UIA.
internal sealed class UiSession : IDisposable
{
    // T45e: since T45b a dirty EditorWindow close shows a synchronous modal UnsavedPromptDialog (T45 manifest T45b).
    // No test may ever show it for real: every EditorWindow defaults to the seam answer "discard" (2) once loaded;
    // tests that assert the prompt set their own UnsavedChoiceOverride (never replaced, ??=).
    internal static Func<bool> KeepRealUnsavedPrompt { get; set; } = () => false;

    // T271: bound for UI-thread waits (Invoke/Dispose). Seam only in this commit; enforced in GREEN.
    internal static TimeSpan InvokeTimeoutOverride { get; set; } = TimeSpan.FromSeconds(90);

    static UiSession()
    {
        EventManager.RegisterClassHandler(typeof(OpenTurzx.App.Views.EditorWindow), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((s, _) => { if (s is OpenTurzx.App.Views.EditorWindow w && !KeepRealUnsavedPrompt()) w.UnsavedChoiceOverride ??= () => 2; }));
    }

    public static void PlaceOffscreen(Window window)
    {
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -32000;
        window.Top = -32000;
    }

    private readonly Thread? _thread;
    private readonly ManualResetEventSlim _ready = new(false);
    private readonly List<Window> _windows = new();
    private Dispatcher? _dispatcher;
    private Exception? _startupError;

    public UiSession()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "S09-UI-STA" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _ready.Wait();
        if (_startupError is not null)
        {
            throw new InvalidOperationException("S09 UI STA dispatcher failed to start.", _startupError);
        }
        SnapshotApplicationState();
    }

    // T080/T076: the shared Application outlives every session; MainWindowHost/ThemeController write the palette into
    // Application.Current.Resources and the first shown window becomes Application.MainWindow (DialogHelper owner).
    // Snapshot both so a shared session leaves the process-wide Application exactly as it found it.
    private ResourceDictionary[]? _appMerged;
    private KeyValuePair<object, object>[]? _appEntries;
    private Window? _appMainWindow;

    private UiSession(Dispatcher shared)
    {
        _dispatcher = shared;
        SnapshotApplicationState();
    }

    // T091: own-thread sessions (MainWindowHost/ThemeController) also write the shared Application.Current.Resources.
    private void SnapshotApplicationState()
    {
        var appDispatcher = System.Windows.Application.Current?.Dispatcher;
        if (appDispatcher is null) return;
        (_appMerged, _appEntries, _appMainWindow) = appDispatcher.Invoke(() =>
        {
            var app = System.Windows.Application.Current;
            return app is null
                ? (null, null, null)
                : (app.Resources.MergedDictionaries.ToArray(),
                   app.Resources.Keys.Cast<object>().Select(k => new KeyValuePair<object, object>(k, app.Resources[k])).ToArray(),
                   app.MainWindow);
        });
    }

    private void RestoreApplicationState()
    {
        var app = System.Windows.Application.Current;
        if (app is null || _appMerged is null || _appEntries is null) return;
        app.Resources.MergedDictionaries.Clear();
        foreach (var d in _appMerged) app.Resources.MergedDictionaries.Add(d);
        foreach (var k in app.Resources.Keys.Cast<object>().ToArray()) app.Resources.Remove(k);
        foreach (var e in _appEntries) app.Resources[e.Key] = e.Value;
        app.MainWindow = _appMainWindow;
    }

    // Process-wide STA thread that hosts the single System.Windows.Application; never shut down.
    // ThemeThumbnails.Load posts to Application.Current.Dispatcher, so themed windows must share it.
    private static readonly Lazy<Dispatcher> SharedApplicationDispatcher = new(StartSharedApplicationThread);

    public static UiSession OnApplicationThread() => new(SharedApplicationDispatcher.Value);

    private static Dispatcher StartSharedApplicationThread()
    {
        Dispatcher? dispatcher = null;
        var ready = new ManualResetEventSlim(false);
        var thread = new Thread(() =>
        {
            OffscreenGuard.Install();
            _ = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            dispatcher = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        }) { IsBackground = true, Name = "S14-APP-STA" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        return dispatcher!;
    }

    private void Run()
    {
        try
        {
            _dispatcher = Dispatcher.CurrentDispatcher;
        }
        catch (Exception ex)
        {
            _startupError = ex;
            _ready.Set();
            return;
        }

        _ready.Set();
        Dispatcher.Run();
    }

    public T Invoke<T>(Func<T> work)
    {
        var dispatcher = _dispatcher ?? throw new InvalidOperationException("S09 UI STA dispatcher is not running.");
        return RunBounded(dispatcher, () =>
        {
            OffscreenGuard.Install();
            if (_thread is null) return work();
            try { return work(); }
            finally { DetachFromApplicationBroadcast(); }
        }, DispatcherPriority.Normal);
    }

    // T840: every Application.Resources write posts a tree walk to each window of a non-application thread; that walk
    // reads MergedDictionaries while the application thread may still be mutating it (ArgumentOutOfRangeException,
    // test host crash). Remove this session's windows from WPF's broadcast list after each piece of work.
    private static void DetachFromApplicationBroadcast()
    {
        var app = System.Windows.Application.Current;
        if (app is null) return;
        const BindingFlags Internal = BindingFlags.Instance | BindingFlags.NonPublic;
        var property = typeof(System.Windows.Application).GetProperty("NonAppWindowsInternal", Internal)
            ?? throw new InvalidOperationException("WPF Application.NonAppWindowsInternal not found.");
        var windows = (WindowCollection?)property.GetValue(app)
            ?? throw new InvalidOperationException("WPF Application.NonAppWindowsInternal is null.");
        var clone = typeof(WindowCollection).GetMethod("Clone", Internal, Type.EmptyTypes)
            ?? throw new InvalidOperationException("WPF WindowCollection.Clone not found.");
        var remove = typeof(WindowCollection).GetMethod("Remove", Internal, new[] { typeof(Window) })
            ?? throw new InvalidOperationException("WPF WindowCollection.Remove not found.");
        foreach (Window window in (WindowCollection)clone.Invoke(windows, null)!)
        {
            if (window.CheckAccess()) remove.Invoke(windows, new object[] { window });
        }
    }

    // T271: WPF Dispatcher.Invoke(timeout) keeps waiting once the work has started, so a blocked UI thread hangs the caller.
    // Post the work and bound our own wait instead; work exceptions are rethrown unchanged.
    private static T RunBounded<T>(Dispatcher dispatcher, Func<T> work, DispatcherPriority priority)
    {
        // T273: already on the UI thread (nested Invoke): run inline, posting and waiting would self-deadlock.
        if (dispatcher.CheckAccess())
        {
            return work();
        }
        T? result = default;
        Exception? error = null;
        var done = new ManualResetEventSlim(false);
        dispatcher.BeginInvoke(priority, new Action(() =>
        {
            try { result = work(); }
            catch (Exception ex) { error = ex; }
            finally { done.Set(); }
        }));
        if (!done.Wait(InvokeTimeoutOverride))
        {
            throw new TimeoutException($"UiSession.Invoke > {InvokeTimeoutOverride.TotalSeconds} s (UI thread not idle)");
        }
        if (error is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
        }
        return result!;
    }

    // T271: Dispose bounds each dispatcher call; a stuck UI thread must not hang teardown (shutdown + 10 s join still run).
    private static void BoundedDisposeInvoke(Dispatcher dispatcher, Action work, DispatcherPriority priority = DispatcherPriority.Normal)
    {
        try
        {
            RunBounded<object?>(dispatcher, () => { work(); return null; }, priority);
        }
        catch (TimeoutException)
        {
            // why: teardown continues; the dispatcher is shut down and its thread joined (bounded) in finally.
        }
    }

    // Builds a window on the STA thread, forces it off-screen and non-activating, shows it and tracks it for cleanup.
    public Window ShowOffscreen(Func<Window> factory) =>
        Invoke(() =>
        {
            var window = factory();
            // Windows under test do not load App.xaml; supply its bundled-font resources (needs Application for pack URIs).
            // Touching UriSchemePack registers pack:// without an Application, so own-thread sessions get the fonts too.
            _ = System.IO.Packaging.PackUriHelper.UriSchemePack;
            foreach (var key in new[] { "IconFont", "BodyFont", "BodyFontRegular", "TitleFont", "DashFont" })
                if (!window.Resources.Contains(key))
                    window.Resources[key] = new System.Windows.Media.FontFamily(OpenTurzx.App.Tests.Fonts.BundledFontTests.AppXamlUri, OpenTurzx.App.Tests.Fonts.BundledFontTests.FontResource(key));
            _windows.Add(window);
            window.ShowActivated = false;
            window.ShowInTaskbar = false;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -32000;
            window.Top = -32000;
            window.Show();
            window.UpdateLayout();
            return window;
        });

    public void Dispose()
    {
        var dispatcher = _dispatcher;
        if (dispatcher is null)
        {
            return;
        }

        try
        {
            BoundedDisposeInvoke(dispatcher, () =>
            {
                foreach (var window in _windows.ToArray())
                {
                    window.Close();
                }

                _windows.Clear();
                // why: external Windhawk windows-animations mod animates destruction of the visible untracked main window and leaves a 1x1 Static on its own thread.
                if (_thread is not null)
                {
                    foreach (PresentationSource src in PresentationSource.CurrentSources)
                    {
                        if (src.CheckAccess() && src.RootVisual is Window w && w.IsVisible) w.Hide();
                    }
                }
            });
            // T051: lazily created Popup HWNDs (Background priority) must be created while the guard hook is alive.
            BoundedDisposeInvoke(dispatcher, () => { }, DispatcherPriority.ApplicationIdle);
            if (_thread is not null) BoundedDisposeInvoke(dispatcher, OffscreenGuard.Uninstall);
            else BoundedDisposeInvoke(dispatcher, RestoreApplicationState);
        }
        finally
        {
            if (_thread is not null)
            {
                dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                _thread.Join(TimeSpan.FromSeconds(10));
                System.Windows.Application.Current?.Dispatcher.Invoke(RestoreApplicationState);
            }
        }
    }
}

internal sealed record UiNode(string AutomationId, string Name, bool IsEnabled, bool IsOffscreen, string HelpText);

// Walks the WPF AutomationPeer tree of a window. Must run on the STA thread.
internal static class UiTree
{
    public static IReadOnlyList<UiNode> Walk(Window root)
    {
        var nodes = new List<UiNode>();
        // Pump layout first: DataTemplate content is applied at Render priority, which a
        // Normal-priority Dispatcher.Invoke does not drain. Real UIA clients see the post-layout tree.
        root.UpdateLayout();
        var rootPeer = UIElementAutomationPeer.CreatePeerForElement(root);
        if (rootPeer is not null)
        {
            Visit(rootPeer, nodes);
        }

        return nodes;
    }

    private static void Visit(AutomationPeer peer, List<UiNode> nodes)
    {
        nodes.Add(new UiNode(
            peer.GetAutomationId() ?? string.Empty,
            peer.GetName() ?? string.Empty,
            peer.IsEnabled(),
            peer.IsOffscreen(),
            peer.GetHelpText() ?? string.Empty));

        peer.ResetChildrenCache();
        var children = peer.GetChildren();
        if (children is null)
        {
            return;
        }

        foreach (var child in children)
        {
            Visit(child, nodes);
        }
    }
}
