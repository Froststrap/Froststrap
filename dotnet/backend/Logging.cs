// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.Runtime.InteropServices;
using System.Text;

namespace Froststrap.Backend;

/// Mirrors `Level` in the Rust host and the native libraries.
public enum HostLogLevel
{
    Error = 1,
    Warn = 2,
    Info = 3,
    Debug = 4,
    Trace = 5,
}

/// Mirrors `Host` in the Rust host.
[StructLayout(LayoutKind.Sequential)]
public unsafe struct HostApi
{
    internal delegate* unmanaged[Cdecl]<int, byte*, byte*, void> Log;
    internal byte* LogFile;
    internal delegate* unmanaged[Cdecl]<void> AttachConsole;
}

/// Sends log records to the Rust host.
public static unsafe class HostLog
{
    private static delegate* unmanaged[Cdecl]<int, byte*, byte*, void> _log;

    public static string? FileLocation { get; private set; }

    public static void Initialize(HostApi* host)
    {
        if (host is null)
            return;

        _log = host->Log;
        FileLocation = Marshal.PtrToStringUTF8((IntPtr)host->LogFile);
    }

    public static void Write(HostLogLevel level, string target, string message)
    {
        if (_log is null)
            return;

        fixed (byte* targetBytes = ToCString(target))
        fixed (byte* messageBytes = ToCString(message))
            _log((int)level, targetBytes, messageBytes);
    }

    /// Hands the host's log function to every native library that supports logging.
    public static void RegisterNativeLibraries()
    {
        if (_log is null)
            return;

        var callback = (IntPtr)_log;

        SetLogger("notify", InternalNativeNotify.SetLogger, callback);
        SetLogger("modgenerator", InternalModGenerator.SetLogger, callback);

        if (OperatingSystem.IsLinux())
            SetLogger("overlay_layer", InternalOverlay.SetLogger, callback);

        if (OperatingSystem.IsMacOS())
        {
            SetLogger("virtualdisplay", InternalVirtualDisplay.SetLogger, callback);
            SetLogger("mobileappreg", InternalMobileAppReg.SetLogger, callback);
        }
    }

    private static byte[] ToCString(string text)
        => Encoding.UTF8.GetBytes(text.Replace("\0", "", StringComparison.Ordinal) + '\0');

    private static void SetLogger(string library, Action<IntPtr> setLogger, IntPtr callback)
    {
        try
        {
            setLogger(callback);
        }
        catch (Exception ex) when (NativeLibraryFailure.IsLoadFailure(ex))
        {
            NativeLibraryFailure.Report(library, ex);
        }
    }
}
