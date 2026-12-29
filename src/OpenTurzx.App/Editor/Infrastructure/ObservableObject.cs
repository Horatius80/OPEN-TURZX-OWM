// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

#nullable disable
using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace OpenTurzx.App.Editor.Infrastructure
{
    public abstract class ObservableObject : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        protected void Raise([CallerMemberName] string name = null)
        {
            var h = PropertyChanged;
            if (h != null) h(this, new PropertyChangedEventArgs(name));
        }
        protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (Equals(field, value)) return false;
            field = value;
            Raise(name);
            return true;
        }
    }

    public sealed class RelayCommand : ICommand
    {
        private readonly Action<object> _run;
        private readonly Func<object, bool> _can;
        public RelayCommand(Action<object> run, Func<object, bool> can = null) { _run = run; _can = can; }
        private EventHandler _manual;
        public event EventHandler CanExecuteChanged { add { _manual += value; CommandManager.RequerySuggested += value; } remove { _manual -= value; CommandManager.RequerySuggested -= value; } }
        public bool CanExecute(object p) { return _can == null || _can(p); }
        public void Execute(object p) { _run(p); }
        public void RaiseCanExecuteChanged() { var h = _manual; if (h != null) h(this, EventArgs.Empty); }
    }
}
