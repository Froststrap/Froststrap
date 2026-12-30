// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Froststrap.Backend;

namespace Froststrap;

/// <summary>
/// Logs to the Rust host, using compile-time caller info as the target so no stack trace has to be captured.
/// </summary>
[SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Called through App.Logger")]
internal sealed class FroststrapLogger
{
    public void Trace(string message, [CallerFilePath] string file = "", [CallerMemberName] string member = "")
        => Write(HostLogLevel.Trace, null, message, file, member);

    public void Debug(string message, [CallerFilePath] string file = "", [CallerMemberName] string member = "")
        => Write(HostLogLevel.Debug, null, message, file, member);

    public void Debug(Exception exception, string? message = null, [CallerFilePath] string file = "", [CallerMemberName] string member = "")
        => Write(HostLogLevel.Debug, exception, message ?? exception.Message, file, member);

    public void Info(string message, [CallerFilePath] string file = "", [CallerMemberName] string member = "")
        => Write(HostLogLevel.Info, null, message, file, member);

    public void Info(Exception exception, string? message = null, [CallerFilePath] string file = "", [CallerMemberName] string member = "")
        => Write(HostLogLevel.Info, exception, message ?? exception.Message, file, member);

    public void Warn(string message, [CallerFilePath] string file = "", [CallerMemberName] string member = "")
        => Write(HostLogLevel.Warn, null, message, file, member);

    public void Warn(Exception exception, string? message = null, [CallerFilePath] string file = "", [CallerMemberName] string member = "")
        => Write(HostLogLevel.Warn, exception, message ?? exception.Message, file, member);

    public void Error(string message, [CallerFilePath] string file = "", [CallerMemberName] string member = "")
        => Write(HostLogLevel.Error, null, message, file, member);

    public void Error(Exception exception, string? message = null, [CallerFilePath] string file = "", [CallerMemberName] string member = "")
        => Write(HostLogLevel.Error, exception, message ?? exception.Message, file, member);

    public void Fatal(string message, [CallerFilePath] string file = "", [CallerMemberName] string member = "")
        => Write(HostLogLevel.Error, null, message, file, member);

    public void Fatal(Exception exception, string? message = null, [CallerFilePath] string file = "", [CallerMemberName] string member = "")
        => Write(HostLogLevel.Error, exception, message ?? exception.Message, file, member);

    private static void Write(HostLogLevel level, Exception? exception, string message, string file, string member)
        => HostLog.Write(
            level,
            $"{TypeNameFromPath(file)}.{member}",
            exception is null ? message : $"{message} {exception}");

    /// "/src/Froststrap/UI/MainWindow.axaml.cs" -> "MainWindow"
    private static string TypeNameFromPath(string file)
    {
        string name = Path.GetFileName(file);
        int dot = name.IndexOf('.', StringComparison.Ordinal);
        return dot > 0 ? name[..dot] : name;
    }
}
