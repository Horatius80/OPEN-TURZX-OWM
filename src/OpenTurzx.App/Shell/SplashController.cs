// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using OpenTurzx.App.ViewModels;

namespace OpenTurzx.App.Shell;

// Splash lifetime on its own STA thread and dispatcher, so it paints and times out while startup blocks the caller.
// Show belongs to the starting thread; Complete and Close may come from any thread and do nothing once closed.
internal sealed class SplashController
{
    // Upper bound for every wait on the splash thread: a stuck splash must not stall startup.
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(5);

    private readonly Func<StartupProgress, Func<string, string>, Window> _factory;
    private readonly Func<Func<string, string>> _loc;
    private readonly TimeSpan _limit;
    private Thread? _thread;
    private Dispatcher? _dispatcher;
    private Window? _window;            // splash thread only
    private StartupProgress? _progress; // splash thread only
    private int _closed;

    // loc is deferred: the language is known only once settings are loaded.
    public SplashController(Func<StartupProgress, Func<string, string>, Window> factory, Func<Func<string, string>> loc, TimeSpan limit)
    {
        _factory = factory;
        _loc = loc;
        _limit = limit;
    }

    // Returns once the first frame is rendered, or after the bound.
    public void Show()
    {
        if (_thread is not null || Volatile.Read(ref _closed) != 0) return;
        try
        {
            // Built here: the settings it reads belong to the starting thread.
            var loc = _loc();
            var ready = new TaskCompletionSource();
            _thread = new Thread(() => Run(loc, ready)) { IsBackground = true, Name = "splash" };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            ready.Task.Wait(Bound);
        }
        catch (Exception e)
        {
            Fail(e);
        }
    }

    public void Complete(StartupStep step) => OnSplashThread(() =>
    {
        if (Volatile.Read(ref _closed) != 0 || _progress is not { } progress) return;
        progress.Complete(step);
        if (progress.IsComplete) Close();
    });

    public void Close()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0) return;
        OnSplashThread(() => _window?.Close());
    }

    private void Run(Func<string, string> loc, TaskCompletionSource ready)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        try
        {
            dispatcher.UnhandledException += (_, e) =>
            {
                e.Handled = true;
                Fail(e.Exception);
                _window?.Close();
            };
            // Full fence: either Close sees the dispatcher or this thread sees the closed flag.
            Interlocked.Exchange(ref _dispatcher, dispatcher);
            if (Volatile.Read(ref _closed) != 0) return;
            _progress = new StartupProgress(loc);
            _window = _factory(_progress, loc);
            var timer = new DispatcherTimer(_limit, DispatcherPriority.Normal, (_, _) => Close(), dispatcher);
            _window.Closed += (_, _) =>
            {
                Interlocked.Exchange(ref _closed, 1);
                timer.Stop();
                dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
            };
            _window.Show();
            // Loaded is below Render, so layout and render have run when this is reached.
            dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => ready.TrySetResult());
            Dispatcher.Run();
        }
        catch (Exception e)
        {
            Fail(e);
        }
        finally
        {
            // Aborts what callers still have queued when the loop never ran.
            dispatcher.InvokeShutdown();
            ready.TrySetResult();
        }
    }

    private void OnSplashThread(Action work)
    {
        if (Volatile.Read(ref _dispatcher) is not { } dispatcher) return;
        if (dispatcher.CheckAccess()) work();
        else dispatcher.BeginInvoke(DispatcherPriority.Normal, work).Wait(Bound);
    }

    // The splash is cosmetic: trace the failure and let startup go on without it.
    private void Fail(Exception e)
    {
        Interlocked.Exchange(ref _closed, 1);
        Trace.TraceError("Splash failed: " + e.Message);
    }
}
