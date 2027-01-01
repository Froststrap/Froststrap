// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.Globalization;
using DiscordRPC.Logging;

namespace Froststrap.Integrations.Discord
{
    /// <summary>
    /// Forwards the Discord RPC library's warnings and errors to the app log, so dropped connections say why.
    /// </summary>
    internal sealed class DiscordRpcLogger(string name) : ILogger
    {
        public LogLevel Level { get; set; } = LogLevel.Warning;

        public void Trace(string message, params object[] args) { }

        public void Info(string message, params object[] args) { }

        public void Warning(string message, params object[] args)
        {
            if (Level <= LogLevel.Warning)
                App.Logger.Warn($"[{name}] {Format(message, args)}");
        }

        public void Error(string message, params object[] args)
        {
            if (Level <= LogLevel.Error)
                App.Logger.Error($"[{name}] {Format(message, args)}");
        }

        private static string Format(string message, object[] args)
        {
            if (args is null || args.Length == 0)
                return message;

            try { return String.Format(CultureInfo.InvariantCulture, message, args); }
            catch (FormatException) { return message; }
        }
    }
}
