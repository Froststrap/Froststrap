// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using Froststrap.AppData;
using Froststrap.Clients.Contracts;
using Froststrap.Clients.Model;
using Froststrap.Models.Manifest;

namespace Froststrap.Bootstrapping;

internal sealed record InstallContext
{
    public required IRobloxClient Client { get; init; }

    public required IAppData AppData { get; init; }

    public required string VersionGuid { get; init; }

    public required string VersionDirectory { get; init; }

    public required PackageManifest Manifest { get; init; }

    public required IReadOnlyDictionary<string, string> PackageDirectoryMap { get; init; }

    public required ModPaths ModPaths { get; init; }
}