// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

namespace Froststrap.Models.Persistable
{
    internal class DistributionState
    {
        public string VersionGuid { get; set; } = string.Empty;

        public DistributorType DistributorType { get; set; } = DistributorType.Global;

        public Dictionary<string, string> PackageHashes { get; set; } = [];

        public List<string> ModManifest { get; set; } = [];

        public Dictionary<string, List<string>> ClientModManifests { get; set; } = [];
    }
}