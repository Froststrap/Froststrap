// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

namespace Froststrap.Models.APIs.Roblox
{
    internal class OutfitPageResponse
    {
        [JsonPropertyName("data")]
        public List<OutfitSummary> Data { get; set; } = [];

        [JsonPropertyName("paginationToken")]
        public string? PaginationToken { get; set; }
    }
}
