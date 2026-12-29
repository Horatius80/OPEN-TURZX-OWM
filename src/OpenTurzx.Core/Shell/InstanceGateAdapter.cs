// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;

namespace OpenTurzx.Core.Shell;

// Adapts SingleInstance (sec 2.1) to IInstanceGate.
public sealed class InstanceGateAdapter : IInstanceGate
{
    private readonly SingleInstance _inner;

    public InstanceGateAdapter(SingleInstance inner) =>
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));

    public bool TryAcquire() => _inner.TryAcquire();
    public bool TryAcquire(TimeSpan wait) => _inner.TryAcquire(wait);
    public SendResult Send(string command) => _inner.Send(command);
    public void RunServer(Func<string, string> handler) => _inner.RunServer(handler);
    public void Release() => _inner.Dispose();
}
