// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

#nullable disable
using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using OpenTurzx.App.ViewModels;

namespace OpenTurzx.App.Editor.Infrastructure
{
    /// <summary>fix38 A: owner resolution + owned/modal show for all dialogs.</summary>
    public static class DialogHelper
    {
        /// <summary>Message path (S09 Dlg.*); set by the app composition.</summary>
        public static IDialogService Dialogs { get; set; }
        /// <summary>Lang-key lookup seam (replaces the original Loc.T); the app composition may set it to the active language pack.</summary>
        public static Func<string, string> Translate { get; set; }
        private static System.Collections.Generic.Dictionary<string, string> _en;
        public static string T(string key, params object[] args)
        {
            string s = null;
            try { s = Translate?.Invoke(key); } catch { }
            if (s == null)
            {
                _en ??= LoadEnglish();
                if (!_en.TryGetValue(key, out s)) s = key;
            }
            return args != null && args.Length > 0 ? string.Format(s, args) : s;
        }
        private static System.Collections.Generic.Dictionary<string, string> LoadEnglish()
        {
            var map = new System.Collections.Generic.Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                string dir = AppContext.BaseDirectory, path = null;
                for (int i = 0; i < 8 && dir != null && path == null; i++, dir = System.IO.Path.GetDirectoryName(dir))
                {
                    foreach (var c in new[] { System.IO.Path.Combine(dir, "lang", "en.json") })
                        if (System.IO.File.Exists(c)) { path = c; break; }
                }
                if (path != null && System.Text.Json.Nodes.JsonNode.Parse(System.IO.File.ReadAllText(path)) is System.Text.Json.Nodes.JsonObject o)
                    foreach (var kv in o) map[kv.Key] = kv.Value?.ToString() ?? "";
            }
            catch { }
            return map;
        }
        public static Task<bool> ConfirmAsync(string message, string title)
        {
            var d = Dialogs;
            if (d == null) return Task.FromResult(false);
            return d.ConfirmAsync(new ConfirmRequest("Dlg.Editor", title, message, DialogButton.Cancel));
        }
        public static Window Owner()
        {
            var app = Application.Current; if (app == null) return null;
            Window w = null;
            try { w = app.Windows.OfType<Window>().FirstOrDefault(x => x.IsActive && x.IsVisible); } catch { }
            return w ?? app.MainWindow;
        }
        public static bool? ShowOwned(Window dlg, bool modal = true)
        {
            var o = Owner();
            if (o != null && o != dlg && o.IsLoaded) { try { dlg.Owner = o; } catch { } dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner; }
            else dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dlg.ShowInTaskbar = false;
            dlg.Loaded += (s, e) =>
            {
                // Zero-focus rule: never Activate; non-activating windows get no focus at all.
                if (!dlg.ShowActivated || IsNoActivate(dlg)) return;
                if (dlg.Content is UIElement first && first.Focusable) System.Windows.Input.FocusManager.SetFocusedElement(dlg, first);
            };
            if (modal) return dlg.ShowDialog();
            dlg.Show(); return null;
        }
        private static bool IsNoActivate(Window w)
        {
            try
            {
                var h = new System.Windows.Interop.WindowInteropHelper(w).Handle;
                if (h == IntPtr.Zero) return false;
                return (GetWindowLong(h, -20) & 0x08000000) != 0;
            }
            catch { return false; }
        }
        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    }
}
