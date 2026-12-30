// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

namespace Froststrap.Backend;

/// Controls the Rust host's console.
public static unsafe class HostConsole
{
    private static delegate* unmanaged[Cdecl]<void> _attachToParent;

    public static void Initialize(HostApi* host)
    {
        if (host is not null)
            _attachToParent = host->AttachConsole;
    }

    /// Prints to the terminal the app was started from. Does nothing outside Windows.
    public static void AttachToParent()
    {
        if (_attachToParent is not null)
            _attachToParent();
    }
}
