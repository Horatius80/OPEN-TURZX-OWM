// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Shell;

namespace OpenTurzx.App.Shell;

internal sealed class AutostartController : IAutostartController
{
    private readonly ITaskSchedulerService _scheduler;
    private readonly string _exePath;
    private readonly string? _port;

    public AutostartController(ITaskSchedulerService scheduler, string exePath, string? port)
    {
        _scheduler = scheduler;
        _exePath = exePath;
        _port = port;
    }

    public OpenTurzx.App.ViewModels.AutostartApplyResult Apply(bool enabled, int delaySec)
    {
        string user;
        try { user = System.Security.Principal.WindowsIdentity.GetCurrent().Name; }
        catch (Exception e) { return OpenTurzx.App.ViewModels.AutostartApplyResult.Failure(e.Message); }
        var r = AutostartReconciler.Apply(enabled, new AutostartOptions(_exePath, delaySec, _port, user), _scheduler);
        if (r.Succeeded && _scheduler is SchtasksScheduler)
        {
            // Tied directly to Autostart: install/register or unregister OpenTURZX.BootService (graceful if UAC declined).
            var (rot, br) = BootServiceClient.ReadSavedDisplaySettings(null);
            BootServiceClient.SyncAutostart(enabled, _exePath, rotation: rot, brightness: br, language: System.Globalization.CultureInfo.CurrentUICulture.Name);
        }
        return r.Succeeded ? OpenTurzx.App.ViewModels.AutostartApplyResult.Success
            : OpenTurzx.App.ViewModels.AutostartApplyResult.Failure(r.Reason ?? "failed");
    }
}

internal sealed class NoopAutostartController : IAutostartController
{
    public OpenTurzx.App.ViewModels.AutostartApplyResult Apply(bool enabled, int delaySec) =>
        OpenTurzx.App.ViewModels.AutostartApplyResult.Success;
}
