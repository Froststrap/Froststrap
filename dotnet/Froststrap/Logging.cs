// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Froststrap.Backend;

namespace Froststrap
{
    internal static class Logging
    {
        public static bool Initialized => FileLocation is not null;

        public static string? FileLocation => HostLog.FileLocation;

        public static string AsDocument
        {
            get
            {
                var path = FileLocation;
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                    return string.Empty;

                try
                {
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var reader = new StreamReader(stream);
                    return reader.ReadToEnd();
                }
                catch (Exception ex)
                {
                    return $"[Failed to read log file: {ex.Message}]";
                }
            }
        }
    }
}
