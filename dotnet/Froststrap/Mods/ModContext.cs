// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Froststrap.AppData;
using Froststrap.Clients.Model;

namespace Froststrap.Mods;

internal sealed record ModContext
{
    public required ModPaths ModPaths { get; init; }

    public required string ClientId { get; init; }

    public required string VersionDirectory { get; init; }

    public required string VersionGuid { get; init; }

    public required ClientTarget Target { get; init; }

    public required IAppData AppData { get; init; }

    public required IReadOnlyDictionary<string, string> PackageDirectoryMap { get; init; }
}
