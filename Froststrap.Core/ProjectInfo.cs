// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

namespace Froststrap
{
    internal static class ProjectInfo
    {
        public const string Name = "Froststrap";

        public const string Repository = "Froststrap/Froststrap";

        public const string RemoteDataUrl = "https://raw.githubusercontent.com/Froststrap/config/refs/heads/main/Data.json";

        public const string DocsUrl = "https://docs.froststrap.xyz";

        /// <summary>Where the docs repository's dev server (<c>bun run dev</c>) listens.</summary>
        public const string LocalDocsUrl = "http://localhost:5173";

        public const string BundleId = "xyz.froststrap.desktop";

        public const string RegistryKey = $@"Software\{Name}";
    }
}
