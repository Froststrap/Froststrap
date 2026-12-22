// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

namespace Froststrap.Models.APIs.Roblox
{
    internal class PlaceDetailsResponse
    {
        [JsonPropertyName("placeId")]
        public long PlaceId { get; set; }

        [JsonPropertyName("name")]
        public string Name { get; set; } = "";
    }
}
